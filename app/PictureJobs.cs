using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Another program may read a file for a moment, and Windows then refuses to move, replace or delete it.</summary>
internal static class Patience
{
    public const int Longest = 2000;

    public static bool Refused(Exception e) =>
        e is UnauthorizedAccessException || e is IOException and not (FileNotFoundException or DirectoryNotFoundException);

    public static byte[] Read(string file)
    {
        byte[] bytes = [];
        Try(() => bytes = File.ReadAllBytes(file));
        return bytes;
    }

    public static void Try(Action action, int longest = Longest)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { action(); return; }
            catch (Exception e) when (Refused(e) && clock.ElapsedMilliseconds < longest) { Thread.Sleep(10); }
        }
    }
}

/// <summary>Readers may briefly deny replacement of the old file on Windows.</summary>
internal static class PictureJson
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static bool Write(string file, object data, Action<string>? warning, int wait = Patience.Longest)
    {
        string temp = file + ".new";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, data, Options);
                // Otherwise a crash of the PC can keep the new name and lose what was in the file.
                stream.Flush(flushToDisk: true);
            }
            Patience.Try(() => File.Move(temp, file, overwrite: true), wait);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            warning?.Invoke($"Warning: Couldn't save {file}. {e.Message}");
            return false;
        }
    }
}

/// <summary>Merge only our entries. Other commands can finish jobs in this same list while we wait.</summary>
internal sealed class PictureJobs
{
    /// <summary>Whom its own warnings belong to. No job can have a folder of this name.</summary>
    public const string Name = "jobs.json";

    readonly string file;
    readonly string[] command;
    readonly JobList.Source? list;
    readonly HashSet<string> listings;
    readonly string[] choosing;
    readonly bool whole;
    readonly Action<string> report;
    readonly DateTimeOffset started = DateTimeOffset.Now;
    readonly DateTimeOffset processStart;
    readonly Dictionary<string, (string State, string? Error)> changes = new(StringComparer.OrdinalIgnoreCase);
    // Lines that were left out, with what is wrong with them. Their earlier combinations have entries of their own.
    readonly Dictionary<string, string> refused = new(StringComparer.OrdinalIgnoreCase);
    // All that this command has said, also after it is written.
    readonly HashSet<string> ours = new(StringComparer.OrdinalIgnoreCase);
    // Somebody keeps the file open. Waiting again at each state would add up.
    bool held;

    /// <param name="names">What this command takes, each in its own folder.</param>
    /// <param name="listings">Mesh lists, which have no state.</param>
    /// <param name="choosing">Lines with --every-option. This command knows all combinations that they still have.</param>
    /// <param name="whole">All lines of the list were read.</param>
    public PictureJobs(string[] words, string folder, JobList jobs, IEnumerable<string> names, IEnumerable<string> listings, IEnumerable<string> choosing, bool whole,
        Action<string> report)
    {
        file = Path.GetFullPath(Path.Combine(folder, Name));
        command = words;
        list = jobs.Input;
        this.listings = listings.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        this.choosing = [.. choosing.Select(Key)];
        (this.whole, this.report) = (whole && list != null, report);
        using var process = Process.GetCurrentProcess();
        processStart = process.StartTime;
        foreach (string name in names) Change(name, "waiting", null);
        foreach (var mistake in jobs.Wrong)
        {
            // A duplicate line mustn't hide the valid job of the same name.
            bool twice = changes.Keys.Any(k => k.Equals(Key(mistake.Owner), StringComparison.OrdinalIgnoreCase) || PictureOptions.IsChoice(Key(mistake.Owner), k));
            Change(twice ? $"Line {mistake.Line}" : mistake.Owner, "skipped", mistake.Text);
            if (!twice && mistake.Name != "") refused[Key(mistake.Name)] = mistake.Text;
        }
        Save(last: false);
    }

    /// <summary>A command without a list has one set of pictures, in the folder itself.</summary>
    internal static string Key(string name) => name == "" ? "." : name.Replace('/', '\\');

    /// <summary>Whether a folder is one job of this common folder, or has all combinations of one.</summary>
    /// <param name="choices">Combinations are wanted, so that the folder of all of them is a good one.</param>
    internal static bool Holds(string common, string job, bool choices = false) =>
        Lists(common, j => j.Equals(job, StringComparison.OrdinalIgnoreCase) || !choices && PictureOptions.IsChoice(job, j));

    /// <summary>Whether it is the common folder of jobs, and not only the folder of one.</summary>
    internal static bool HasJobs(string common) => Lists(common, j => j != ".");

    static bool Lists(string common, Func<string, bool> wanted)
    {
        string file = Path.Combine(common, Name);
        if (!File.Exists(file)) return false;
        try
        {
            return (JsonNode.Parse(new MemoryStream(Patience.Read(file)))?["Jobs"] as JsonObject)?.Any(j => wanted(j.Key)) == true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>A command from further up has replaced the pictures of this job.</summary>
    internal static void Forget(string common, string job)
    {
        string file = Path.Combine(common, Name);
        if (!File.Exists(file)) return;
        using var gate = Gate(file);
        try
        {
            var list = JsonNode.Parse(new MemoryStream(Patience.Read(file)), new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
            if (list?["Jobs"] is not JsonObject jobs || !jobs.Remove(job)) return;
            if (jobs.Count == 0) Patience.Try(() => File.Delete(file));
            else PictureJson.Write(file, list, Console.WriteLine);
        }
        // Somebody else's list stays as it is, and of a damaged one the next command there will tell.
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"Warning: {file} still tells of earlier pictures. {e.Message}"); }
        finally { gate.ReleaseMutex(); }
    }

    void Change(string name, string state, string? error)
    {
        ours.Add(Key(name));
        changes[Key(name)] = (state, error);
    }

    public void Set(string name, string state, string? error = null)
    {
        Change(name, state, error);
        Save(last: false);
    }

    /// <summary>What another program kept us from writing until now. Only then is it worth a warning.</summary>
    public void Close()
    {
        if (changes.Count + refused.Count > 0) Save(last: true);
    }

    /// <summary>Mistakes of this list that are corrected by now. Pictures of an earlier run may still lie in the folder of any other line.</summary>
    bool Settled(string name, JsonNode? entry)
    {
        if (ours.Contains(name) || entry is not JsonObject one) return false;
        bool pictures = File.Exists(Path.Combine(Path.GetDirectoryName(file)!, name, "run.json"));
        // A command was stopped before or while it took this combination, or when it had just moved it aside.
        if ((string?)one["State"] != "skipped") return !pictures && choosing.Any(line => PictureOptions.IsChoice(line, name)) && !Alive(one);
        if (listings.Contains(name)) return true;
        return whole && ((string?)one["List"]?["File"])?.Equals(list!.File, StringComparison.OrdinalIgnoreCase) == true &&
            (Regex.IsMatch(name, @"\ALine \d+\z") || !pictures);
    }

    static bool Alive(JsonObject entry)
    {
        if (entry["Process"] is not JsonObject one || (int?)one["Id"] is not { } id || (DateTimeOffset?)one["Started"] is not { } since) return false;
        try
        {
            using var process = Process.GetProcessById(id);
            return Math.Abs((process.StartTime - since.LocalDateTime).TotalSeconds) < 1;
        }
        catch (ArgumentException) { return false; }     // no such process
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return e is not InvalidOperationException; }
    }

    JsonObject Read()
    {
        JsonObject none = new(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        if (!File.Exists(file)) return none;
        byte[] saved = [];
        Patience.Try(() => saved = File.ReadAllBytes(file), Wait);
        try
        {
            // A stream may begin with a byte order mark, which some editors write.
            if (JsonNode.Parse(new MemoryStream(saved), new JsonNodeOptions { PropertyNameCaseInsensitive = true })?["Jobs"] is not JsonObject jobs)
                throw new InvalidDataException("Expected a Jobs object.");
            foreach (string name in jobs.Where(j => Settled(j.Key, j.Value)).Select(j => j.Key).ToArray()) jobs.Remove(name);
            return jobs;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            // Sound JSON or a text of somebody else has only the name in common with ours.
            int first = Array.FindIndex(saved, b => b is not (0xEF or 0xBB or 0xBF or (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t'));
            if (e is InvalidDataException || first >= 0 && saved[first] is not (0 or (byte)'{')) throw new IOException("It isn't a list of AetherFrame's.", e);
            // A crash of the PC can leave a file full of zeros. It would stay that way through all later runs.
            string aside = $"{file}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
            Patience.Try(() => File.Move(file, aside, overwrite: true));
            report($"Warning: {file} was damaged. It is now {Path.GetFileName(aside)}, and a new one begins with this command.");
            return none;
        }
    }

    /// <summary>The same folder can have a second name through a junction above it.</summary>
    static string Real(string folder)
    {
        string real = Path.GetPathRoot(folder)!;
        foreach (string name in folder[real.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, name);
            try { real = new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? real; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }     // it isn't there yet
        }
        return real;
    }

    /// <summary>One command at a time. One with another folder has nothing to wait for.</summary>
    static Mutex Gate(string file)
    {
        string one = Path.Combine(Real(Path.GetDirectoryName(file)!), Name).ToUpperInvariant();
        var gate = new Mutex(false, "AetherFramePictureJobs-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(one))));
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
        return gate;
    }

    int Wait => held ? 0 : Patience.Longest;

    const string Instead = " It doesn't tell of this command, so read run.json in each job's folder.";

    void Save(bool last)
    {
        using var gate = Gate(file);
        if (last) held = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var jobs = Read();
            void Put(string name, string state, string? error) => jobs[name] = JsonSerializer.SerializeToNode(new
            {
                State = state, Error = error, Command = command, List = list, Started = started,
                Process = new { Id = Environment.ProcessId, Started = processStart }
            });
            foreach (string name in jobs.Select(j => j.Key).Where(n => !ours.Contains(n)).ToArray())
                foreach (var (line, why) in refused)
                    // Another command may be replacing these pictures right now.
                    if (PictureOptions.IsChoice(line, name) && !PictureReuse.Busy(Path.Combine(Path.GetDirectoryName(file)!, name))) Put(name, "skipped", why);
            foreach (var (name, value) in changes) Put(name, value.State, value.Error);
            held = !PictureJson.Write(file, new { Format = 1, Jobs = jobs }, last ? text => report(text + Instead) : null, Wait);
            if (held) return;
            changes.Clear();
            refused.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            held = true;
            if (last) report($"Warning: Couldn't update {file}. {e.Message}{Instead}");
        }
        finally { gate.ReleaseMutex(); }
    }
}
