using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace AetherFrame;

/// <summary>The modified benchmark: starts it and sends it one-line commands, in order.</summary>
sealed class Engine(string root)
{
    /// <summary>The game's best graphics.</summary>
    const string Graphics =
        "SYS.OcclusionCulling_DX11=0 SYS.ReflectionType_DX11=3 SYS.LodType_DX11=0 SYS.AntiAliasing_DX11=2 " +
        "SYS.TranslucentQuality_DX11=1 SYS.GrassQuality_DX11=3 SYS.ShadowLOD_DX11=0 SYS.ShadowVisibilityTypeSelf_DX11=1 " +
        "SYS.ShadowTextureSizeType_DX11=2 SYS.ShadowCascadeCountType_DX11=2 SYS.ShadowSoftShadowType_DX11=2 " +
        "SYS.TextureFilterQuality_DX11=2 SYS.TextureAnisotropicQuality_DX11=2 SYS.PhysicsTypeSelf_DX11=2 SYS.Vignetting_DX11=0 " +
        "SYS.RadialBlur_DX11=1 SYS.ParallaxOcclusion_DX11=1 SYS.Tessellation_DX11=1 SYS.SSAO_DX11=6 SYS.Glare_DX11=2 " +
        "SYS.DistortionWater_DX11=2 SYS.DepthOfField_DX11=1 SYS.GlareRepresentation_DX11=1 SYS.WaterWet_DX11=1 " +
        "SYS.GraphicsRezoScale=100 SYS.GraphicsRezoUpscaleType=1 SYS.ShadowBgLOD=0 SYS.TextureRezoType=1 SYS.ShadowLightValidType=2 " +
        "SYS.DynamicRezoType=0";

    readonly BlockingCollection<(string Line, TaskCompletionSource<string> Reply)> queue = [];
    Process? process;

    public event Action? Stopped;

    /// <summary>The file in which the engine says what it does. Engines that run at the same time need one each.</summary>
    public string Log { get; init; } = Path.Combine(root, "benchmark", "aetherframe.log");

    /// <summary>Newer haircuts, gear and dyes need the game's current tables. The last mapping for each path wins.</summary>
    public static string[] StartFiles() =>
        [.. Wardrobe.SkeletonTables.Where(t => GameFiles.Read(t) != null).Select(t => $"{t}|{Wardrobe.Vanilla(t)}"),
         .. GameFiles.DyeTables.Select(t => $"{t}|{Wardrobe.Keep(GameFiles.DyeTable(t), t)}"),
         .. Rooms.Here.Mappings(Wardrobe.Keep)];

    /// <summary>A hidden engine runs on a desktop of its own, where no window shows or takes the keyboard.</summary>
    public void Start(bool hidden = false, int width = 1600, int height = 900)
    {
        Updates.FitEngine(root);
        string files = Path.Combine(Wardrobe.Library, "game", "start.txt");
        File.WriteAllLines(files, StartFiles());
        Environment.SetEnvironmentVariable("AETHERFRAME", Environment.ProcessId.ToString());
        Environment.SetEnvironmentVariable("AETHERFRAME_FILES", files);
        Environment.SetEnvironmentVariable("AETHERFRAME_LOG", Log);
        try { File.Delete(Log); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }        // one that stops at once would leave an old one there
        var how = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        if (hidden)
        {
            string desktop = $"AetherFrame{Environment.ProcessId}";
            if (CreateDesktopW(desktop, 0, 0, 0, 0x10000000, 0) == 0) throw new Win32Exception();
            how.Desktop = Marshal.StringToHGlobalUni(desktop);
        }
        bool Launch(string path, out Started started)
        {
            string command = $"\"{path}\" SYS.Language=1 SYS.Region=2 SYS.Fps=2 SYS.ScreenMode=0 SYS.ScreenWidth={width} SYS.ScreenHeight={height} SYS.IsSndMaster=1 SYS.IsSoundAlways=0 SYS.UiAssetType=0 {Graphics} Bench.CharacterCreation=1";
            return CreateProcessW(null, new StringBuilder(command), 0, 0, false, hidden ? 0x4000 : 0, 0, Path.Combine(root, "benchmark"), how, out started);
        }
        // The extra name can disappear or be blocked between the check and CreateProcess.
        string program = Updates.EnginePath(root), original = Updates.BenchmarkProgram(root);
        if (!Launch(program, out var started) && (program == original || !Launch(original, out started))) throw new Win32Exception();
        process = Process.GetProcessById(started.Id);
        process.EnableRaisingEvents = true;
        var current = process;
        process.Exited += (_, _) => { if (process == current) Stopped?.Invoke(); };
        new Thread(() => Run(current)) { IsBackground = true }.Start();
    }

    public void Close()
    {
        var old = process;
        process = null;         // nobody needs to hear that this one stopped
        try { old?.Kill(); old?.WaitForExit(); } catch (InvalidOperationException) { }
    }

    public IntPtr Window { get { process?.Refresh(); return process is { HasExited: false } running ? running.MainWindowHandle : 0; } }

    /// <summary>Whether the studio or its engine is in front. The engine comes there by itself when it starts.</summary>
    public bool InFront
    {
        get
        {
            IntPtr front = GetForegroundWindow();
            GetWindowThreadProcessId(front, out int owner);
            return front == 0 || owner == Environment.ProcessId || owner == process?.Id;
        }
    }

    /// <summary>The answer when the engine stopped meanwhile.</summary>
    public const string Closed = "error closed";

    public Task<string> Ask(string line)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add((line, reply));
        return reply.Task;
    }

    public void Send(string line) => Ask(line);

    void Run(Process current)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", $"AetherFrame{Environment.ProcessId}");
            while (!pipe.IsConnected)
            {
                if (current.HasExited) return;
                try { pipe.Connect(200); } catch (TimeoutException) { }
            }
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true, NewLine = "\n" };
            while (!current.HasExited)
            {
                if (!queue.TryTake(out var job, 500)) continue;
                // an engine that stops leaves nobody waiting for its answer
                string? reply = null;
                try
                {
                    writer.WriteLine(job.Line);
                    reply = reader.ReadLine();
                }
                finally { job.Reply.TrySetResult(reply ?? Closed); }
            }
        }
        catch (IOException) { }
    }

    [StructLayout(LayoutKind.Explicit, Size = 104)]
    struct StartupInfo { [FieldOffset(0)] public int Size; [FieldOffset(16)] public IntPtr Desktop; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Started { [FieldOffset(16)] public int Id; }
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string? exe, StringBuilder command, IntPtr process, IntPtr thread, bool inherit, int flags, IntPtr environment, string folder, in StartupInfo how, out Started started);
}

/// <summary>Shows the benchmark's window inside ours.</summary>
sealed class ViewHost : HwndHost
{
    IntPtr frame, view;
    Area size;

    public void Show(IntPtr window)
    {
        view = window;
        SetWindowLongPtrW(view, -16, 0x50000000);        // a plain child window
        SetParent(view, frame);
        // SetParent joins the two programs' input, which makes ours wait for the game
        AttachThreadInput(GetWindowThreadProcessId(view, 0), GetCurrentThreadId(), false);
        SetWindowPos(view, 0, 0, 0, 0, 0, 0x4015);      // where she will be, still in its own size
        size = default;
        Fit();
    }

    /// <summary>What the engine posts here when someone clicks, zooms or presses a key in the picture. Only the game gets those, and WPF never hears of them.</summary>
    public const int Used = 0x8001;

    /// <param name="how">What Windows says of the key, with its place on the keyboard.</param>
    public void Press(int key, IntPtr how) { if (view != 0) PostMessageW(view, 0x100, key, how); }

    /// <summary>Whether the picture takes the mouse. While something is measured, nobody may turn the camera.</summary>
    public bool Listens { set { if (view != 0) EnableWindow(view, value); } }

    /// <summary>The size of the picture, in dots.</summary>
    public (int Width, int Height) Dots { get { GetClientRect(frame, out var now); return (now.Right, now.Bottom); } }

    Area own;

    /// <summary>Makes the picture larger than the place it is shown in, to save it like that. Only its middle is seen then. With 0 it fits again.</summary>
    public void Enlarge(int width, int height)
    {
        own = new() { Right = width, Bottom = height };
        size = default;
        Fit();
    }

    /// <summary>Called at every layout, so it must never wait for the game. Until she is ready the frame is 0 x 0, because even one pixel
    /// shows as a dot, and the game keeps the size it started with.</summary>
    void Fit()
    {
        GetClientRect(frame, out var now);
        if (view == 0 || now.Equals(size)) return;
        size = now;
        var picture = own.Right > 0 && now.Right > 0 ? own : now;
        SetWindowPos(view, 0, (now.Right - picture.Right) / 2, (now.Bottom - picture.Bottom) / 2, picture.Right, picture.Bottom, 0x4014);     // no activation, no z-order, asynchronous
    }

    protected override HandleRef BuildWindowCore(HandleRef parent) =>
        new(this, frame = CreateWindowExW(0, "static", "", 0x52000000, 0, 0, 0, 0, parent.Handle, 0, 0, 0));

    protected override void DestroyWindowCore(HandleRef window) => DestroyWindow(window.Handle);

    protected override void OnWindowPositionChanged(Rect area) { base.OnWindowPositionChanged(area); Fit(); }

    struct Area { public int Left, Top, Right, Bottom; }
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32")] static extern bool EnableWindow(IntPtr window, bool on);
    [DllImport("user32")] static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
    [DllImport("user32")] static extern IntPtr SetParent(IntPtr window, IntPtr parent);
    [DllImport("user32")] static extern bool AttachThreadInput(uint thread, uint to, bool attach);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool PostMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr window, out Area area);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
}
