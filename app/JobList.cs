using System.IO;
using System.Text;

namespace AetherFrame;

/// <summary>Several picture runs in one start of the engine: a text file with a folder name and options on each line.</summary>
internal static class JobList
{
    internal sealed record Job(string Name, string[] Words);

    /// <summary>What comes before --jobs applies to every line. A line's own packages and options replace it.</summary>
    public static List<Job> Read(string[] words)
    {
        int at = Array.FindIndex(words, w => w.Equals("--jobs", StringComparison.OrdinalIgnoreCase));
        if (at < 0) return [new("", words)];
        if (at + 1 >= words.Length || words[at + 1].StartsWith("--") || at + 2 < words.Length && !words[at + 2].StartsWith("--"))
            throw new ArgumentException("Give --jobs one text file.");
        return Parse([.. words[..at], .. words[(at + 2)..]], File.ReadAllLines(words[at + 1]));
    }

    internal static List<Job> Parse(string[] common, string[] lines)
    {
        static int Options(string[] words) => Array.FindIndex(words, w => w.StartsWith("--")) is >= 0 and var i ? i : words.Length;
        int cut = Options(common);
        if (cut == 0) throw new ArgumentException("Give the folder for all jobs first.");
        List<Job> jobs = [];
        for (int i = 0; i < lines.Length; i++)
        {
            string[] line = Split(lines[i], i + 1);
            if (line.Length == 0) continue;
            int own = Options(line);
            if (own == 0) throw new ArgumentException($"Line {i + 1}: start with a folder name.");
            string name = line[0];
            if (Path.IsPathRooted(name) || name.Split('/', '\\').Any(p => p is "" or "." or "..") || name.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0)
                throw new ArgumentException($"Line {i + 1}: \"{name}\" isn't a folder name.");
            if (jobs.Any(j => j.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Line {i + 1}: \"{name}\" is there twice.");
            if (line.Contains("--jobs", StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"Line {i + 1}: a job can't have jobs.");
            // An option that the line gives again is left out of the common ones, with its values.
            bool kept = true;
            string[] rest = [.. common[cut..].Where(w => w.StartsWith("--") ? kept = !line.Skip(own).Contains(w, StringComparer.OrdinalIgnoreCase) : kept)];
            jobs.Add(new(name, [Path.Combine(common[0], name), .. own > 1 ? line[1..own] : common[1..cut], .. rest, .. line[own..]]));
        }
        return jobs.Count > 0 ? jobs : throw new ArgumentException("The job file has no jobs.");
    }

    /// <summary>Words as in a command window: quotes keep spaces, and a # at the start of a word begins a remark.</summary>
    static string[] Split(string line, int number)
    {
        List<string> words = [];
        StringBuilder? word = null;
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"') { quoted = !quoted; word ??= new(); }
            else if (!quoted && char.IsWhiteSpace(c)) { if (word != null) words.Add(word.ToString()); word = null; }
            else if (!quoted && c == '#' && word == null) break;
            else (word ??= new()).Append(c);
        }
        if (quoted) throw new ArgumentException($"Line {number}: a quote is missing.");
        if (word != null) words.Add(word.ToString());
        return [.. words];
    }
}
