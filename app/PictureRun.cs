using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>One plan, including all attempts. Only closed pictures are visible to the reader.</summary>
internal sealed class PictureRun(string folder, string name, PictureNotes notes)
{
    internal sealed record Person(string Name, string From, string Look);
    /// <param name="BeforeStart">Made while the words were read, so another command makes its own.</param>
    internal sealed record Note(string? Picture, string Text, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool BeforeStart = false);
    internal sealed record Package(string Name, string Path, long? Bytes, string? SHA256, Dictionary<string, string[]> Options, string? Version = null);
    /// <summary>When pictures that were kept were taken, where, and with which packages. It goes along from copy to copy.</summary>
    internal sealed record Origin(DateTimeOffset Started, string Folder, Package[] Packages, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Package[]? Before = null);
    internal record Entry(string File, long Bytes, string SHA256);
    internal sealed record Photo(string File, long Bytes, string SHA256, string Version, string Wearer, string Haircut,
        string Pose, string Moment, int Motion, int Frame, int Count, double Seconds, string View, string Line,
        double Light, string Materials, CameraPose? Camera, Entry[] Also, List<string> Said) : Entry(File, Bytes, SHA256);

    public int Format => 1;
    public PictureMachine.Program AetherFrame { get; private set; } = null!;
    public string Computer { get; private set; } = "";
    public string Graphics { get; private set; } = "";
    public string State { get; private set; } = "working";
    public DateTimeOffset Started { get; private set; }
    public DateTimeOffset? Ended { get; private set; }
    public double? Seconds => (Ended - Started)?.TotalSeconds;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; private set; }
    /// <summary>Where an error came from that nobody expected.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Trace { get; set; }
    public string Job => name;
    public string[] Words { get; private set; } = [];
    public Package[] Packages { get; private set; } = [];
    public Package[] Before { get; private set; } = [];
    public Person[] Character { get; private set; } = [];
    public string Place { get; private set; } = "";
    /// <summary>The time of day there, if the place has several.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Time { get; set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int RenderScale { get; private set; }
    /// <summary>Pictures a second, if the run was told how many. Without it she moved in steps of a frame.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Rate { get; set; }
    public List<string> Inputs { get; private set; } = [];
    public string? Fingerprint { get; private set; }
    public void Identify(PictureInputs inputs) => (Inputs, Fingerprint) = (inputs.Lines, inputs.Fingerprint);
    /// <summary>The folder these files were copied from.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KeptFrom { get; private set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Origin? Taken { get; private set; }
    public List<Photo> Pictures { get; } = [];
    public List<Entry> Files { get; } = [];
    /// <summary>Ours by their names, but another program kept them open to the end.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Unread { get; private set; }
    public List<string> Said { get; } = [];
    public List<Note> Notes { get; } = [];

    readonly string path = Path.Combine(folder, "run.json");
    readonly Dictionary<string, Photo> pending = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> original = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> prepared = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> published = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> shots = new(StringComparer.OrdinalIgnoreCase);
    string? current;
    string? regression;
    bool begun;
    // Somebody keeps run.json open. Waiting again for each picture would add up.
    bool held;

    void Save() => held = !PictureJson.Write(path, this, null, held ? 0 : Patience.Longest);

    public void Describe(PictureMachine machine, string[] words, List<Outfit> outfits, List<Outfit> before,
        Person[] people, string place, int width, int height, int scale)
    {
        Package DescribePackage(Outfit outfit)
        {
            var options = outfit.Groups.GroupBy(g => g.Name).ToDictionary(g => g.Key,
                g => g.SelectMany(group => group.Options).Where(o => o.On).Select(o => o.Name).ToArray());
            // The studio's copy of an outfit is worn when its package is gone or holds another mod. Nothing is known of that package.
            return new($"{outfit.Name} {outfit.Version}".TrimEnd(), PathOf(outfit), outfit.Packed?.Bytes, outfit.Packed?.SHA256, options, outfit.Version ?? "");
        }
        (AetherFrame, Computer, Graphics) = (machine.AetherFrame, machine.Computer, machine.Graphics);
        Words = [.. words.SkipWhile(w => !w.StartsWith("--"))];
        Packages = [.. outfits.Select(DescribePackage)];
        Before = [.. before.Select(DescribePackage)];
        (Character, Place, Width, Height, RenderScale) = (people, place, width, height, scale);
    }

    internal static string PathOf(Outfit outfit) => Path.GetFullPath(outfit.Source == "" ? outfit.Folder : outfit.Source);

    /// <summary>Moves files aside that no record names. Without it they are replaced.</summary>
    internal Func<string[], string>? Spare;

    public void Report(string text) => Report(text, quiet: false);
    /// <param name="quiet">The console has it from another job already.</param>
    public void Report(string text, bool quiet)
    {
        Notes.Add(new(current == null ? null : current + ".png", text, !begun));
        notes.Report(name, text, quiet);
    }

    // PictureNotes writes directly to the original output. Its messages go in Notes, never in Said.
    sealed class Transcript(PictureRun run, TextWriter output) : TextWriter
    {
        public override Encoding Encoding => output.Encoding;
        public override void Write(char value) => output.Write(value);
        public override void WriteLine(string? value)
        {
            output.WriteLine(value);
            if (value == null) return;
            var lines = run.current != null && run.pending.TryGetValue(run.current, out var photo) ? photo.Said : run.Said;
            lines.Add(value);
        }
    }

    public void Listen(Action capture)
    {
        var output = Console.Out;
        try { Console.SetOut(new Transcript(this, output)); capture(); }
        finally { Console.SetOut(output); }
    }

    IEnumerable<string> Names() => Directory.EnumerateFiles(folder).Select(p => Path.GetFileName(p))
        .Where(PictureArchive.OutputName);

    // What a picture can have beside it. A camera may be called "cuff.left", and its files aren't those of "cuff".
    static readonly string[] Endings = [".json", ".fit", ".mask.png", ".plain.png", .. PictureArchive.Measurements];
    static bool Beside(string shot, string file)
    {
        const string original = ", original";
        if (!file.StartsWith(shot, StringComparison.OrdinalIgnoreCase)) return false;
        string end = file[shot.Length..];
        if (end.StartsWith(original, StringComparison.OrdinalIgnoreCase))
        {
            end = end[original.Length..];
            if (end.Equals(".png", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return Endings.Contains(end, StringComparer.OrdinalIgnoreCase);
    }

    // Written before the first picture. They name the package and its version.
    static bool Planned(string file) => file.Equals("options.json", StringComparison.OrdinalIgnoreCase) ||
        file.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    // Another program can put a picture of its own here meanwhile. It isn't ours to list, to move or to delete.
    bool Ours(string file) => Planned(file) || PictureArchive.Reports.Contains(file) ||
        Regex.IsMatch(file, @"\A(?:sheet \d+\.png|Camera .+\.json)\z", RegexOptions.IgnoreCase) ||
        shots.Any(s => file.Equals(s + ".png", StringComparison.OrdinalIgnoreCase) || Beside(s, file));

    // A file of the same name was here before and belonged to no record. It counts once this run has written it.
    bool Written(string file) => !original.Contains(file) || File.GetLastWriteTimeUtc(Path.Combine(folder, file)) >= Started.UtcDateTime;

    public void Begin(IEnumerable<Action> outputs)
    {
        Started = DateTimeOffset.Now;
        original.UnionWith(Names());
        begun = true;
        Save();
        foreach (var write in outputs) write();
        prepared.UnionWith(Names().Except(original, StringComparer.OrdinalIgnoreCase));
    }

    public void Retry()
    {
        current = null;
        Pictures.Clear();
        Files.Clear();
        Said.Clear();
        published.Clear();
        pending.Clear();
        Save();
        foreach (string file in Names().ToArray())
            if (!original.Contains(file) && !prepared.Contains(file) && Ours(file))
                Patience.Try(() => File.Delete(Path.Combine(folder, file)));
        shots.Clear();
    }

    /// <summary>Somebody else's file has the name of one that is about to be written, such as a sheet or a report.</summary>
    public void Claim(params string[] files)
    {
        string[] foreign = [.. original.Intersect(files, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        if (foreign.Length == 0 || Spare == null) return;
        string there = Spare(foreign);
        original.ExceptWith(foreign);
        Report($"Note: {string.Join(", ", foreign)} {(foreign.Length == 1 ? "was" : "were")} here before and in no record. Moved to {there}");
    }

    public void Select(string? shot)
    {
        current = shot;
        if (shot == null) return;
        shots.Add(shot);
        Claim([.. original.Where(f => f.Equals(shot + ".png", StringComparison.OrdinalIgnoreCase) || Beside(shot, f))]);
        if (!published.Contains(shot + ".png")) return;
        // A repeated view writes the same destination. Withdraw it before opening the PNG
        // again, including when Gaps or a plain pair defers both writes to the end.
        var previous = Pictures.Find(p => p.File.Equals(shot + ".png", StringComparison.OrdinalIgnoreCase));
        if (previous == null) return;
        Pictures.Remove(previous);
        pending[shot] = previous;
        Save();
        // Whoever looks at it now would keep the new one from taking its place.
        Patience.Try(() => File.Delete(Path.Combine(folder, previous.File)));
    }

    public void Captured(string shot, string version, string wearer, string haircut, string pose, string moment,
        MotionSample sample, string view, string line, double light, Display materials, CameraPose? camera)
    {
        pending[shot] = new(shot + ".png", 0, "", version.TrimStart(',', ' '), wearer, haircut, pose, moment,
            sample.Motion, sample.Frame, sample.Count, sample.Seconds, view, line, light, materials.ToString(), camera, [], []);
    }

    Entry Measure(string file)
    {
        FileStream? open = null;
        Patience.Try(() => open = File.OpenRead(Path.Combine(folder, file)));
        using var stream = open!;
        return new(file, stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
    }

    // Deferred views (Gaps) and plain before/after pairs can have sidecars long before the PNG.
    public void Complete(string shot)
    {
        current = null;
        var photo = pending[shot];
        pending.Remove(shot);
        var picture = Measure(photo.File);
        var others = Names().Where(f => Beside(shot, f) && Written(f)).Order(StringComparer.OrdinalIgnoreCase);
        Entry[] also = [.. others.Select(Measure)];
        published.Add(photo.File);
        published.UnionWith(also.Select(e => e.File));
        Pictures.Add(photo with { Bytes = picture.Bytes, SHA256 = picture.SHA256, Also = also });
        Save();
    }

    public void Regression(string report) => regression = Path.GetRelativePath(folder, Path.GetDirectoryName(report)!);

    /// <summary>The words, packages and character are those of this command. The pictures and what they come from stay.</summary>
    /// <param name="outputs">Written again, because they name the package and its version.</param>
    public void Kept(PictureReuse previous, IEnumerable<string> said, IEnumerable<Action> outputs)
    {
        var saved = previous.Saved;
        if (previous.InPlace)
            // The record and what it lists change together, or the next command finds a file with another checksum.
            try
            {
                foreach (string file in saved.Files.Select(f => f.File).Where(Planned).Append("run.json"))
                    Patience.Try(() => File.Open(Path.Combine(folder, file), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Report($"Warning: Couldn't save {path}, so it still names the command and packages of before. {e.Message}");
                return;
            }
        foreach (var write in outputs) Patience.Try(write);
        KeptFrom = previous.InPlace ? saved.KeptFrom : previous.Folder;
        Taken = saved.Taken ?? new(saved.Started, previous.Folder, saved.Packages, saved.Before is { Length: > 0 } ? saved.Before : null);
        Pictures.AddRange(saved.Pictures);
        Files.AddRange(saved.Files.Select(f => Planned(f.File) ? Measure(f.File) : f));
        Said.AddRange(said);
        // This command has made its own notes about the packages. Preserve every occurrence from the capture,
        // including repeated warnings from different attempts. Earlier versions didn't tell the two apart.
        var notes = previous.Notes().ToList();
        int common = 0;
        while (common < Notes.Count && common < notes.Count && Notes[common].Text == notes[common].Text) common++;
        Notes.AddRange(notes.Skip(common));
        if (!begun) (Started, begun) = (DateTimeOffset.Now, true);
        Finish();
    }

    public void Finish(string? error = null)
    {
        if (!begun) return; // A failed lock or move leaves the previous record intact.
        current = null;
        if (error == null && Taken == null)
        {
            var other = Names().Where(f => !published.Contains(f) && Ours(f) && Written(f)).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (regression != null)
                other.AddRange(new[] { "suite.json", "regression.json", "regression.html" }.Select(f => Path.Combine(regression, f)));
            foreach (string file in other)
                try { Files.Add(Measure(file)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The name alone is enough to move it together with this set.
                    Unread = [.. Unread ?? [], file];
                    Report($"Warning: {file} couldn't be read, so run.json has no checksum of it. {e.Message}");
                }
        }
        State = error == null ? "finished" : "failed";
        Error = error;
        Ended = DateTimeOffset.Now;
        PictureJson.Write(path, this, Report);
    }
}
