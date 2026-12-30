using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>One command's job folders, and the previous set of pictures they replace.</summary>
internal sealed partial class PictureArchive(string common) : IDisposable
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    readonly string root = Full(common);
    readonly List<IDisposable> locks = [];
    readonly Dictionary<string, bool> waiting = new(Names);
    string? earlier;
    // The picture folders that each saved comparison shows, or nothing if its report can't be read.
    readonly Dictionary<string, HashSet<string>?> pages = new(Names);
    // Pages that somebody keeps open. Waiting for them once is enough.
    readonly HashSet<string> refused = new(Names);

    static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public void Hold(string folder)
    {
        folder = Full(folder);
        string relative = Path.GetRelativePath(root, folder);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException($"The job folder {folder} is outside {root}.");
        try
        {
            // Take the name first even if the directory just appeared. Another command might
            // be between creating that directory and opening its .in-use marker.
            locks.Add(Turns.Reserve(folder));
            bool exists = Directory.Exists(folder);
            if (exists) locks.Add(Turns.Hold(folder));
            waiting.Add(folder, exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException(e.Message, e); }
    }

    public void Dispose()
    {
        for (int i = locks.Count - 1; i >= 0; i--) locks[i].Dispose();
    }

    /// <summary>Only once per job, before any files (including the engine log) are written.</summary>
    /// <param name="coming">Files that will be copied or written here at once. One of the same name moves too, whoever put it there.</param>
    public void Begin(string folder, string job, IEnumerable<string>? coming = null)
    {
        if (Aside(folder, job, coming) is var (count, destination))
            Console.WriteLine($"{(job == "" ? "" : job + ": ")}{count} earlier file{(count == 1 ? "" : "s")} moved to {destination}");
    }

    /// <summary>Files that no record names, just before new ones of the same names are written.</summary>
    /// <returns>Where they are now.</returns>
    public string Spare(string folder, string[] files)
    {
        folder = Full(folder);
        return Put(folder, files);
    }

    /// <summary>Pictures that this command replaces by nothing, because the package no longer has these choices. The folder is on hold already.</summary>
    /// <returns>Where they are now.</returns>
    public string? Retire(string folder, string job)
    {
        string? destination = Aside(folder, job)?.Destination;
        // Only our marker is left now, unless the user or a comparison put something here.
        locks[^1].Dispose();
        locks.RemoveAt(locks.Count - 1);
        Delete(folder);
        return destination;
    }

    static bool Delete(string empty)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(empty).Any()) return false;
            Patience.Try(() => Directory.Delete(empty));        // a virus scanner may be looking into it
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    (int Files, string Destination)? Aside(string folder, string job, IEnumerable<string>? coming = null)
    {
        folder = Full(folder);
        if (!waiting.Remove(folder, out bool held)) throw new InvalidOperationException($"No reservation for {folder}.");
        try
        {
            if (!held)
            {
                Directory.CreateDirectory(folder);
                locks.Add(Turns.Hold(folder));
            }
            string[] files = Previous(folder, coming ?? []);
            if (files.Length == 0)
            {
                Forget(folder);
                return null;
            }
            // A plain command took this job by itself once, and its own list of one job would go on telling of these pictures.
            if (!Names.Equals(folder, root) && PictureJobs.Holds(folder, ".", choices: true) && !PictureJobs.HasJobs(folder)) files = [PictureJobs.Name, .. files];
            int count = files.Sum(f => Path.Combine(folder, f) is var path && Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count() : 1);
            string destination = Put(folder, files);
            Forget(folder);
            foreach (string place in new[] { root, folder }.Distinct(Names)) Warn(place, folder, destination, job);
            return (count, destination);
        }
        // A problem with the folder says nothing about the health of a running engine.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException(e.Message, e); }
    }

    /// <summary>A command that wrote further down once has a list of its own there, and it would go on telling of these pictures.</summary>
    void Forget(string folder)
    {
        for (string at = folder; !Names.Equals(at, root); at = Path.GetDirectoryName(at)!)
            PictureJobs.Forget(at, Path.GetRelativePath(at, folder));
    }

    string Put(string folder, string[] files)
    {
        earlier ??= NewFolder();
        string destination = Names.Equals(folder, root) ? earlier : Path.Combine(earlier, Path.GetRelativePath(root, folder));
        Directory.CreateDirectory(destination);
        try { Move(folder, destination, files); }
        catch
        {
            // Everything is back. Leave no empty folder that looks like an earlier set.
            for (string at = destination; Delete(at); at = Path.GetDirectoryName(at)!)
                if (Names.Equals(at, earlier)) { earlier = null; break; }
            throw;
        }
        return destination;
    }

    string NewFolder()
    {
        // Distinct commands can have different jobs in the same root, even in the same second.
        using var gate = new Mutex(false, "AetherFramePictureArchive");
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            for (var time = DateTime.Now; ; time = time.AddSeconds(1))
            {
                string path = Path.Combine(root, $"earlier {time:yyyyMMdd-HHmmss}");
                if (!Path.Exists(path)) return Directory.CreateDirectory(path).FullName;
            }
        }
        finally { gate.ReleaseMutex(); }
    }

    static void Move(string from, string to, int wait = Patience.Longest) => Patience.Try(() =>
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }, wait);

    static void Move(string folder, string destination, string[] files)
    {
        // Wait for readers before the first file moves, or a command stopped meanwhile would leave the set in two places.
        int wait = Patience.Longest;
        try
        {
            // Each file has a wait of its own. A program that copies the set is always in one of them.
            foreach (string path in files.Select(f => Path.Combine(folder, f)).Where(File.Exists))
                Patience.Try(() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose());
        }
        // Some readers do allow a move, so try each file, but don't wait again.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { wait = 0; }
        int moved = 0;
        try
        {
            foreach (string name in files)
            {
                Move(Path.Combine(folder, name), Path.Combine(destination, name), wait);
                moved++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            string message = $"Couldn't move {Path.Combine(folder, files[moved])}. {e.Message}";
            while (moved > 0)
            {
                string name = files[--moved];
                try { Move(Path.Combine(destination, name), Path.Combine(folder, name)); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                { message += $" Couldn't put back {Path.Combine(destination, name)}. {back.Message}"; }
            }
            throw new InvalidOperationException(message, e);
        }
    }

    /// <summary>Written beside a picture before the picture itself, so a stopped run can leave them without it.</summary>
    internal static readonly string[] Measurements = [".what.json", ".parts.json", ".bones.json", ".contact.json", ".openings.json"];
    /// <summary>About all pictures of a job. Named cameras and sheets have a name or number of their own.</summary>
    internal static readonly HashSet<string> Reports = new(Names) { "Custom camera.json", "timeline.json", "layers.json", "bend.json", "gaps.json",
        "cloth.json", ThroughScan.FileName, "stripes.html", "light-steps.html", "frames.html" };

    // A record from elsewhere must never direct a move or a copy outside a job.
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    internal static bool OutputName(string name) =>
        !string.IsNullOrEmpty(name) && name.IndexOfAny(Invalid) < 0 && !Names.Equals(name, "jobs.json") &&
        !Names.Equals(name, "run.json") && (Path.GetExtension(name).ToLowerInvariant() is ".png" or ".fit" or ".json" ||
            Names.Equals(name, "stripes.html") || Names.Equals(name, "light-steps.html") || Names.Equals(name, "frames.html"));

    // RegressionRun makes one when its job's folder already exists, as it does here.
    static string? Regression(string path) =>
        Regex.Match(path, @"\A(comparison-[0-9]{8}-[0-9]{6}-[0-9]{3})(?:[\\/]|\z)", RegexOptions.IgnoreCase) is { Success: true } match ? match.Groups[1].Value : null;

    static bool Between(string comparison, DateTimeOffset first, DateTimeOffset last) =>
        DateTime.TryParseExact(comparison["comparison-".Length..], "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.None, out var made) &&
        made >= first.LocalDateTime.AddMilliseconds(-1) && made <= last.LocalDateTime;

    static string[] Previous(string folder, IEnumerable<string> coming)
    {
        string[] names = [.. Directory.EnumerateFiles(folder).Select(p => Path.GetFileName(p))];
        string[] folders = [.. Directory.EnumerateDirectories(folder).Select(p => Path.GetFileName(p)).Where(n => Regression(n) == n)];
        HashSet<string> move = new(coming, Names) { "run.json", "run.json.new", "engine.log" };
        bool finished = Recorded(Path.Combine(folder, "run.json"), move, out bool regression, out var started, out var ended);
        foreach (string name in names)
            if (Meshes().IsMatch(name)) move.Add(name);        // a list of them has no record
        // A regression that was taken again also has the folder of its first try. The studio may have put one of its own here.
        if (regression && started is { } first) move.UnionWith(folders.Where(n => Between(n, first, finished ? ended ?? first : DateTimeOffset.MaxValue)));
        // Versions before 1.7 kept no record, but every run of theirs left a log or a sheet. Without a trace of a run
        // these are somebody's own pictures. They stay, and PictureRun.Claim asks for the names it needs.
        if (!finished && (names.Contains("run.json", Names) || names.Any(n => Names.Equals(n, "engine.log") || Sheet().IsMatch(n))))
        {
            // A stopped capture can leave partial files which were never recorded. What is older than it isn't one of them.
            if (started is { } since) names = [.. names.Where(n => move.Contains(n) || Touched(Path.Combine(folder, n)) >= since.UtcDateTime)];
            move.UnionWith(Reports);
            move.Add("options.json");
            HashSet<string> stems = new(Names);
            foreach (string png in names.Where(n => n.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                string stem = Path.GetFileNameWithoutExtension(png);
                stems.Add(stem);
                stems.Add(stem + ", original");
            }
            foreach (string name in names)
            {
                if (!OutputName(name)) continue;
                if (Path.GetExtension(name).ToLowerInvariant() is ".png" or ".fit" || name.StartsWith("Camera ", StringComparison.OrdinalIgnoreCase) ||
                    Measurements.Any(m => name.EndsWith(m, StringComparison.OrdinalIgnoreCase)))
                    move.Add(name);
                else
                    for (int i = name.IndexOf('.'); i >= 0; i = name.IndexOf('.', i + 1))
                        if (stems.Contains(name[..i])) { move.Add(name); break; }
            }
        }
        // Move only files that are actually here, and keep the old record in place until the last move.
        return [.. folders.Concat(names).Where(move.Contains).OrderBy(n => Names.Equals(n, "run.json"))];
    }

    [GeneratedRegex(@"\Asheet \d+\.png\z", RegexOptions.IgnoreCase)]
    private static partial Regex Sheet();
    [GeneratedRegex(@"\Ameshes(?:, .*)?\.json\z", RegexOptions.IgnoreCase)]
    private static partial Regex Meshes();

    // A copy keeps the time of its original, but it is made at a time of its own.
    static DateTime Touched(string path) =>
        File.GetLastWriteTimeUtc(path) is var written && File.GetCreationTimeUtc(path) is var made && made > written ? made : written;

    static bool Recorded(string path, HashSet<string> move, out bool regression, out DateTimeOffset? started, out DateTimeOffset? ended)
    {
        (regression, started, ended) = (false, null, null);
        if (!File.Exists(path)) return false;
        try
        {
            using var json = JsonDocument.Parse(Patience.Read(path));
            var run = json.RootElement;
            void Add(JsonElement entry)
            {
                if (entry.GetProperty("File").GetString() is not { } name) return;
                if (OutputName(name)) move.Add(name);
                else if (Regression(name) is { } sub) move.Add(sub);
            }
            // Only a regression makes such folders, and only its record has no fingerprint.
            regression = !run.TryGetProperty("Fingerprint", out var at) || at.ValueKind == JsonValueKind.Null;
            if (run.TryGetProperty("Started", out at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var time)) started = time;
            if (run.TryGetProperty("Ended", out at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out time)) ended = time;
            if (run.TryGetProperty("Files", out var files))
                foreach (var file in files.EnumerateArray()) Add(file);
            if (run.TryGetProperty("Unread", out var unread) && unread.ValueKind == JsonValueKind.Array)
                move.UnionWith(unread.EnumerateArray().Select(u => u.GetString() ?? "").Where(OutputName));
            if (run.TryGetProperty("Pictures", out var pictures))
                foreach (var picture in pictures.EnumerateArray())
                {
                    Add(picture);
                    if (picture.TryGetProperty("Also", out var also))
                        foreach (var file in also.EnumerateArray()) Add(file);
                }
            return run.GetProperty("State").GetString() == "finished";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        { return false; }
    }

    static string FolderOf(string set, string picture) => Full(Path.GetDirectoryName(Path.Combine(set, picture))!);

    HashSet<string>? Shown(string page)
    {
        if (pages.TryGetValue(page, out var known)) return known;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(page, "comparison.json")));
            var report = json.RootElement;
            string current = report.GetProperty("Current").GetString()!;
            string[] sets = [.. report.GetProperty("Earlier").EnumerateArray().Select(e => e.GetString()!)];
            HashSet<string> folders = new(Names);
            // Checks such as Clipping are findings and not pairs.
            foreach (var pair in new[] { "Pairs", "Findings" }.SelectMany(n => report.TryGetProperty(n, out var list) ? list.EnumerateArray() : default))
            {
                string picture = pair.GetProperty("Picture").GetString()!;
                folders.Add(FolderOf(current, picture));
                // The page lies in that folder and has relative links, which still work after both were renamed.
                folders.Add(FolderOf(Path.GetDirectoryName(page)!, picture));
                folders.Add(FolderOf(sets[pair.GetProperty("Baseline").GetInt32()],
                    pair.TryGetProperty("EarlierPicture", out var other) && other.GetString() is { } name ? name : picture));
            }
            return pages[page] = folders;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or
            ArgumentException or FormatException or IndexOutOfRangeException)
        { return pages[page] = null; }
    }

    // A page keeps the first place each of its jobs moved to. What moves later was taken after the page.
    void Warn(string folder, string pictures, string destination, string job)
    {
        const string end = "<!-- moved --></p>";
        string[] reports;
        try { reports = Directory.GetDirectories(folder, "picture-comparison-*"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Console.WriteLine($"Warning: Couldn't find the old comparisons in {folder}. {e.Message}"); return; }
        foreach (string sub in reports)
            try
            {
                string page = Path.Combine(sub, "comparison.html");
                if (File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint) || !File.Exists(page) ||
                    File.GetAttributes(page).HasFlag(FileAttributes.ReparsePoint)) continue;
                if (Shown(sub)?.Contains(pictures) == false) continue;
                string html = File.ReadAllText(page);
                string mark = $"<span data-moved=\"{WebUtility.HtmlEncode(pictures)}\">", name = WebUtility.HtmlEncode(job);
                // The second is what earlier versions wrote, once for all jobs.
                if (html.Contains(mark, StringComparison.OrdinalIgnoreCase) || html.Contains("<p id=\"moved\">")) continue;
                string start = $"<p data-to=\"{WebUtility.HtmlEncode(earlier)}\">";
                int at = html.IndexOf(start, StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && html.IndexOf(end, at, StringComparison.Ordinal) is >= 0 and var close) html = html.Insert(close, $"{mark}, {name}</span>");
                else html = html.Insert(Math.Max(0, html.IndexOf("<header>", StringComparison.Ordinal)),
                    $"{start}<strong>Pictures have moved to {WebUtility.HtmlEncode(earlier)}. Current links may show newer pictures.</strong> {mark}{name}</span>{end}\n");
                string temp = Path.Combine(sub, Path.GetRandomFileName());
                try
                {
                    File.WriteAllText(temp, html);
                    // It may be free by the next job, but nobody waits for it again.
                    Patience.Try(() => File.Move(temp, page, overwrite: true), refused.Contains(sub) ? 0 : Patience.Longest);
                }
                finally { File.Delete(temp); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (refused.Add(sub)) Console.WriteLine($"Warning: Couldn't mark the old comparison in {sub}. {e.Message}");
            }
    }
}
