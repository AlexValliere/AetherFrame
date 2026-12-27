using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Several picture runs in one start of the engine: a text file with a folder name and options on each line.</summary>
internal sealed class JobList
{
    /// <param name="Elsewhere">The line chose its own place, but not the time of day that stands before --jobs. That counts only if the place has times.</param>
    internal sealed record Job(string Name, string[] Words, int Line, bool First = false, bool Elsewhere = false);
    internal sealed record Source(string File, string SHA256, string[] Lines);
    public Source? Input { get; private set; }
    internal sealed record Mistake(int Line, string Name, string Text)
    {
        public string Owner => Name == "" ? $"Line {Line}" : Name;
    }

    public List<Job> Jobs { get; } = [];
    public List<Mistake> Wrong { get; } = [];
    public Dictionary<string, CameraPose> Cameras { get; } = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> refusedCameras = new(StringComparer.OrdinalIgnoreCase);

    // These are saved sets of jobs. A comparison skips exactly these names.
    internal static bool IsEarlier(string name) =>
        Regex.IsMatch(name, @"\Aearlier [0-9]{8}-[0-9]{6}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Keep the spelling of separators, but use the folder Windows will actually create.
    static string FolderName(string name) => Regex.Replace(name, @"[. ]+(?=[\\/]|\z)", "");
    static bool Device(string part) => Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Keep the spelling used in the definition for filenames, even if a studio camera has the same name.
    public Dictionary<string, CameraPose> WithSaved(Dictionary<string, CameraPose> saved)
    {
        var all = new Dictionary<string, CameraPose>(Cameras, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, camera) in saved) all.TryAdd(name, camera);
        foreach (string name in refusedCameras.Keys) all.Remove(name);
        return all;
    }

    // Definitions can follow the jobs that use them. A suite's own cameras take precedence.
    public void CheckCameras(IEnumerable<string> views, Dictionary<string, CameraPose>? own = null)
    {
        if (refusedCameras.Count == 0) return;
        foreach (string view in views)
            if (view.StartsWith('@') && refusedCameras.TryGetValue(view[1..], out int line) &&
                own?.Keys.Contains(view[1..], StringComparer.OrdinalIgnoreCase) != true)
                throw new ArgumentException($"The definition of {view} on line {line} was refused.");
    }

    public CameraPose Through(string name, CameraPose camera, double? lens, double? usualLens)
    {
        if (Cameras.ContainsKey(name) && camera.Lens != null || Lens.Stays(camera.Lens)) return camera;
        return camera.Through(lens ?? (camera.Lens == null ? usualLens : null));
    }

    public IEnumerable<string> Messages()
    {
        foreach (var same in Wrong.OrderBy(m => m.Line).GroupBy(m => m.Text))
        {
            var first = same.First();
            if (first.Line == 0) yield return same.Key;
            else if (same.Count() == 1) yield return $"Line {first.Line}{(first.Name == "" ? "" : ", " + first.Name)}: {same.Key}";
            else yield return $"Lines {string.Join(", ", same.Select(m => $"{m.Line} {m.Name}".TrimEnd()))}: {same.Key}";
        }
    }

    // Take a command-wide flag out before merging the common options.
    public static bool Flag(ref string[] words, string flag)
    {
        int at = Array.FindIndex(words, w => w.Equals(flag, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return false;
        if (at + 1 < words.Length && !words[at + 1].StartsWith("--") || words[(at + 1)..].Contains(flag, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Give {flag} once, without arguments.");
        words = [.. words[..at], .. words[(at + 1)..]];
        return true;
    }

    public static string[]? Values(ref string[] words, string option)
    {
        int at = Array.FindIndex(words, w => w.Equals(option, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        if (at == 0) throw new ArgumentException($"Give the picture folder before {option}.");
        int end = at + 1;
        while (end < words.Length && !words[end].StartsWith("--")) end++;
        if (words[end..].Contains(option, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Give {option} only once.");
        string[] values = words[(at + 1)..end];
        words = [.. words[..at], .. words[end..]];
        return values;
    }

    /// <summary>What comes before --jobs applies to every line. A line's own packages and options replace it.</summary>
    public static JobList Read(string[] words)
    {
        var only = Values(ref words, "--only");
        if (only is []) throw new ArgumentException("Give --only one or more job names.");
        if (words.Contains("--first", StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Give --first on the lines to take first inside the job file.");
        int at = Array.FindIndex(words, w => w.Equals("--jobs", StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            if (only != null) throw new ArgumentException("--only needs --jobs.");
            return new() { Jobs = { new("", words, 0) } };
        }
        if (at + 1 >= words.Length || words[at + 1].StartsWith("--") || at + 2 < words.Length && !words[at + 2].StartsWith("--"))
            throw new ArgumentException("Give --jobs one text file.");
        string file = Path.GetFullPath(words[at + 1]);
        byte[] bytes = File.ReadAllBytes(file);
        using var reader = new StreamReader(new MemoryStream(bytes));
        List<string> lines = [];
        while (reader.ReadLine() is { } line) lines.Add(line);
        var source = new Source(file, Convert.ToHexStringLower(SHA256.HashData(bytes)), [.. lines]);
        var list = Parse([.. words[..at], .. words[(at + 2)..]], source.Lines);
        if (only != null)
        {
            static string Key(string folder) => FolderName(folder).Replace('/', '\\');
            var selected = only.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string job in selected)
                if (!list.Jobs.Any(j => Key(j.Name).Equals(job, StringComparison.OrdinalIgnoreCase)) &&
                    !list.Wrong.Any(m => Key(m.Name).Equals(job, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"No job named \"{job}\" in {file}.");
            list.Jobs.RemoveAll(j => !selected.Contains(Key(j.Name)));
            list.Wrong.RemoveAll(m => m.Name != "" && !selected.Contains(Key(m.Name)));
        }
        list.Input = source;
        return list;
    }

    /// <summary>--showcase Eclipse is --showcase --place Eclipse, so that a line can choose another place.</summary>
    /// <param name="place">Whether that place counts. A sweep has one of its own.</param>
    internal static string[] Placed(string[] words, bool place = true)
    {
        int at = Array.FindIndex(words, w => w.Equals("--showcase", StringComparison.OrdinalIgnoreCase)) + 1;
        if (at == 0 || at == words.Length || words[at].StartsWith("--")) return words;
        if (at + 1 < words.Length && !words[at + 1].StartsWith("--")) throw new ArgumentException("--showcase takes one place. Put a name of several words in quotes, as in --showcase \"Winter Garden\". A time of day goes behind --time, as in --showcase Lake --time Night.");
        return place ? [.. words[..at], "--place", .. words[at..]] : [.. words[..at], .. words[(at + 1)..]];
    }

    internal static JobList Parse(string[] common, string[] lines)
    {
        static int Options(string[] words) => Array.FindIndex(words, w => w.StartsWith("--")) is >= 0 and var i ? i : words.Length;
        int cut = Options(common);
        if (cut == 0) throw new ArgumentException("Give the folder for all jobs first.");
        var list = new JobList();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Length; i++)
        {
            string name = "";
            string[] line = Split(lines[i], out bool missingQuote);
            bool camera = line.Length > 0 && line[0].Equals("--camera", StringComparison.OrdinalIgnoreCase);
            try
            {
                if (missingQuote) throw new ArgumentException("A quote is missing.");
                if (line.Length == 0) continue;
                if (camera)
                {
                    list.Define(line[1..]);
                    continue;
                }
                int own = Options(line);
                if (own == 0) throw new ArgumentException("Start with a folder name.");
                string folder = FolderName(line[0]);
                string[] parts = folder.Split('/', '\\');
                if (Path.IsPathRooted(folder) || parts.Any(p => p == "" || Device(p)) ||
                    line[0].Any(char.IsControl) || line[0].IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0)
                    throw new ArgumentException($"\"{line[0]}\" isn't a folder name.");
                name = folder;
                if (parts.Any(IsEarlier))
                    throw new ArgumentException($"\"{name}\" is reserved for earlier pictures.");
                if (!names.Add(name.Replace('/', '\\'))) throw new ArgumentException($"\"{line[0]}\" is there twice.");
                if (line.Contains("--jobs", StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("A job can't have jobs.");
                foreach (string flag in new[] { "--check", "--keep-going", "--compare-with", "--only", "--go-on" })
                    if (line.Contains(flag, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"Give {flag} on the command line for the whole job list.");
                bool first = Flag(ref line, "--first");
                line = Placed(line);
                // An option that the line gives again is left out of the common ones, with its values.
                bool Said(string option) => line.Contains(option, StringComparer.OrdinalIgnoreCase);
                bool kept = true;
                string[] rest = [.. Placed(common, !line.Contains("--sweep", StringComparer.OrdinalIgnoreCase))[cut..].Where(w => w.StartsWith("--") ? kept = !line.Skip(own).Contains(w, StringComparer.OrdinalIgnoreCase) : kept)];
                list.Jobs.Add(new(name, [Path.Combine(common[0], name), .. own > 1 ? line[1..own] : common[1..cut], .. rest, .. line[own..]], i + 1, first, !Said("--time") && (Said("--place") || Said("--showcase") || Said("--sweep"))));
            }
            catch (ArgumentException e)
            {
                if (camera && line.Length > 1) list.refusedCameras.TryAdd(line[1], i + 1);
                list.Wrong.Add(new(i + 1, name, e.Message));
            }
        }
        if (list.Jobs.Count == 0 && list.Wrong.Count == 0) throw new ArgumentException("The job file has no jobs.");
        return list;
    }

    /// <summary>One group per engine start. The last priority group can continue with ordinary jobs of the same size.</summary>
    public static List<List<T>> Order<T, TStart>(List<T> runs, Func<T, TStart> start, Func<T, bool> first) where TStart : notnull
    {
        var groups = runs.Where(first).GroupBy(start).Select(g => g.ToList()).ToList();
        int marked = groups.Count;
        foreach (var group in runs.Where(r => !first(r)).GroupBy(start))
            if (marked > 0 && group.Key.Equals(start(groups[marked - 1][0]))) groups[marked - 1].AddRange(group);
            else groups.Add(group.ToList());
        return groups;
    }

    void Define(string[] words)
    {
        if (words.Length == 0 || words[0].StartsWith("--") || double.TryParse(words[0], CultureInfo.InvariantCulture, out _))
            throw new ArgumentException("Name the camera first, as in --camera cuff 20 4 560 60 700 0.");
        string name = words[0];
        CameraPose.ValidateName(name);
        int at = Array.FindIndex(words, w => w.StartsWith("--"));
        double? lens = null;
        if (at >= 0)
        {
            foreach (string flag in words[at..].Where(w => w.StartsWith("--")))
                if (!flag.Equals("--lens", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"A named camera takes only --lens. Remove {flag}.");
            lens = Lens.Parse(words[(at + 1)..]) ?? throw new ArgumentException("Give --lens an angle of view.");
        }
        var pose = CameraPose.Parse(words[1..(at < 0 ? words.Length : at)]).Through(lens);
        if (!Cameras.TryAdd(name, pose)) throw new ArgumentException($"The camera \"{name}\" is there twice.");
    }

    /// <summary>Words as in a command window: quotes keep spaces, and a # at the start of a word begins a remark.</summary>
    static string[] Split(string line, out bool quoted)
    {
        List<string> words = [];
        StringBuilder? word = null;
        quoted = false;
        foreach (char c in line)
        {
            if (c == '"') { quoted = !quoted; word ??= new(); }
            else if (!quoted && char.IsWhiteSpace(c)) { if (word != null) words.Add(word.ToString()); word = null; }
            else if (!quoted && c == '#' && word == null) break;
            else (word ??= new()).Append(c);
        }
        // Keep complete words so an unfinished argument still leaves the camera's name.
        if (!quoted && word != null) words.Add(word.ToString());
        return [.. words];
    }
}
