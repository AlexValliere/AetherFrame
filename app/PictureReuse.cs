using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using static AetherFrame.PictureRun;

namespace AetherFrame;

/// <summary>One verified, complete job. A change to any output invalidates the whole job.</summary>
internal sealed record PictureReuse(string Folder, bool InPlace, PictureReuse.Record Saved)
{
    internal sealed record Record(int Format, string State, DateTimeOffset Started, string? Fingerprint,
        string[] Inputs, Package[] Packages, Photo[] Pictures, Entry[] Files, string[] Said, Note[] Notes, string? KeptFrom = null, Origin? Taken = null, Package[]? Before = null, string[]? Unread = null)
    {
        public IEnumerable<Entry> Outputs() => Pictures.SelectMany(p => p.Also.Prepend(p)).Concat(Files);
    }

    static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    /// <summary>What came up while the pictures were taken. The notes before that are about the words and packages of that command.</summary>
    internal IEnumerable<Note> Notes() => Saved.Notes.Where(n => !n.BeforeStart);

    /// <summary>A package after --go-on would count as a folder, and the pictures would show her without it.</summary>
    public static void CheckFolders(string[] earlier)
    {
        foreach (string folder in earlier)
            if (File.Exists(folder) || File.Exists(Path.Combine(folder, "meta.json")))
                throw new ArgumentException($"Give the package before --go-on. {folder} isn't a picture folder.");
            else if (!Directory.Exists(folder)) throw new ArgumentException($"There is no picture folder {folder} to go on from.");
    }

    /// <summary>The folder of one job has none of the others in it. The list it belongs to knows it.</summary>
    public static void CheckCommon(string[] earlier, IEnumerable<string> jobs)
    {
        string[] names = [.. jobs];
        if (names.Length == 0 || names.Contains("")) return;
        // A plain command with --every-option can go on from the folder of such a line.
        bool choices = names.All(n => PictureOptions.IsChoice("", n));
        foreach (string folder in earlier.Select(e => Path.TrimEndingDirectorySeparator(Path.GetFullPath(e))))
        {
            // The folder of a job can be the common folder of another list too.
            if (names.Any(n => File.Exists(Path.Combine(folder, n, "run.json"))) || PictureJobs.HasJobs(folder)) continue;
            for (string? common = Path.GetDirectoryName(folder); common != null; common = Path.GetDirectoryName(common))
                if (PictureJobs.Holds(common, Path.GetRelativePath(common, folder), choices))
                {
                    // The other combinations of a line lie beside this one, and not in the folder of the list.
                    string all = choices && PictureOptions.IsChoice("", Path.GetFileName(folder)) ? Path.GetDirectoryName(folder)! : common;
                    throw new ArgumentException($"{folder} holds the pictures of one job. Give --go-on the common folder, {all}.");
                }
        }
    }

    static bool Valid(Entry file, string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Bytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(file.SHA256, StringComparison.OrdinalIgnoreCase);
    }

    static string? Check(Record saved, PictureRun run, string folder)
    {
        if (saved.State != "finished") return saved.State == "failed" ? "the previous run failed" : "the previous run didn't finish";
        if (saved.Fingerprint == null) return "it was a regression";
        if (saved.Fingerprint != run.Fingerprint) return PictureInputs.Difference(saved.Inputs, run.Inputs);
        if (!saved.Inputs.SequenceEqual(run.Inputs) || saved.Notes.Any(n => n == null) ||
            saved.Pictures.Any(p => p == null || p.Said.Any(s => s == null) || !p.File.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) ||
            saved.Said.Any(s => s == null) || saved.Pictures.Length == 0 && run.Before.Length == 0 && !saved.Files.Any(f => f?.File == ThroughScan.FileName))
            return "the record is incomplete";
        if (saved.Unread is [var unread, ..]) return $"{unread} couldn't be read when it ended";
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in saved.Outputs())
        {
            if (file == null || !PictureArchive.OutputName(file.File) || !seen.Add(file.File)) return "the record has an invalid filename";
            if (!Valid(file, Path.Combine(folder, file.File))) return $"{file.File} is missing or changed";
        }
        return null;
    }

    static Record? Read(PictureRun run, string path, out string? why)
    {
        why = null;
        byte[] bytes = File.ReadAllBytes(path);
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                (!json.RootElement.TryGetProperty("Format", out var format) || !format.TryGetInt32(out int number) || number != run.Format))
            { why = "it was written by another version of AetherFrame"; return null; }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { why = "its run.json is damaged"; return null; }
        try { return JsonSerializer.Deserialize<Record>(bytes, Strict) ?? throw new JsonException(); }
        catch (JsonException) { why = "it was written by an older version of AetherFrame"; return null; }
    }

    // Another command holds the marker open while it works. A leftover file alone is harmless.
    internal static bool Busy(string folder)
    {
        string marker = Path.Combine(folder, ".in-use");
        if (!File.Exists(marker)) return false;
        try { File.OpenRead(marker).Dispose(); return false; }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
    }

    /// <param name="ours">The folders of all jobs of this command. What lies there moves aside, perhaps before it could be copied.</param>
    public static PictureReuse? Find(PictureRun run, string here, string[] earlier, bool check, IReadOnlySet<string> ours)
    {
        string prefix = run.Job == "" ? "" : run.Job + ": ";
        List<(string Folder, string Why)> reasons = [];
        here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(here));
        if (run.Fingerprint == null) reasons.Add((here, "regression cases always run"));
        else foreach (string folder in earlier.Select(root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, run.Job))))
            .Prepend(here).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(folder, "run.json");
            if (!File.Exists(path)) continue;
            bool same = here.Equals(folder, StringComparison.OrdinalIgnoreCase);
            try
            {
                // This command holds its own folder, unless it only checks.
                string? why = !same && ours.Contains(folder) ? "this command takes pictures there too" :
                    (!same || check) && Busy(folder) ? "another run is working in it" + (same ? ". Check again when it has ended" : "") : null;
                var saved = why == null ? Read(run, path, out why) : null;
                if (saved != null) why = Check(saved, run, folder);
                if (why != null) { reasons.Add((folder, why)); continue; }
                var match = new PictureReuse(folder, same, saved!);
                if (check) match.Announce(run, "would be kept");
                return match;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { reasons.Add((folder, "couldn't read its run.json or its files")); }
        }
        string again = prefix + (check ? "would be taken again" : "taken again");
        if (reasons.Count == 0) Console.WriteLine($"{again}, no run.json");
        else if (reasons is [var only] && only.Folder.Equals(here, StringComparison.OrdinalIgnoreCase)) Console.WriteLine($"{again}, {only.Why}");
        else
        {
            Console.WriteLine(again);
            foreach (var (folder, why) in reasons) Console.WriteLine($"      {folder}: {why}");
        }
        return null;
    }

    public IEnumerable<string> Names => Saved.Outputs().Select(f => f.File);

    void Announce(PictureRun run, string message)
    {
        int count = Saved.Pictures.Length;
        string prefix = run.Job == "" ? "" : run.Job + ": ";
        Console.WriteLine($"{prefix}{message}{(InPlace ? "" : $" from {Folder}")}, taken {Saved.Taken?.Started ?? Saved.Started:d MMM HH:mm} ({count} picture{(count == 1 ? "" : "s")})");
    }

    public void Keep(PictureRun run, string destination, PictureNotes notes, PictureComparison? comparison, IEnumerable<Action> outputs)
    {
        destination = Path.GetFullPath(destination);
        // Said just now, some of them under another name.
        var said = run.Notes.Select(n => n.Text).ToHashSet();
        // An archived run still says where the pictures were when first taken.
        var files = Saved.Files.Select(f => f.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Here(string line) => Path.IsPathFullyQualified(line) && files.Contains(Path.GetFileName(line))
            ? Path.Combine(destination, Path.GetFileName(line)) : line;
        if (!InPlace)
            foreach (var entry in Saved.Outputs())
            {
                string path = Path.Combine(destination, entry.File);
                File.Copy(Path.Combine(Folder, entry.File), path);
                File.SetCreationTimeUtc(path, DateTime.UtcNow);     // Windows may give it that of the file which just had this name
                if (!Valid(entry, path)) throw new IOException($"{entry.File} changed while copying it.");
            }
        run.Kept(this, Saved.Said.Select(Here), outputs);
        Announce(run, "kept");
        foreach (var photo in Saved.Pictures)
        {
            foreach (string line in photo.Said) Console.WriteLine(Here(line));
            comparison?.Taken(Path.Combine(destination, photo.File));
            foreach (var original in photo.Also.Where(f => f.File.EndsWith(", original.png", StringComparison.OrdinalIgnoreCase)))
                comparison?.Taken(Path.Combine(destination, original.File));
        }
        foreach (string line in Saved.Said) Console.WriteLine(Here(line));
        foreach (var note in Notes().Where(n => !said.Contains(n.Text))) notes.Report(run.Job, note.Text);
    }
}
