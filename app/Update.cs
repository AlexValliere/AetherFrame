using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>A released version, as listed in its signed update.json. A package is only downloaded when one of its files differs here.</summary>
/// <param name="Notes">What is new, as one text: version 1.0 can't read a list here, and AI agents get it as it is.</param>
/// <param name="News">The same for every version, for who left one out.</param>
public sealed record Release(string Version, Release.Package[] Packages, string Notes = "", WhatsNew[]? News = null)
{
    /// <summary>The list as it was signed. It stays with what was downloaded, to check that again later.</summary>
    [JsonIgnore] public (byte[] List, byte[] Signature)? Signed { get; init; }

    /// <summary>What someone gets who has an earlier version. The first releases only had the notes.</summary>
    public string[] Since(Version current) => WhatsNew.Between(News ?? [], current, new Version(Version)) is { Length: > 0 } lines ? lines : Notes == "" ? [] : [Notes];

    public sealed record Package(string Name, long Size, string Sha256, Item[] Files);
    public sealed record Item(string Path, string Sha256);
}

/// <summary>What a version brought, a line for each thing.</summary>
public sealed partial record WhatsNew(string Version, string[] Lines)
{
    /// <summary>News.txt, which is part of the program: it can be read offline, and after an update by hand or from any earlier version.</summary>
    public static readonly WhatsNew[] Here = Read(new StreamReader(typeof(WhatsNew).Assembly.GetManifestResourceStream("News.txt")!).ReadToEnd());

    /// <summary>The number of a version on a line of its own, then its lines. The newest comes first.</summary>
    public static WhatsNew[] Read(string text)
    {
        List<(string Version, List<string> Lines)> all = [];
        foreach (string line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Number().IsMatch(line)) all.Add((line, []));
            else all[^1].Lines.Add(line);
        return [.. all.Select(v => new WhatsNew(v.Version, [.. v.Lines]))];
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?$")] private static partial Regex Number();

    /// <summary>What came after one version, up to another.</summary>
    public static string[] Between(IEnumerable<WhatsNew> all, Version after, Version last) =>
        [.. all.Where(v => Updates.Short(new(v.Version)) is var n && n > Updates.Short(after) && n <= Updates.Short(last)).SelectMany(v => v.Lines)];
}

/// <summary>Stops an update for a reason that the user can do something about.</summary>
/// <param name="help">A page that helps.</param>
public sealed class UpdateStopped(string title, string message, string? help = null) : IOException(message)
{
    public string Title => title;
    public string? Help => help;
}

/// <summary>What went wrong, for people: what happened, and what to do. The details are for whoever is asked for help.</summary>
public sealed record Trouble(string Title, string Text, string Details, string? Help = null)
{
    const string Stopped = "The update stopped";

    public static Trouble Of(Exception e)
    {
        List<string> details = [];
        for (var inner = e; inner != null; inner = inner.InnerException) details.Add($"{inner.GetType().Name} {inner.HResult:X8}: {inner.Message}");
        Trouble Says(string title, string text, string? help = null) => new(title, text, string.Join(Environment.NewLine, details), help);
        return e switch
        {
            UpdateStopped known => Says(known.Title, known.Message, known.Help),
            HttpRequestException { StatusCode: not null } => Says(Stopped, "GitHub, where new versions come from, can't send this one right now. Try again in a few minutes."),
            HttpRequestException or HttpIOException or IOException { InnerException: SocketException } or TimeoutException or OperationCanceledException =>
                Says(Stopped, "AetherFrame couldn't reach GitHub, where new versions come from. Check your internet connection, then try again."),
            IOException when (e.HResult & 0xFFFF) is 0x27 or 0x70 => Says("Not enough space", "The drive is full. Make some room, then try again."),
            UnauthorizedAccessException => Says(Stopped, InUse),
            System.ComponentModel.Win32Exception => Says("Windows didn't let it start", Updates.Blocked),
            IOException when (e.HResult & 0xFFFF) is 0x05 or 0x20 or 0x21 => Says(Stopped, InUse),
            _ => Says(Stopped, e.Message),
        };
    }

    const string InUse = "A file in the AetherFrame folder is in use or protected. Close other programs that use this folder, then try again.";
}

/// <summary>
/// Updates a copy that was made with Setup.cmd. The studio downloads and checks the new version in a folder of its own, .update-…, and
/// starts the new AetherFrame.exe from there. That one waits until the studio is closed, puts the files in place and opens it again.
/// What was downloaded and not put in place stays: the studio does that when it opens the next time.
/// A picture run has nothing to open again: it puts the files in place itself.
/// </summary>
public partial class Updates(string root, string address, string key, Version current, HttpClient http)
{
    public const string Program = "AetherFrame.exe";
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>What the packager wrote into this version. Empty in a build of one's own, which then has no updates and no check of its engine.</summary>
    internal static string Fact(string name) =>
        typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value ?? "";

    /// <summary>Null for a build of one's own, and in a folder that Setup.cmd didn't make.</summary>
    public static Updates? For(string root) =>
        Fact("UpdateAddress") is { Length: > 0 } address && File.Exists(Path.Combine(root, "benchmark", ".aetherframe-setup-v1"))
            ? new(root, address, Fact("UpdateKey"), This, new() { Timeout = Patience, MaxResponseContentBufferSize = 1 << 20 })
            : null;

    public static Version This => Short(typeof(Updates).Assembly.GetName().Version!);
    internal static Version Short(Version v) => v.Build > 0 ? new(v.Major, v.Minor, v.Build) : new(v.Major, v.Minor);

    /// <summary>The version of this studio, such as 1.2.</summary>
    public Version Current => Short(current);

    string Skipped => Path.Combine(root, "library", "skipped-update.txt");
    FileStream? hold;       // keeps Tidy, in another run, away from what is being downloaded

    // ---- in the old version ---------------------------------------------------------

    /// <summary>The released version, if it is newer than this one, or if it is this one and its engine is no longer in the runtime folder.</summary>
    public async Task<Release?> Check(CancellationToken stop = default)
    {
        byte[] list = await http.GetByteArrayAsync(address + "update.json", stop);
        var release = Read(list, await http.GetByteArrayAsync(address + "update.json.sig", stop));
        return Short(new(release.Version)) > Current || await Task.Run(() => Missing(release), stop) > 0 ? release : null;
    }

    /// <summary>Only what the makers signed, and only files that belong to AetherFrame.</summary>
    Release Read(byte[] list, byte[] signature)
    {
        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        if (!signer.VerifyData(list, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("What arrived isn't signed by the makers of AetherFrame. A network that wants you to sign in first can cause this.");
        var release = JsonSerializer.Deserialize<Release>(list, JsonSerializerOptions.Web) ?? throw new InvalidDataException("The list of the new version is empty.");
        foreach (var package in release.Packages)
            if (!Name().IsMatch(package.Name) || package.Files.Any(f => !Allowed(f.Path))) throw new InvalidDataException("The list of the new version names a file that isn't part of AetherFrame.");
        return release with { Signed = (list, signature) };
    }

    /// <summary>How many files of the version in use are gone from the runtime folder, or damaged if the engine needs them to start.</summary>
    public int Missing(Release release)
    {
        bool Lost(Release.Item file) => file.Path.StartsWith("runtime/") && (!File.Exists(Path.Combine(root, file.Path)) ||
            Fact(file.Path["runtime/".Length..]) is { Length: > 0 } hash && Hash(Path.Combine(root, file.Path)) != hash);
        return Repairs(release) ? release.Packages.Sum(p => p.Files.Count(Lost)) : 0;
    }

    /// <summary>Whether this brings back lost files of the version in use. Virus scanners take the engine at times.</summary>
    public bool Repairs(Release release) => Short(new(release.Version)) == Current;

    [GeneratedRegex(@"^[A-Za-z0-9_+-](?:[A-Za-z0-9_+.-]*[A-Za-z0-9_+-])?$")] private static partial Regex Name();

    /// <summary>An update never touches the outfits and settings, nor the benchmark copy.</summary>
    static bool Allowed(string path) => path.Split('/') is var parts && parts.All(p => Name().IsMatch(p)) && parts[0].ToLowerInvariant() is not ("library" or "benchmark");

    /// <summary>The program always, and each package in which another file differs here.</summary>
    Release.Package[] Wanted(Release release) => [.. release.Packages.Where(p => p.Files.Any(f => f.Path == Program || Hash(Path.Combine(root, f.Path)) != f.Sha256))];

    /// <summary>How much the user would download.</summary>
    public long Bytes(Release release) => Wanted(release).Sum(p => p.Size);

    /// <summary>Such as 1.4 MB or 138 MB.</summary>
    public string Size(Release release) => Size(Bytes(release));
    public static string Size(long bytes) => Math.Max(1, bytes / 1e6).ToString(bytes < 9_950_000 ? "0.#" : "0", CultureInfo.InvariantCulture) + " MB";
    /// <summary>How much is here of a download, such as 1.0 of 1.4 MB.</summary>
    public static string Size(long done, long all) => (done / 1e6).ToString(all < 9_950_000 ? "0.0" : "0", CultureInfo.InvariantCulture) + $" of {Size(all)}";

    /// <summary>What an update needs for a moment, generously: the package, the new files twice and the old ones. The Lake unpacks to almost twice its package.</summary>
    static long Room(long bytes) => 6 * bytes + 50_000_000;

    /// <summary>Downloads what differs into a folder of its own and returns that. Nothing else changes, and nothing is left when it fails.</summary>
    public async Task<string> Download(Release release, IProgress<double> progress, CancellationToken stop)
    {
        string stage = Path.Combine(root, $".update-{Guid.NewGuid().ToString("N")[..8]}"), fresh = Path.Combine(stage, "new");
        try
        {
            Directory.CreateDirectory(fresh);
            hold = new(Path.Combine(stage, "in-use"), FileMode.Create, FileAccess.Write, FileShare.Delete);
            var wanted = await Task.Run(() => Wanted(release), stop);
            long done = 0, all = wanted.Sum(p => p.Size);
            if (Free() is { } free && free < Room(all))
                throw new UpdateStopped("Not enough space", $"The update needs {Size(Room(all))} for a moment, and drive {Path.GetPathRoot(root)?.TrimEnd('\\')} has {Size(free)} left. Make some room, then try again.");
            foreach (var package in wanted)
            {
                string zip = Path.Combine(stage, package.Name);
                using (var answer = await http.GetAsync(address + package.Name, HttpCompletionOption.ResponseHeadersRead, stop))
                {
                    answer.EnsureSuccessStatusCode();
                    using var from = await answer.Content.ReadAsStreamAsync(stop);
                    using var to = File.Create(zip);
                    var part = new byte[1 << 16];
                    for (int read; (read = await from.ReadAsync(part, stop).AsTask().WaitAsync(Patience, stop)) > 0;)
                    {
                        if (to.Length + read > package.Size) throw Damaged(package.Name);
                        await to.WriteAsync(part.AsMemory(0, read), stop);
                        progress.Report((done + to.Length) / (double)all);
                    }
                }
                done += package.Size;
                await Task.Run(() => Unpack(package, zip, fresh), stop);
            }
            if (!File.Exists(Path.Combine(fresh, Program))) throw Damaged("The new version");
            if (release.Signed is { } signed)
            {
                File.WriteAllBytes(Path.Combine(stage, "update.json"), signed.List);
                File.WriteAllBytes(Path.Combine(stage, "update.json.sig"), signed.Signature);
            }
            stop.ThrowIfCancellationRequested();
            return stage;
        }
        catch { Drop(stage); throw; }
    }

    /// <summary>What is left on the drive, or null where Windows doesn't say, as for a folder in a network.</summary>
    protected virtual long? Free()
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Throws away what was downloaded.</summary>
    public void Drop(string stage) { hold?.Dispose(); hold = null; Delete(stage); }

    /// <summary>Downloads a version and tries it out. From then on it is ready, also for a studio that opens later.</summary>
    public async Task<string> Prepare(Release release, IProgress<double> progress, CancellationToken stop)
    {
        string stage = await Download(release, progress, stop);
        try
        {
            await TryOut(stage);
            stop.ThrowIfCancellationRequested();
            Keep(stage, release.Version);
            return stage;
        }
        catch { Drop(stage); throw; }
    }

    public static void Keep(string stage, string version) => File.WriteAllText(Path.Combine(stage, "ready"), version);

    /// <summary>
    /// What an earlier session made ready and nobody put in place. Everything is checked again: since then a virus scanner may have taken a file.
    /// </summary>
    public (string Stage, Release Release)? Kept()
    {
        (string Stage, Release Release)? best = null;
        foreach (string stage in Directory.GetDirectories(root, ".update-*").Where(s => File.Exists(Path.Combine(s, "ready"))))
            try
            {
                var release = Read(File.ReadAllBytes(Path.Combine(stage, "update.json")), File.ReadAllBytes(Path.Combine(stage, "update.json.sig")));
                var version = Short(new(release.Version));
                if (version <= Current && Missing(release) == 0 || best != null && version <= Short(new(best.Value.Release.Version))) continue;
                if (Whole(stage, release)) best = (stage, release);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
        if (best is { } found && hold == null)
            try { hold = new(Path.Combine(found.Stage, "in-use"), FileMode.Create, FileAccess.Write, FileShare.Delete); }
            catch (IOException) { return null; }
        return best;
    }

    /// <summary>Whether each file of a version is in this folder, or in place already.</summary>
    bool Whole(string stage, Release release) => release.Packages.All(p => p.Files.All(f =>
        Hash(Path.Combine(stage, "new", f.Path)) == f.Sha256 || f.Path != Program && Hash(Path.Combine(root, f.Path)) == f.Sha256));

    /// <summary>The same for one that has been ready for a while, before it takes the place of this version.</summary>
    public string Checked(string stage, Release release)
    {
        if (Whole(stage, release)) return stage;
        Drop(stage);
        throw new UpdateStopped("The new version isn't complete any more", "One of its files is gone or changed since the download. A virus scanner may have taken it. Look at what it has blocked, then try again.");
    }

    static InvalidDataException Damaged(string what) => new($"{what} didn't arrive as it was released. Try again in a few minutes.");

    static void Unpack(Release.Package package, string path, string fresh)
    {
        if (Hash(path) != package.Sha256) throw Damaged(package.Name);
        using (var zip = ZipFile.OpenRead(path))
            foreach (var file in package.Files)
            {
                string to = Path.Combine(fresh, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                (zip.GetEntry(file.Path) ?? throw Damaged(file.Path)).ExtractToFile(to);
                if (Hash(to) != file.Sha256) throw Damaged(file.Path);
            }
        File.Delete(path);
    }

    /// <summary>
    /// Runs the new version once before it replaces anything, to see that it can start on this PC. If it refuses, what it says goes to the user.
    /// Later versions must keep answering "pictures --version" within a minute, with exit code 0 and without a window.
    /// </summary>
    protected virtual async Task TryOut(string stage)
    {
        var how = new ProcessStartInfo(Path.Combine(stage, "new", Program), ["pictures", "--version"]) { WorkingDirectory = root, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        how.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";     // .NET's own message would wait for a click
        using var next = Process.Start(how)!;
        string said = "";
        try
        {
            said = await next.StandardOutput.ReadToEndAsync().WaitAsync(2 * Patience);
            await next.WaitForExitAsync().WaitAsync(Patience);
            if (next.ExitCode == 0) return;
        }
        catch (TimeoutException) { next.Kill(); await next.WaitForExitAsync(); }
        throw next.ExitCode == unchecked((int)0x80008096) ? NeedsRuntime() : new UpdateStopped("The new version doesn't start here", said.Trim() is { Length: > 0 } reason ? reason : Blocked);
    }

    protected static UpdateStopped NeedsRuntime()
    {
        const string page = "https://dotnet.microsoft.com/download/dotnet";
        return new("Windows needs something first", $"The new version needs a newer .NET Desktop Runtime for Windows x64. It is free and comes from Microsoft: {page}. Install it, then try again.", page);
    }

    internal const string Blocked = "A virus scanner may be holding it back. Look at what it has blocked, then try again.";

    static string Ready(int studio) => $"AetherFrameUpdate{studio}";

    /// <summary>
    /// Starts the new version from its folder. Returns once it runs and waits for this studio to close. It isn't ready for another studio from
    /// then on: one that fails would otherwise be tried again at every opening.
    /// Later versions must keep understanding "update" and the number of the studio's process, and the name of the event.
    /// </summary>
    public virtual async Task HandOver(string stage)
    {
        try
        {
            File.Delete(Path.Combine(stage, "ready"));
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Ready(Environment.ProcessId));
            using var next = Process.Start(new ProcessStartInfo(Path.Combine(stage, "new", Program), ["update", Environment.ProcessId.ToString()]) { WorkingDirectory = root })!;
            await Task.Run(() =>
            {
                for (var clock = Stopwatch.StartNew(); !ready.WaitOne(200);)
                {
                    if (!next.HasExited && clock.Elapsed < 2 * Patience) continue;
                    if (!next.HasExited) next.Kill();
                    throw new UpdateStopped("The new version doesn't start here", Blocked);
                }
            });
        }
        catch { Drop(stage); throw; }
    }

    /// <summary>The version that the last update replaced, for as long as its files are kept.</summary>
    public (string Folder, Version Version)? Earlier() => Directory.GetDirectories(root, ".update-*")
        .Where(s => File.Exists(Path.Combine(s, "old", "runtime", "dinput8.dll")) || !File.Exists(Path.Combine(s, "new", "runtime", "dinput8.dll")))       // whole, with its engine
        .Select(s => Path.Combine(s, "old")).Where(f => File.Exists(Path.Combine(f, Program)))
        .Select(f => (f, VersionIn(f)))
        .Where(o => o.Item2 > new Version() && o.Item2 < Current).OrderByDescending(o => o.Item2).Cast<(string, Version)?>().FirstOrDefault();

    /// <summary>Makes the version before this one ready to take its place again, for HandOver. This one is left out from then on.</summary>
    public string Return()
    {
        string old = Earlier()?.Folder ?? throw new FileNotFoundException("The earlier version isn't there any more.");
        string stage = Path.Combine(root, $".update-{Guid.NewGuid().ToString("N")[..8]}");
        try
        {
            Directory.CreateDirectory(stage);
            hold = new(Path.Combine(stage, "in-use"), FileMode.Create, FileAccess.Write, FileShare.Delete);
            foreach (string file in Directory.GetFiles(old, "*", SearchOption.AllDirectories)) Copy(file, Path.Combine(stage, "new", Path.GetRelativePath(old, file)));
            File.WriteAllText(Skipped, Current.ToString());
            return stage;
        }
        catch { Drop(stage); throw; }
    }

    // ---- in a picture run ---------------------------------------------------------------

    /// <summary>What a picture run says at its end when there is a newer version. Mostly AI agents read this, so it says who decides.</summary>
    /// <param name="asked">Someone wants to know: says it of a skipped version too, and when there is nothing to say.</param>
    public async Task<string?> News(bool asked = false)
    {
        try
        {
            if (await Check() is not { } release) return asked ? "This is the newest version." : null;
            if (!asked && LeftOut(release)) return null;
            return Repairs(release) ? $"""

                Files of AetherFrame {Current} are missing. A virus scanner may have removed them.
                Bringing them back is the user's choice, so ask them first.
                  To bring them back: pictures.cmd --update
                """ : $"""

                AetherFrame {release.Version} is available. This is version {Current}.{(string.Join(" ", release.Since(Current)) is { Length: > 0 } fresh ? $" What's new: {fresh}" : "")}
                Updating is the user's choice, so ask them first. It downloads {Size(release)}.
                  To update:                                   pictures.cmd --update
                  To hear nothing more until the next version: pictures.cmd --update skip
                """;
        }
        // Offline, or nothing usable there: the pictures are fine without.
        catch (Exception e) { return asked ? $"Couldn't find out whether there is a newer version. {e.Message}" : null; }
    }

    /// <summary>No more word of this version. If it was downloaded already, it isn't put in place either.</summary>
    public void Skip(Release release)
    {
        File.WriteAllText(Skipped, release.Version);
        foreach (string mark in Directory.GetDirectories(root, ".update-*").Select(s => Path.Combine(s, "ready")).Where(File.Exists))
            if (File.ReadAllText(mark) == release.Version) File.Delete(mark);
    }

    /// <summary>Whether the user wants to hear nothing more of this version. Lost files are another matter.</summary>
    public bool LeftOut(Release release) => !Repairs(release) && File.Exists(Skipped) && File.ReadAllText(Skipped).Trim() == release.Version;

    /// <summary>Updates without the studio. Only when nothing else uses this copy.</summary>
    public async Task InstallHere(Release release, IProgress<double>? progress = null)
    {
        CheckAlone();
        string stage = Kept() is { } kept && kept.Release.Version == release.Version ? kept.Stage : await Download(release, progress ?? new Progress<double>(), default);
        try
        {
            await TryOut(stage);
            File.Delete(Path.Combine(stage, "ready"));      // as in HandOver
            Install(root, stage, last: CheckAlone);
        }
        catch { Drop(stage); throw; }
    }

    void CheckAlone()
    {
        if (InUse(true)) throw new IOException("AetherFrame is open. Close its window, or wait until its other picture runs have finished, then update again.");
    }

    /// <summary>Whether another AetherFrame uses this copy: beside the studio, that is a picture run.</summary>
    /// <param name="unsure">What to say of one that is run by someone else, perhaps from here.</param>
    public virtual bool InUse(bool unsure = false)
    {
        foreach (var other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Program)))
            using (other)
            {
                if (other.Id == Environment.ProcessId) continue;
                try { if (Path.Combine(root, Program).Equals(other.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) return true; }
                catch (InvalidOperationException) { }       // closed by now
                catch (System.ComponentModel.Win32Exception) { if (unsure) return true; }
            }
        return false;
    }

    // ---- in the new version, started from its folder ----------------------------------

    /// <summary>The studio's folder, when this program was started from the folder of an update.</summary>
    public static string? RootOf(string folder) =>
        Directory.GetParent(Path.TrimEndingDirectorySeparator(folder)) is { Parent: { } root } stage && stage.Name.StartsWith(".update-") ? root.FullName : null;

    /// <summary>
    /// Lets the studio close, and waits until nothing uses its program any more: a picture run does too.
    /// Nobody can start the program while what this returns is open. A run that begins in the old program and goes on in the new one would fail.
    /// </summary>
    public static async Task<Stream> WaitFor(int studio, string root, CancellationToken stop)
    {
        Process? old = null;
        try { old = Process.GetProcessById(studio); } catch (ArgumentException) { }        // closed already
        if (EventWaitHandle.TryOpenExisting(Ready(studio), out var ready)) using (ready) ready.Set();
        if (old != null) using (old) await old.WaitForExitAsync(stop);
        for (; ; await Task.Delay(300, stop))
            try { return File.Open(Path.Combine(root, Program), FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete); }
            catch (FileNotFoundException) { return Stream.Null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Puts the new files in place, the program last: until then the old studio is complete and still fits its engine.
    /// A full disk shows before anything changes, and when a file can't be replaced the others get their old contents back.
    /// </summary>
    /// <param name="was">What ProgramIn said when this update began to wait. When another update was faster, this one does nothing and says false.</param>
    /// <param name="held">What WaitFor returned.</param>
    /// <param name="last">A last look, once everything is copied, before the first file is replaced.</param>
    public static bool Install(string root, string stage, string? was = null, Stream? held = null, Action? last = null)
    {
        using var program = held;
        using var alone = Alone(root);
        if (was != null && was != ProgramIn(root)) return false;
        string fresh = Path.Combine(stage, "new"), old = Path.Combine(stage, "old");
        string[] files = [.. Directory.GetFiles(fresh, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(fresh, f)).OrderBy(f => f == Program)];
        string settings = Path.Combine(root, "library", "studio.json");
        List<string> done = [];
        try
        {
            // An earlier version drops the settings it doesn't know. These are for going back to it.
            if (File.Exists(settings)) Copy(settings, Path.Combine(root, "library", "studio-before-update.json"));
            foreach (string file in files)
            {
                if (File.Exists(Path.Combine(root, file))) Copy(Path.Combine(root, file), Path.Combine(old, file));
                Copy(Path.Combine(fresh, file), Path.Combine(root, file + ".new"));
            }
            last?.Invoke();
            foreach (string file in files)
            {
                if (file == Program) program?.Dispose();
                Move(Path.Combine(root, file + ".new"), Path.Combine(root, file), file == Program ? Path.Combine(old, file) : null);
                done.Add(file);
            }
        }
        catch
        {
            foreach (string file in files.Where(f => done.Contains(f) || !File.Exists(Path.Combine(root, f))))
                if (File.Exists(Path.Combine(old, file))) Replace(Path.Combine(old, file), Path.Combine(root, file));
                else Remove(Path.Combine(root, file));
            foreach (string file in files) Remove(Path.Combine(root, file + ".new"));
            throw;
        }
        return true;
    }

    public static string ProgramIn(string root) => Hash(Path.Combine(root, Program));

    /// <summary>The version of the program in a folder. 0.0 if there is none.</summary>
    public static Version VersionIn(string folder)
    {
        try { return FileVersionInfo.GetVersionInfo(Path.Combine(folder, Program)) is var v ? Short(new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart)) : new(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(); }
    }

    /// <summary>One update at a time.</summary>
    static FileStream Alone(string root, TimeSpan? patience = null)
    {
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(100))
            try { return new(Path.Combine(root, ".updating"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception e) when (clock.Elapsed < (patience ?? Patience) && e is IOException or UnauthorizedAccessException) { }
    }

    // ---- at every start ---------------------------------------------------------------

    /// <summary>Puts this version's engine into the benchmark copy when another one is there: after an update, or when a virus scanner took it.</summary>
    public static void FitEngine(string root)
    {
        foreach (string name in new[] { "dinput8.dll", "skin.bin" })
            if (Fact(name) is { Length: > 0 } hash) FitEngine(root, name, hash);
    }

    public static void FitEngine(string root, string name, string hash)
    {
        string source = Path.Combine(root, "runtime", name), installed = Path.Combine(root, "benchmark", "game", name);
        if (Hash(installed) == hash) return;
        if (Hash(source) != hash)
            throw new InvalidDataException($"The engine file {name} is missing or isn't the one of this version. A virus scanner may have removed it. The line at the bottom left or pictures.cmd --update brings it back. Without those, extract the AetherFrame ZIP over this folder again.");
        try
        {
            using var alone = Alone(root);
            if (Hash(installed) != hash) Replace(source, installed);        // another run that starts too may have been faster, and uses it already
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The engine file {name} can't be updated. Wait for picture runs to finish, then start again.\n\n{e.Message}", e);
        }
    }

    internal static string BenchmarkProgram(string root) => Path.Combine(root, "benchmark", "game", "ffxiv_dx11.exe");

    /// <summary>A name of its own in Task Manager. Replacing the benchmark can leave the old program under that name.</summary>
    public static string EnginePath(string root)
    {
        string original = BenchmarkProgram(root), folder = Path.GetDirectoryName(original)!;
        string engine = Path.Combine(folder, "aetherframe_engine.exe");
        try
        {
            if (SameEngine(original, engine)) return engine;
            using var alone = Alone(root, TimeSpan.FromSeconds(2));      // every start would wait where this folder can only be read
            if (SameEngine(original, engine)) return engine;      // another start made it
            File.Delete(engine);
            if (!CreateHardLinkW(engine, original, 0) && Marshal.GetLastPInvokeError() is 1 or 50)     // invalid function or not supported, as on FAT
            {
                string copy = Path.Combine(folder, Path.GetRandomFileName());
                try { File.Copy(original, copy); File.Move(copy, engine); }
                finally { Remove(copy); }
            }
            if (SameEngine(original, engine)) return engine;      // even "already exists" doesn't say what is there
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // e.g. an earlier engine is still running
        return original;
    }

    static bool SameEngine(string original, string engine)
    {
        if (!File.Exists(engine) || File.GetAttributes(engine).HasFlag(FileAttributes.ReparsePoint)) return false;
        using var a = File.OpenRead(original);
        using var b = File.OpenRead(engine);
        const int FileIdInfo = 18;
        int size = Marshal.SizeOf<FileId>();
        if (GetFileInformationByHandleEx(a.SafeFileHandle, FileIdInfo, out var first, size) &&
            GetFileInformationByHandleEx(b.SafeFileHandle, FileIdInfo, out var second, size) &&
            first.Volume == second.Volume && first.Number == second.Number && first.Number != Guid.Empty) return true;
        // A copy has its own file number. Even the same length and date can belong to another program.
        return a.Length == b.Length && SHA256.HashData(a).SequenceEqual(SHA256.HashData(b));
    }

    [StructLayout(LayoutKind.Sequential)] struct FileId { public ulong Volume; public Guid Number; }
    [DllImport("kernel32")] static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int property, out FileId id, int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    /// <summary>Deletes what updates left behind. The program of the last one may still be closing.</summary>
    /// <param name="worked">This version has shown her for a while. Until then the files of the earlier one stay, for going back to it.</param>
    /// <param name="current">Another version than this one, for tests.</param>
    public static void Tidy(string root, bool worked = true, Version? current = null)
    {
        string[] folders = Directory.GetDirectories(root, ".update-*");
        string? back = worked ? null : folders.Where(f => VersionIn(Path.Combine(f, "old")) is var v && v > new Version() && v < (current ?? This)).MaxBy(f => VersionIn(Path.Combine(f, "old")));
        foreach (string folder in folders.Where(f => f != back && !Waits(f)))
            for (int tries = 20; tries > 0 && !Delete(folder); tries--) Thread.Sleep(500);
        // Going back needs only what was replaced. Where the old engine was gone already, Earlier knows that from the new one, so then that stays
        if (back == null || !File.Exists(Path.Combine(back, "old", "runtime", "dinput8.dll"))) return;
        try { Directory.Delete(Path.Combine(back, "new"), true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // gone by now, or the window of the update is still closing
    }

    /// <summary>Whether a newer version is ready in this folder and only waits for the studio to open.</summary>
    static bool Waits(string folder)
    {
        try { return Version.TryParse(File.ReadAllText(Path.Combine(folder, "ready")), out var version) && Short(version) > This; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>All or nothing: a folder can't be renamed while a program in it runs, such as an update that waits for a picture run.</summary>
    static bool Delete(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return true;
            string gone = folder.EndsWith("-gone") ? folder : folder + "-gone";
            if (gone != folder) Directory.Move(folder, gone);
            Directory.Delete(gone, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---- files ------------------------------------------------------------------------

    static string Hash(string path)
    {
        try { using var file = Open(path); return Convert.ToHexStringLower(SHA256.HashData(file)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ""; }
    }

    /// <summary>For reading, also while an update holds it.</summary>
    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static void Remove(string path) { if (File.Exists(path)) File.Delete(path); }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var source = Open(from);
        using var copy = File.Create(to);
        source.CopyTo(copy);
        copy.Flush(true);       // on the disk before it takes a name that matters
    }

    /// <summary>
    /// Takes the place of a file. A program that runs can only be replaced when it is kept somewhere: it goes on from there.
    /// That way there is no program at all for about a millisecond, so it is the second choice. pictures.cmd repairs it if the power goes just then.
    /// </summary>
    static void Move(string from, string to, string? keep = null)
    {
        for (int tries = 40; ; tries--)
            try
            {
                if (keep != null && tries < 40 && File.Exists(to)) File.Replace(from, to, keep, true);
                else File.Move(from, to, true);
                return;
            }
            catch (Exception e) when (tries > 0 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }      // being read, by a virus scanner
    }

    /// <summary>Copies next to the old file, then takes its place: a full disk or a power cut leaves the old one.</summary>
    static void Replace(string from, string to) { Copy(from, to + ".new"); Move(to + ".new", to); }
}
