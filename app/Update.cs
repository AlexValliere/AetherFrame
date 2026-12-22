using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>A released version, as listed in its signed update.json. A package is only downloaded when one of its files differs here.</summary>
public sealed record Release(string Version, Release.Package[] Packages, string Notes = "")
{
    public sealed record Package(string Name, long Size, string Sha256, Item[] Files);
    public sealed record Item(string Path, string Sha256);
}

/// <summary>
/// Updates a copy that was made with Setup.cmd. The studio downloads and checks the new version in a folder of its own, .update-…, and
/// starts the new AetherFrame.exe from there. That one waits until the studio is closed, puts the files in place and opens it again.
/// A picture run has nothing to open again: it puts the files in place itself.
/// </summary>
public sealed partial class Updates(string root, string address, string key, Version current, HttpClient http)
{
    public const string Program = "AetherFrame.exe";
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>What the packager wrote into this version. Empty in a build of one's own, which then has no updates and no check of its engine.</summary>
    static string Fact(string name) =>
        typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value ?? "";

    /// <summary>Null for a build of one's own, and in a folder that Setup.cmd didn't make.</summary>
    public static Updates? For(string root) =>
        Fact("UpdateAddress") is { Length: > 0 } address && File.Exists(Path.Combine(root, "benchmark", ".aetherframe-setup-v1"))
            ? new(root, address, Fact("UpdateKey"), This, new() { Timeout = Patience, MaxResponseContentBufferSize = 1 << 20 })
            : null;

    public static Version This => Short(typeof(Updates).Assembly.GetName().Version!);
    static Version Short(Version v) => v.Build > 0 ? new(v.Major, v.Minor, v.Build) : new(v.Major, v.Minor);

    /// <summary>The version of this studio, such as 1.2.</summary>
    public Version Current => Short(current);

    string Skipped => Path.Combine(root, "library", "skipped-update.txt");
    FileStream? hold;       // keeps Tidy, in another run, away from what is being downloaded

    // ---- in the old version ---------------------------------------------------------

    /// <summary>The released version, if it is newer than this one, or if it is this one and its engine is no longer in the runtime folder.</summary>
    public async Task<Release?> Check()
    {
        byte[] list = await http.GetByteArrayAsync(address + "update.json");
        byte[] signature = await http.GetByteArrayAsync(address + "update.json.sig");
        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        if (!signer.VerifyData(list, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("The list of the new version isn't signed by the makers of AetherFrame.");
        var release = JsonSerializer.Deserialize<Release>(list, JsonSerializerOptions.Web) ?? throw new InvalidDataException("The list of the new version is empty.");
        foreach (var package in release.Packages)
            if (!Name().IsMatch(package.Name) || package.Files.Any(f => !Allowed(f.Path))) throw new InvalidDataException("The list of the new version names a file that isn't part of AetherFrame.");
        bool Lost(Release.Item file) => file.Path.StartsWith("runtime/") && !File.Exists(Path.Combine(root, file.Path));
        return Short(new(release.Version)) > Current || Repairs(release) && release.Packages.Any(p => p.Files.Any(Lost)) ? release : null;
    }

    /// <summary>Whether this brings back lost files of the version in use. Virus scanners take the engine at times.</summary>
    public bool Repairs(Release release) => Short(new(release.Version)) == Current;

    [GeneratedRegex(@"^[A-Za-z0-9_+-](?:[A-Za-z0-9_+.-]*[A-Za-z0-9_+-])?$")] private static partial Regex Name();

    /// <summary>An update never touches the outfits and settings, nor the benchmark copy.</summary>
    static bool Allowed(string path) => path.Split('/') is var parts && parts.All(p => Name().IsMatch(p)) && parts[0].ToLowerInvariant() is not ("library" or "benchmark");

    /// <summary>The program always, and each package in which another file differs here.</summary>
    Release.Package[] Wanted(Release release) => [.. release.Packages.Where(p => p.Files.Any(f => f.Path == Program || Hash(Path.Combine(root, f.Path)) != f.Sha256))];

    /// <summary>What the user would download, such as 138 MB.</summary>
    public string Size(Release release) => $"{Math.Max(1, (int)Math.Round(Wanted(release).Sum(p => p.Size) / 1e6))} MB";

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
            stop.ThrowIfCancellationRequested();
            return stage;
        }
        catch { Drop(stage); throw; }
    }

    void Drop(string stage) { hold?.Dispose(); Delete(stage); }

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
    async Task TryOut(string stage)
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
        throw new IOException(next.ExitCode == unchecked((int)0x80008096)
            ? "The new version needs a newer .NET Desktop Runtime for Windows x64. Install it from https://dotnet.microsoft.com/download/dotnet, then update again."
            : said.Trim() is { Length: > 0 } reason ? reason : "The new version doesn't start on this PC. A virus scanner may be holding it back.");
    }

    static string Ready(int studio) => $"AetherFrameUpdate{studio}";

    /// <summary>
    /// Starts the new version from its folder. Returns once it runs and waits for this studio to close.
    /// Later versions must keep understanding "update" and the number of the studio's process, and the name of the event.
    /// </summary>
    public async Task HandOver(string stage)
    {
        try
        {
            await TryOut(stage);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Ready(Environment.ProcessId));
            using var next = Process.Start(new ProcessStartInfo(Path.Combine(stage, "new", Program), ["update", Environment.ProcessId.ToString()]) { WorkingDirectory = root })!;
            await Task.Run(() =>
            {
                for (var clock = Stopwatch.StartNew(); !ready.WaitOne(200);)
                {
                    if (!next.HasExited && clock.Elapsed < 2 * Patience) continue;
                    if (!next.HasExited) next.Kill();
                    throw new IOException("The new version didn't open. A virus scanner may be holding it back.");
                }
            });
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
            if (!asked && File.Exists(Skipped) && File.ReadAllText(Skipped).Trim() == release.Version) return null;
            return Repairs(release) ? $"""

                Files of AetherFrame {Current} are missing. A virus scanner may have removed them.
                Bringing them back is the user's choice, so ask them first.
                  To bring them back: pictures.cmd --update
                """ : $"""

                AetherFrame {release.Version} is available. This is version {Current}.{(release.Notes == "" ? "" : $" What's new: {release.Notes}")}
                Updating is the user's choice, so ask them first. It downloads {Size(release)}.
                  To update:                                   pictures.cmd --update
                  To hear nothing more until the next version: pictures.cmd --update skip
                """;
        }
        // Offline, or nothing usable there: the pictures are fine without.
        catch (Exception e) { return asked ? $"Couldn't find out whether there is a newer version. {e.Message}" : null; }
    }

    public void Skip(Release release) => File.WriteAllText(Skipped, release.Version);

    /// <summary>Updates without the studio. Only when nothing else uses this copy.</summary>
    public async Task InstallHere(Release release, IProgress<double>? progress = null)
    {
        CheckAlone();
        string stage = await Download(release, progress ?? new Progress<double>(), default);
        try
        {
            await TryOut(stage);
            Install(root, stage, last: CheckAlone);
        }
        catch { Drop(stage); throw; }
    }

    void CheckAlone()
    {
        foreach (var other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Program)))
            using (other)
            {
                if (other.Id == Environment.ProcessId) continue;
                try { if (!Path.Combine(root, Program).Equals(other.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) continue; }
                catch (InvalidOperationException) { continue; }     // closed by now
                catch (System.ComponentModel.Win32Exception) { }        // run by someone else, perhaps from here
                throw new IOException("AetherFrame is open. Close its window, or wait until its other picture runs have finished, then update again.");
            }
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

    /// <summary>One update at a time.</summary>
    static FileStream Alone(string root)
    {
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(100))
            try { return new(Path.Combine(root, ".updating"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception e) when (clock.Elapsed < Patience && e is IOException or UnauthorizedAccessException) { }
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
            throw new InvalidDataException($"The engine file {name} is missing or isn't the one of this version. A virus scanner may have removed it. The button at the top left or pictures.cmd --update brings it back. Without those, extract the AetherFrame ZIP over this folder again.");
        try { Replace(source, installed); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The engine file {name} can't be updated. Wait for picture runs to finish, then start again.\n\n{e.Message}", e);
        }
    }

    /// <summary>Deletes what updates left behind. The program of the last one may still be closing.</summary>
    public static void Tidy(string root)
    {
        foreach (string folder in Directory.GetDirectories(root, ".update-*"))
            for (int tries = 20; tries > 0 && !Delete(folder); tries--) Thread.Sleep(500);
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
