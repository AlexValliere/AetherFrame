using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static AetherFrame.UpdateParts;

namespace AetherFrame;

/// <summary>What the new version shows while it takes the place of the old one: a window as large as the studio's, exactly over it.</summary>
sealed class UpdateWindow : Window
{
    readonly CancellationTokenSource stop = new();
    readonly StackPanel inside = new() { Width = 460, VerticalAlignment = VerticalAlignment.Center };
    readonly Version mine, was;
    bool finished = true;

    /// <summary>In the new version, started by the studio with this number from the folder of an update.</summary>
    public UpdateWindow(int studio, string root) : this(WindowPlace.Of(studio), Updates.VersionIn(root), Updates.This)
    {
        finished = false;
        string stage = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
        Loaded += async (_, _) =>
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);     // drawn once, before the studio below it closes
            Run(studio, root, stage);
        };
    }

    public UpdateWindow(WindowPlace? place, Version was, Version mine)
    {
        (this.was, this.mine) = (was, mine);
        (Title, Icon, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ("AetherFrame", Picture, 1500, 940, 900, 560, WindowStartupLocation.CenterScreen);
        WindowPlace.Fit(this);
        place?.Give(this);
        Content = inside;
        Closing += (_, e) => { stop.Cancel(); e.Cancel = !finished; };
        Show(0);
    }

    string Doing => mine > was ? $"Updating to {mine}" : mine < was ? $"Going back to {mine}" : "Bringing the files back";

    /// <summary>Closing the studio, putting the files in place, opening it again.</summary>
    public void Show(int step, string[]? news = null)
    {
        string[] steps = ["Closing the studio", mine < was ? "Putting the earlier files back" : "Putting the new files in place", $"Opening AetherFrame {mine}"];
        var list = new StackPanel();
        Fill(list, 8, [.. steps.Select((text, i) => Marked(i < step ? "\uE73E" : i == step ? "\uE915" : "\uECCA", i <= step ? Teal : null, Text(text, 14, i == step ? 1 : .7)))]);
        Say(Title48(Doing, "The studio opens again by itself"), list, Moving(), News(news ?? WhatsNew.Between(WhatsNew.Here, was, mine)));
    }

    public void Say(params UIElement?[] parts) { inside.Children.Clear(); Fill(inside, 22, parts); }

    public void Waiting(Action cancel) =>
        Say(Title48(Doing, "Waiting for pictures"), Text("AetherFrame is still in use, by an AI agent that takes pictures perhaps. The update goes on when that is done."), Moving(), Buttons(Button("Not now", cancel)));

    public void Failed(Trouble trouble, Action again, Action open) =>
        Say(Title48($"You still have {was}", trouble.Title), Text($"{trouble.Text}\n\nAll files are as they were before. Your outfits, saved looks and settings are untouched."),
            Buttons(Button("Try again", again, true), Button($"Open AetherFrame {was}", open), Quiet("Copy details", "For whoever you ask for help", () => Copy($"AetherFrame {was} to {mine}", trouble))));

    async void Run(int studio, string root, string stage)
    {
        finished = false;
        Show(0);
        try
        {
            string before = Updates.ProgramIn(root);
            var waiting = Updates.WaitFor(studio, root, stop.Token);
            if (await Task.WhenAny(waiting, Task.Delay(8000)) != waiting) Waiting(stop.Cancel);
            var program = await waiting;
            Show(1);
            if (!await Task.Run(() => Updates.Install(root, stage, before, program))) { finished = true; Close(); return; }     // another update was faster, and opened the studio
        }
        catch (OperationCanceledException)
        {
            try { Updates.Keep(stage, mine.ToString()); } catch (IOException) { }       // for the next time
            Open(root);
            return;
        }
        catch (Exception e)
        {
            finished = true;
            Failed(Trouble.Of(e), () => Run(-1, root, stage), () => Open(root));
            return;
        }
        Show(2);
        Open(root);
    }

    /// <summary>Opens the studio over this window, which stays until that one is there.</summary>
    async void Open(string root)
    {
        finished = false;
        try
        {
            using var next = Process.Start(new ProcessStartInfo(Path.Combine(root, Updates.Program), ["over", Environment.ProcessId.ToString()]) { WorkingDirectory = root })!;
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 30 && !next.HasExited && WindowPlace.Of(next.Id) == null;) await Task.Delay(50);
            await Task.Delay(150);      // until it is drawn
        }
        catch (Exception e)
        {
            finished = true;
            var trouble = Trouble.Of(e);
            Say(Title48("AetherFrame can't be opened", trouble.Title), Text(trouble.Text), Buttons(Button("Try again", () => Open(root), true), Quiet("Copy details", "For whoever you ask for help", () => Copy("Opening AetherFrame", trouble))));
            return;
        }
        finished = true;
        Close();
    }
}

/// <summary>Where the window of another AetherFrame is, for the one that takes its place.</summary>
sealed class WindowPlace
{
    IntPtr window;
    Area area;
    bool maximised, front;

    /// <summary>The largest window of a program, or null when it shows none. Only those with a title count: Windows and overlays add others, and a panel is one too.</summary>
    public static WindowPlace? Of(int process)
    {
        WindowPlace? best = null;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int owner);
            if (owner == process && IsWindowVisible(window) && !IsIconic(window) && GetWindowTextLengthW(window) > 0 && GetWindowRect(window, out var area) && area.Size > Math.Max(best?.area.Size ?? 0, 200 * 200))
                best = new() { window = window, area = area };
            return true;
        }, 0);
        if (best == null) return null;
        GetWindowThreadProcessId(GetForegroundWindow(), out int active);
        best.front = active == process;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (best.maximised = IsZoomed(best.window) && GetWindowPlacement(best.window, ref placement)) best.area = placement.Normal;
        return best;
    }

    /// <summary>Opens a window exactly there. It only comes to the front if the other one was there.</summary>
    public void Give(Window next)
    {
        (next.WindowStartupLocation, next.ShowActivated) = (WindowStartupLocation.Manual, front || maximised);      // Windows can't open a maximised window behind others
        void Put()
        {
            IntPtr handle = new WindowInteropHelper(next).Handle;
            for (int i = 0; i < 2; i++)     // on another screen with another scale, the first changes the size
                SetWindowPos(handle, front ? 0 : window, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, front ? 0x14u : 0x10u);
        }
        next.SourceInitialized += (_, _) => { Put(); if (maximised) next.WindowState = WindowState.Maximized; };
        next.Loaded += (_, _) => { if (!maximised) Put(); };
    }

    /// <summary>A window never opens larger than the screen has room for.</summary>
    public static void Fit(Window window) =>
        (window.Width, window.Height) = (Math.Min(window.Width, SystemParameters.WorkArea.Width), Math.Min(window.Height, SystemParameters.WorkArea.Height));

    struct Area { public int Left, Top, Right, Bottom; public readonly long Size => (long)(Right - Left) * (Bottom - Top); }
    struct Placement { public int Length, Flags, Show, MinX, MinY, MaxX, MaxY; public Area Normal; }
    delegate bool Each(IntPtr window, IntPtr param);
    [DllImport("user32")] static extern bool EnumWindows(Each each, IntPtr param);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr window, out Area area);
    [DllImport("user32")] static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
}

/// <summary>What the line, the studio and the installing window have in common.</summary>
static class UpdateParts
{
    public static readonly Brush Teal = Frozen(new SolidColorBrush(Color.FromRgb(0x90, 0xDD, 0xD9)));
    static readonly FontFamily Signs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static T Frozen<T>(T brush) where T : Freezable { brush.Freeze(); return brush; }

    /// <summary>AetherFrame's icon, in its largest size.</summary>
    public static readonly ImageSource Picture = Frozen(BitmapDecoder.Create(new Uri("pack://application:,,,/AetherFrame;component/icon.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth)!);

    /// <summary>Puts parts below each other. Those that are null are left out.</summary>
    public static StackPanel Fill(StackPanel into, double gap, params UIElement?[] parts)
    {
        foreach (var part in parts.OfType<FrameworkElement>())
        {
            if (into.Children.Count > 0) part.Margin = new(part.Margin.Left, gap, part.Margin.Right, part.Margin.Bottom);
            into.Children.Add(part);
        }
        return into;
    }

    public static TextBlock Text(string text, double size = 14, double opacity = .88) => new() { Text = text, FontSize = size, Opacity = opacity, LineHeight = Math.Round(size * 1.43), TextWrapping = TextWrapping.Wrap };

    public static StackPanel Head(string title, string sub = "")
    {
        var name = Text(title, 20, 1);
        name.FontWeight = FontWeights.SemiBold;
        return Fill(new(), 2, name, sub == "" ? null : Text(sub, 13, .7));
    }

    /// <summary>As Head, larger and with the icon.</summary>
    public static DockPanel Title48(string title, string sub)
    {
        var name = Text(title, 26, 1);
        name.FontWeight = FontWeights.SemiBold;
        var words = Fill(new() { VerticalAlignment = VerticalAlignment.Center }, 0, name, Text(sub, 14, .7));
        return new() { Children = { new Image { Source = Picture, Width = 48, Height = 48, Margin = new(0, 0, 16, 0) }, words } };
    }

    public static DockPanel Marked(string sign, Brush? color, TextBlock text)
    {
        var mark = new TextBlock { Text = sign, FontFamily = Signs, FontSize = 14, Width = 26, VerticalAlignment = VerticalAlignment.Center };
        if (color != null) mark.Foreground = color; else mark.Opacity = .5;
        return new() { Children = { mark, text } };
    }

    /// <summary>At most eight lines: nobody reads more at once.</summary>
    public static StackPanel? Notes(string[] lines, double size = 14) => lines.Length == 0 ? null :
        Fill(new(), 6, [.. lines.Take(8).Select(line => new DockPanel { Children = { Text("•", size), Text(line, size) } }).Select(row => { ((TextBlock)row.Children[0]).Width = 16; return row; })]);

    public static StackPanel? News(string[] lines) => Notes(lines) is { } notes ? Fill(new(), 8, Text("What's new", 13, .7), notes) : null;

    public static ProgressBar Moving() => new() { IsIndeterminate = true };

    public static Border Rule() => new() { Height = 1, Background = Frozen(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))) };

    public static WrapPanel Buttons(params Button?[] buttons)
    {
        var row = new WrapPanel();
        foreach (var button in buttons.OfType<Button>()) row.Children.Add(button);
        return row;
    }

    public static Button Button(string text, Action click, bool accent = false)
    {
        var button = new Button { Content = text, Margin = new(0, 0, 8, 0) };
        if (accent) button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A button that isn't in the way.</summary>
    public static Button Quiet(string text, string? tip, Action click)
    {
        var button = Button(text, click);
        (button.Background, button.BorderThickness, button.Opacity, button.ToolTip) = (Brushes.Transparent, new(0), .75, tip);
        return button;
    }

    public static void Copy(string what, Trouble trouble)
    {
        try { Clipboard.SetText($"{what}{Environment.NewLine}{trouble.Title}. {trouble.Text}{Environment.NewLine}{trouble.Details}"); }
        catch (ExternalException) { }       // another program has the clipboard open
    }

    public static void Browse(string page)
    {
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
