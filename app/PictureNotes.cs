using System.IO;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>One command's notes, in the order they came up. Views and retries can raise the same one many times.</summary>
internal sealed class PictureNotes(TextWriter output)
{
    const string Heading = "AetherFrame notes and warnings";
    readonly HashSet<string> seen = [];
    readonly List<(string Job, string Message, string Text, bool Quiet)> lines = [];

    /// <param name="quiet">Only for the file. The console has it from another job.</param>
    public void Report(string job, string message, bool quiet = false)
    {
        // Keep one physical line per job and message, including multiline engine errors.
        message = message.ReplaceLineEndings(" ");
        string line = job == "" ? message : $"{job}: {message}";
        if (!seen.Add(line)) return;
        lines.Add((job, message, line, quiet));
        if (!quiet) output.WriteLine(line);
    }

    public bool Any => lines.Count > 0;

    public void Repeat(ISet<string>? alreadyReplayed = null)
    {
        // If only a kept job has said it aloud, the first other one that has it too says it here.
        HashSet<string> told = [];
        var repeat = lines.Where(l => alreadyReplayed?.Contains(l.Job) != true && (told.Add(l.Message) || !l.Quiet)).ToArray();
        int kept = lines.Select(l => l.Job).Where(j => alreadyReplayed?.Contains(j) == true).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (repeat.Length == 0 && kept == 0) return;
        output.WriteLine();
        if (repeat.Length > 0) output.WriteLine(Heading);
        foreach (var line in repeat) output.WriteLine(line.Text);
        if (kept > 0) output.WriteLine($"{kept} kept job{(kept == 1 ? " has" : "s have")} notes too, in this file:");
    }

    /// <param name="list">The file of --jobs, if all of its lines were read.</param>
    public void Save(string folder, IEnumerable<string> jobs, string? list = null)
    {
        // Two job lists can take pictures in different subfolders of the same parent.
        // Serialize only the short read/merge/write, never the captures themselves.
        var ran = jobs.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ran.Count == 0) return;
        using var gate = new Mutex(false, "AetherFramePictureNotes");
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { } // acquired after the previous writer stopped
        try { Merge(folder, ran, list); }
        finally { gate.ReleaseMutex(); }
    }

    static string Key(string job) => job.Replace('/', '\\');

    // Older files use the same job prefix. A colon can't occur in a job folder.
    static string Owner(string line)
    {
        int end = line.IndexOf(": ", StringComparison.Ordinal);
        if (end < 0 || line.StartsWith("FAILED. ")) return "";
        string prefix = line[..end];
        // A job can have one of these names too. Its own notes then name a kind once more.
        return prefix is "Note" or "Warning" or "Before" && !Kinds.Append(Skipped).Any(line[(end + 2)..].StartsWith) ? "" : Key(prefix);
    }

    // The notes of a job go with its folder. Keep a line that only looks like one.
    static readonly string[] Kinds = ["Note: ", "Warning: ", "Before: ", "FAILED. "];
    const string Skipped = "Skipped line ";     // of a job that never had a folder
    static bool Gone(string folder, string line) => Owner(line) is { Length: > 0 } job &&
        Kinds.Any(line[(job.Length + 2)..].StartsWith) && !Directory.Exists(Path.Combine(folder, job));

    /// <summary>Under the job, or the list and line of one without a name, such as a camera.</summary>
    public void Skip(string list, JobList.Mistake mistake) => Report(Of(list, mistake), $"{Skipped}{mistake.Line} of {list}. {mistake.Text}");
    public static string Of(string list, JobList.Mistake mistake) => mistake.Name == "" ? $"{list} line {mistake.Line}" : mistake.Name;

    void Merge(string folder, HashSet<string> ran, string? list)
    {
        // A list that ran whole has said again what is still wrong with it. The line may have another name by now.
        bool Corrected(string line) => list != null && Regex.IsMatch(line, $@"(^|: ){Skipped}\d+ of {Regex.Escape(list)}\. ");
        // The user may already have a notes.txt here, even as the input to --jobs.
        string file = Path.Combine(folder, "notes.txt");
        for (int i = 1; Directory.Exists(file) || File.Exists(file) && File.ReadLines(file).FirstOrDefault() != Heading; i++)
            file = Path.Combine(folder, $"notes-{i}.txt");
        string[] fresh = [.. lines.Where(l => ran.Contains(Key(l.Job))).Select(l => l.Text)];
        if (fresh.Length == 0 && !File.Exists(file)) return;
        var kept = File.Exists(file) ? File.ReadLines(file).Skip(1).Where(line => !ran.Contains(Owner(line)) && !Gone(folder, line) && !Corrected(line)) : [];
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllLines(temp, kept.Prepend(Heading).Concat(fresh));
            try { File.Move(temp, file, overwrite: true); }
            catch (Exception e) when (File.Exists(file) && e is IOException or UnauthorizedAccessException)
            {
                // Windows can't replace a file that another program reads. Most of them allow others to write into it.
                using var old = new FileStream(file, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var now = File.OpenRead(temp);
                now.CopyTo(old);
            }
        }
        finally { File.Delete(temp); }
        if (fresh.Length > 0) output.WriteLine(Path.GetFullPath(file));
    }
}
