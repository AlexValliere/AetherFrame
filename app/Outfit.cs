using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>One choice in a package, with the game files and gear-table edits it brings.</summary>
public sealed class Option(string name, JsonNode? data)
{
    public string Name { get; } = name;
    public override string ToString() => Name;
    public JsonNode? Data { get; } = data;
    public bool On { get; set; }
}

public sealed class Group
{
    public required string Name { get; init; }
    public override string ToString() => Name;
    public required bool Multi { get; init; }
    public required List<Option> Options { get; init; }
    /// <summary>In a combining group, the contents for each combination of options.</summary>
    public JsonArray? Combinations { get; init; }
    public Option? Picked { get => Options.Find(o => o.On); set { foreach (var o in Options) o.On = o == value; } }

    // Active applies the last replacement. At equal priority Penumbra favours the first checkbox.
    public IEnumerable<JsonNode?> Chosen => Combinations != null
        ? [Combinations[Options.Select((o, i) => o.On ? 1 << i : 0).Sum()]]
        : Options.Where(o => o.On).Reverse().OrderBy(o => (int?)o.Data?["Priority"] ?? 0).Select(o => o.Data);
}

/// <summary>The two dyes of a piece, or of the whole outfit.</summary>
public class Dyeing
{
    public string Piece { get; set; } = "";
    public override string ToString() => Piece;
    public int First { get; set; }
    public int Second { get; set; }
    /// <summary>How many dyes it takes.</summary>
    [JsonIgnore] public virtual int Dyes => 2;
    [JsonIgnore] public bool ForAll => Piece == "Dyes";
}

/// <summary>An imported Penumbra package.</summary>
public sealed class Outfit : INotifyPropertyChanged
{
    public override string ToString() => Name;       // what a screen reader calls its card
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTime SourceTime { get; set; }
    /// <summary>The package these files were unpacked from, if it was asked for. The one on the disk can be a newer build by now.</summary>
    internal (long Bytes, string SHA256)? Packed { get; private set; }
    /// <summary>The version of its package that was tried last. If that failed, the next start tries it again.</summary>
    DateTime tried;
    public bool From(string package) => Source.Equals(package, StringComparison.OrdinalIgnoreCase);
    public string Folder { get; set; } = "";
    /// <summary>The user knows that its files are gone. It stays in the settings, in case they come back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Missing { get; set; }
    /// <summary>The other mod found in its package when it had to be imported again.</summary>
    [JsonIgnore] public string Found { get; private set; } = "";
    public Dictionary<string, List<string>> Choices { get; set; } = [];

    bool separate;
    /// <summary>Each piece has its own dyes. They start as those of the whole outfit.</summary>
    public bool Separate
    {
        get => separate;
        set
        {
            separate = value;
            if (value && Dyes.Skip(1).All(d => d.First == 0 && d.Second == 0))
                foreach (var piece in Dyes.Skip(1)) (piece.First, piece.Second) = (Dyes[0].First, Dyes[0].Second);
            PropertyChanged?.Invoke(this, new(nameof(ShownDyes)));
        }
    }
    /// <summary>For the whole outfit, then for each piece.</summary>
    public List<Dyeing> Dyes { get; set; } = [];
    [JsonIgnore] public IEnumerable<Dyeing> ShownDyes => Separate ? Dyes.Skip(1) : Dyes.Take(1);
    [JsonIgnore] public bool Several => Dyes.Count > 2;
    public Dyeing DyesOf(int part) => Separate && Dyes.Find(d => d.Piece == GearTables.Names[part]) is { } own ? own : Dyes[0];

    bool worn;
    public bool Worn
    {
        get => worn;
        set
        {
            if (value && !worn) Since = DateTime.Now;
            worn = value;
            PropertyChanged?.Invoke(this, new(nameof(Worn)));
        }
    }
    /// <summary>Where two outfits use the same slot, the one put on last shows.</summary>
    public DateTime Since { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonIgnore] public List<Group> Groups { get; private set; } = [];
    internal List<(string Name, string Type)> UnsupportedGroups { get; } = [];
    JsonNode? basics;

    /// <summary>When its package was rebuilt, if that was since the studio opened.</summary>
    [JsonIgnore] public DateTime? Renewed { get; private set; }
    /// <summary>The version before that. Its files stay until the next start, so she can still wear it to compare.</summary>
    [JsonIgnore] public Outfit? Previous { get; private set; }
    bool earlier;
    /// <summary>She wears the version before. Only for looking: what is saved is always the newest.</summary>
    [JsonIgnore] public bool Earlier
    {
        get => earlier;
        set { earlier = value && Previous != null; PropertyChanged?.Invoke(this, new("")); }
    }

    /// <summary>Takes the place of a version that was in the list, with the choices made for it.</summary>
    /// <param name="rebuilt">The package was only rebuilt, so the old version doesn't come back with Ctrl+Z.</param>
    public void Renew(Outfit old, bool rebuilt = true)
    {
        Follow(old);
        if (rebuilt) old.Previous = null;       // one is enough
        (Previous, Renewed, earlier) = (old, DateTime.Now, false);
    }

    /// <summary>Why the character doesn't show it, or not all of it, and what helps. Empty when everything is there, or when it isn't worn.</summary>
    [JsonIgnore] public string Needs
    {
        get;
        set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(Needs))); }
    } = "";

    /// <summary>The version she wears, with the choices made here.</summary>
    [JsonIgnore] public Outfit Shown
    {
        get
        {
            if (!Earlier || Previous == null) return this;
            Remember();
            Previous.Follow(this);
            return Previous;
        }
    }

    /// <summary>Its version, and when it was rebuilt or what it covers.</summary>
    [JsonIgnore] public string Detail
    {
        get
        {
            string[] pieces = [.. Dyes.Skip(1).Select(d => d.Piece.ToLowerInvariant())];
            string covers = pieces.Length switch { 0 => "", 1 => pieces[0], <= 3 => $"{string.Join(", ", pieces[..^1])} and {pieces[^1]}", _ => $"{string.Join(", ", pieces[..2])} and {pieces.Length - 2} more" };
            return string.Join("  ·  ", new[] { Version, Renewed is { } time ? $"rebuilt {time:t}" : covers }.Where(t => t != ""));
        }
    }

    /// <summary>Short, plain file names: the engine is picky about long or accented paths.</summary>
    static string Local(string name)
    {
        name = name.Replace('\\', '/').ToLowerInvariant();
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(name)))[..10] + Regex.Replace(Path.GetFileName(name), "[^a-z0-9_.]", "_");
    }

    /// <summary>Makes a package of a mod in Penumbra's folder.</summary>
    static FileStream Pack(string mod)
    {
        var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        ZipFile.CreateFromDirectory(mod, file, CompressionLevel.NoCompression, false);
        file.Position = 0;
        return file;
    }

    static string NameOf(JsonNode meta, string package) => (string?)meta["Name"] ?? Path.GetFileNameWithoutExtension(package);

    /// <summary>The name of the mod in a package, or in a mod's own folder.</summary>
    public static string NameIn(string package) => Reading(package, () =>
    {
        using var zip = Directory.Exists(package) ? null : ZipFile.OpenRead(package);
        using var meta = zip == null ? File.OpenRead(Path.Combine(package, "meta.json")) : zip.GetEntry("meta.json")?.Open();
        return NameOf((meta == null ? null : JsonNode.Parse(meta)) ?? throw NoMeta, package);
    });

    static InvalidDataException NoMeta => new("It has no meta.json.");

    /// <summary>Says which package can't be read. Errors about files already do.</summary>
    static T Reading<T>(string package, Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            throw new InvalidDataException($"{Path.GetFileName(package)} isn't a Penumbra package, or it is damaged.\n\n{e.Message}", e);
        }
    }

    /// <summary>
    /// A package that changed since it was imported, if any. Each change is given once, for all outfits that came from it,
    /// even if the package can't be imported.
    /// </summary>
    public static string? Rebuilt(IReadOnlyCollection<Outfit> outfits)
    {
        foreach (var outfit in outfits)
        {
            if (!File.Exists(outfit.Source) || File.GetLastWriteTimeUtc(outfit.Source) is var time && (time == outfit.SourceTime || time == outfit.tried || DateTime.UtcNow - time <= TimeSpan.FromSeconds(1))) continue;
            try { File.OpenRead(outfit.Source).Dispose(); }
            catch (IOException) { continue; }       // still being written
            catch (UnauthorizedAccessException) { }     // importing it tells the user, once
            foreach (var same in outfits.Where(o => o.From(outfit.Source))) same.tried = time;
            return outfit.Source;
        }
        return null;
    }

    /// <summary>Another mod that is in its package by now isn't a new version of it, and isn't picked up.</summary>
    public void PassOver()
    {
        try { if (File.Exists(Source) && File.GetLastWriteTimeUtc(Source) is var time && NameIn(Source) != Name) SourceTime = time; }
        catch (Exception) { }       // broken or out of reach
    }

    /// <param name="measure">Also say which build it was, in <see cref="Packed"/>.</param>
    public static Outfit Import(string package, string library, bool measure = false)
    {
        string folder;
        while (Directory.Exists(folder = Path.Combine(library, DateTime.Now.ToString("yyMMddHHmmssfff")))) Thread.Sleep(1);
        Directory.CreateDirectory(folder);
        try
        {
            return Reading(package, () =>
            {
                var outfit = new Outfit { Source = package, SourceTime = File.GetLastWriteTimeUtc(package), Folder = folder };
                outfit.Packed = Extract(package, folder, measure);
                outfit.Load();
                return outfit;
            });
        }
        catch { Directory.Delete(folder, true); throw; }
    }

    static (long Bytes, string SHA256)? Extract(string package, string folder, bool measure)
    {
        bool loose = Directory.Exists(package);
        using var file = loose ? Pack(package) : File.OpenRead(package);
        // From the same open file. Nobody can write to it before it is closed.
        (long, string)? packed = measure && !loose ? (file.Length, Convert.ToHexStringLower(SHA256.HashData(file))) : null;
        file.Position = 0;
        using (var zip = new ZipArchive(file))
        {
            JsonNode? Json(string name)
            {
                using var stream = zip.GetEntry(name)?.Open();
                return stream == null ? null : JsonNode.Parse(stream);
            }
            var meta = Json("meta.json") ?? throw NoMeta;
            meta["DefaultData"] ??= Json("default_mod.json");
            if (meta["Groups"] is not JsonArray { Count: > 0 })
                meta["Groups"] = new JsonArray([.. zip.Entries.Select(e => e.FullName).Where(n => Regex.IsMatch(n, @"^group_.*\.json$")).Order().Select(Json)]);
            foreach (var entry in zip.Entries.Where(e => e.Name != "" && !e.Name.EndsWith(".json")))
                entry.ExtractToFile(Path.Combine(folder, Local(entry.FullName)), true);
            File.WriteAllText(Path.Combine(folder, "outfit.json"), meta.ToJsonString());
        }
        return packed;
    }

    /// <summary>The name of its folder, all that counts of the saved path: the library is always next to the program, wherever that is now.</summary>
    [JsonIgnore] public string FolderName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder));
    static bool Holds(string folder) => Path.IsPathFullyQualified(folder) && File.Exists(Path.Combine(folder, "outfit.json"));

    /// <summary>Finds its folder in a library that was moved, renamed or copied.</summary>
    public void Locate(string library)
    {
        if (Path.Combine(library, FolderName) is var here && Holds(here)) Folder = here;
    }

    /// <summary>Whether its files are gone from the library that holds another outfit. Nothing is known of those it has in a library elsewhere.</summary>
    public bool GoneFrom(Outfit other) => Folder == "" || string.Equals(Path.GetDirectoryName(Folder), Path.GetDirectoryName(other.Folder), StringComparison.OrdinalIgnoreCase) && !Holds(Folder);

    /// <summary>Has the files of another version from now on.</summary>
    public void Take(Outfit other) => (Folder, Source, SourceTime, Packed) = (other.Folder, other.Source, other.SourceTime, other.Packed);

    /// <summary>
    /// Opens a saved outfit from its folder in the library, or imports its package again. A copied library made by an earlier
    /// version can still depend on the first one: the files then come over from there. Null when nothing can be opened, or
    /// when the package holds another mod now.
    /// </summary>
    public Outfit? Restore(string library)
    {
        Outfit? Files()
        {
            string here = Path.Combine(library, FolderName);
            if (!Holds(here))
            {
                if (FolderName == "" || !Holds(Folder)) return null;
                Directory.CreateDirectory(here);
                foreach (string file in Directory.GetFiles(Folder).OrderBy(f => Path.GetFileName(f) == "outfit.json"))      // last, so that half a copy doesn't count
                    File.Copy(file, Path.Combine(here, Path.GetFileName(file)), true);
            }
            return new() { Source = Source, SourceTime = SourceTime, Folder = here };
        }
        Outfit? Package()
        {
            if (!Path.Exists(Source)) return null;
            string name = NameIn(Source);
            if (name == Name) return Import(Source, library);
            Found = name;
            return null;
        }

        foreach (var open in new[] { Files, Package })
            try
            {
                if (open() is not { } outfit) continue;
                outfit.Follow(this);
                return outfit;
            }
            catch (Exception) { }       // damaged or out of reach
        return null;
    }

    /// <summary>What to tell about outfits that can't be opened.</summary>
    public static string LeftOut(string from, IReadOnlyCollection<Outfit> outfits) =>
        $"Left out of {from}. Their files are gone or damaged, and their packages can't replace them:\n\n"
        + string.Join("\n", outfits.Take(10).Select(o => $"{o.Name}\n    {(o.Source == "" ? "no known package" : o.Source)}{(o.Found == "" ? "" : $"\n    now holds another mod: {o.Found}")}"))
        + (outfits.Count > 10 ? $"\nand {outfits.Count - 10} more" : "");

    public void Load()
    {
        string text = File.ReadAllText(Path.Combine(Folder, "outfit.json"));
        var meta = JsonNode.Parse(text)!;
        Name = NameOf(meta, Source);
        Version = (string?)meta["Version"] ?? "";
        basics = meta["DefaultData"];
        Groups = [];
        UnsupportedGroups.Clear();
        foreach (var g in meta["Groups"]!.AsArray().OrderBy(g => (int?)g!["Priority"] ?? 0))
        {
            string type = (string?)g!["Type"] ?? "";
            if (type is not ("Single" or "Multi" or "Combining"))
            {
                UnsupportedGroups.Add(((string?)g["Name"] ?? "", type));
                continue;
            }
            if (g["Options"] is not JsonArray { Count: > 0 } options) continue;
            var group = new Group { Name = (string)g["Name"]!, Multi = type != "Single", Combinations = g["Containers"] as JsonArray, Options = [.. options.Select(o => new Option((string)o!["Name"]!, o))] };
            ulong start = (ulong?)g["DefaultSettings"] ?? 0;
            for (int i = 0; i < group.Options.Count; i++)
                group.Options[i].On = Choices.TryGetValue(group.Name, out var on) ? on.Contains(group.Options[i].Name)
                    : group.Multi ? (start >> i & 1) != 0 : start == (ulong)i;
            if (!group.Multi && group.Picked == null) group.Picked = group.Options[0];
            Groups.Add(group);
        }
        var pieces = GearTables.Replaced(Regex.Matches(text.ToLowerInvariant(), "\"(chara/[^\"]+)\":").Select(m => m.Groups[1].Value)).Select(g => g.Part).Distinct().Order();
        Dyes = [.. pieces.Select(p => GearTables.Names[p]).Prepend("Dyes").Select(n => Dyes.Find(d => d.Piece == n) ?? new() { Piece = n })];
        PropertyChanged?.Invoke(this, new(""));
    }

    /// <summary>Takes the choices made for another version of it.</summary>
    public void Follow(Outfit other)
    {
        (Choices, Separate, Dyes, Worn, Since) = (other.Choices, other.Separate, other.Dyes, other.Worn, other.Since);
        Load();
    }

    sealed record Choosing(Dictionary<string, List<string>> Choices, bool Separate, List<Dyeing> Dyes);

    /// <summary>The options and dyes that are chosen now, as a text that is the same for the same choices.</summary>
    [JsonIgnore] public string Chosen
    {
        get
        {
            Remember();
            return JsonSerializer.Serialize(new Choosing(Choices, Separate, [.. Dyes.Select(d => new Dyeing { Piece = d.Piece, First = d.First, Second = d.Second })]));
        }
    }

    /// <summary>Chooses those again.</summary>
    public void Choose(string chosen)
    {
        var (choices, separate, dyes) = JsonSerializer.Deserialize<Choosing>(chosen)!;
        Follow(new() { Choices = choices, Separate = separate, Dyes = dyes, Worn = Worn, Since = Since });
    }

    public static bool SameDyes(string chosen, string other)
    {
        static string Dyed(string all) { var (_, separate, dyes) = JsonSerializer.Deserialize<Choosing>(all)!; return $"{separate} {string.Join(' ', dyes.Select(d => $"{d.First}/{d.Second}"))}"; }
        return Dyed(chosen) == Dyed(other);
    }

    /// <summary>Whether it replaces what is worn on a part of the body.</summary>
    public bool Covers(int part) => GearTables.Replaced(Active().Files.Keys).Any(g => g.Part == part);

    public void Remember() => Choices = Groups.ToDictionary(g => g.Name, g => g.Options.Where(o => o.On).Select(o => o.Name).ToList());

    /// <summary>Game path to disk path for the chosen options, and their gear-table edits.</summary>
    public (Dictionary<string, string> Files, List<JsonNode> Edits) Active()
    {
        Dictionary<string, string> files = [];
        List<JsonNode> edits = [];
        foreach (var part in Groups.SelectMany(g => g.Chosen).Prepend(basics))
        {
            foreach (var (game, local) in part?["Files"]?.AsObject() ?? [])
                files[game.ToLowerInvariant()] = Path.Combine(Folder, Local((string)local!));
            foreach (var (game, other) in part?["FileSwaps"]?.AsObject() ?? [])
                if (Wardrobe.Vanilla((string)other!) is { } disk) files[game.ToLowerInvariant()] = disk;
            edits.AddRange(part?["Manipulations"]?.AsArray().OfType<JsonNode>() ?? []);
        }
        return (files, edits);
    }
}

/// <summary>An outfit, or the body under it, with a skin that is nowhere. The engine leaves out each piece that has it, with the cloth.</summary>
/// <param name="Outfit">Nothing for the bare body.</param>
/// <param name="Skin">The name the models give it. "bibo" is Bibo+.</param>
/// <param name="Pieces">What is left out, as in "Body".</param>
/// <param name="All">Nothing of the outfit is left.</param>
/// <param name="Installed">This copy has a body of its own, but not with this skin.</param>
/// <param name="File">The texture that is nowhere, when the skin itself is there.</param>
public sealed record Need(Outfit? Outfit, string Skin, string[] Pieces, bool All, bool Installed, string File = "")
{
    // An outfit can bring Bibo+'s skin without its textures.
    bool Bibo => Skin == "bibo" && (File == "" || !Installed && File.StartsWith("chara/bibo"));

    string Why => !Bibo ? File != "" ? $": a file of the skin isn't here ({File})" : $" without the skin of another body ({Skin})"
        : Installed ? " on this character: the Bibo+ that is installed has no skin for this clan" : " without Bibo+";

    // Setup's window offers Bibo+ only while there is none.
    string Way => Bibo && !Installed ? " To add it, close AetherFrame, run Setup.cmd again and choose your Bibo+ package." : "";

    /// <summary>Who lacks what.</summary>
    /// <param name="models">All that the character has on.</param>
    /// <param name="bringers">The outfits that brought some of them.</param>
    public static List<Need> Of(IEnumerable<RaceSkin.Lack> lacks, string[] models, IReadOnlyDictionary<string, Outfit> bringers, bool installed) =>
        [.. lacks.GroupBy(l => bringers.GetValueOrDefault(l.Model)).Select(own =>
        {
            var first = own.OrderByDescending(l => l.Skin == "bibo").First();
            string[] pieces = [.. own.Select(l => GearTables.Names[Array.IndexOf(models, l.Model)]).Distinct()];
            // Bare models that ask for Bibo+ are its own, so it is installed.
            return new Need(own.Key, first.Skin, pieces, own.Key != null && pieces.Length == models.Count(m => bringers.GetValueOrDefault(m) == own.Key),
                installed || own.Key == null, first.File);
        })];

    /// <summary>In words, with what helps.</summary>
    /// <param name="what">In place of the outfits' names.</param>
    /// <param name="so">What follows from it, as in ", so its fit can't be checked".</param>
    public static string Tell(IEnumerable<Need> needs, string what = "", string so = "") => string.Join(" ", needs.GroupBy(n => (n.Why, n.Way)).Select(same =>
    {
        var clothes = same.Where(n => n.Outfit != null).ToList();
        string[] names = clothes.Count == 0 ? ["The body"] : [.. clothes.Select(n => n.Outfit!.Name).Distinct()];
        if (names.Length > 1) names = [.. names.Select(n => $"\"{n}\"")];       // some have an "and" of their own
        string who = what != "" ? what : names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";
        return $"{who} can't be shown{(clothes.Count > 0 && clothes.All(n => n.All) ? "" : " in full")}{same.Key.Why}{so}.{same.Key.Way}";
    }));

    /// <summary>The same for several characters and versions, each thing once. Those that it is about come first, unless it is all of them.</summary>
    public static List<string> Tell(IReadOnlyCollection<(string Character, string Version, List<Need> Needs)> all, string so)
    {
        int characters = all.Select(a => a.Character).Distinct().Count(), versions = all.Select(a => a.Version).Distinct().Count();
        List<string> lines = [];
        foreach (var same in all.Where(a => a.Needs.Count > 0).GroupBy(a => Tell(a.Needs, so: so)))
            foreach (var alike in same.GroupBy(a => a.Version, a => a.Character).GroupBy(v => string.Join(", ", v.Distinct())))
            {
                List<string> whose = [];
                if (alike.First().Distinct().Count() < characters) whose.Add(alike.Key);
                if (alike.Count() < versions) whose.Add(string.Join(", ", alike.Select(v => v.Key)));
                lines.Add((whose.Count > 0 ? string.Join(", ", whose) + ": " : "") + same.Key);
            }
        return lines;
    }
}

/// <summary>Turns the worn outfits into engine commands.</summary>
static class Wardrobe
{
    public static string Library = "";
    static readonly string BodyFolder = Path.Combine(AppContext.BaseDirectory, "benchmark", "body");
    static readonly Dictionary<string, string> BodyFiles = Directory.Exists(BodyFolder)
        ? Directory.EnumerateFiles(BodyFolder, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(BodyFolder, file).Replace('\\', '/'), file => file)
        : [];
    public static readonly string[] SkeletonTables =
        [.. new[] { "hairskeletontemplate", "faceskeletontemplate", "extra_met", "extra_top" }.Select(t => $"chara/xls/charadb/{t}.est")];

    /// <summary>Keeps a file under a name that changes with its contents, so the engine never shows an old copy.</summary>
    public static string Keep(byte[] bytes, string path)
    {
        string disk = Path.Combine(Library, "game", Convert.ToHexString(MD5.HashData(bytes))[..10] + Path.GetFileName(path));
        if (!File.Exists(disk)) File.WriteAllBytes(disk, bytes);
        return disk;
    }

    static readonly Dictionary<string, string?> Kept = [];
    public static string? Vanilla(string path) =>
        Kept.TryGetValue(path, out string? disk) ? disk : Kept[path] = GameFiles.ReadOnce(path) is { } bytes ? Keep(bytes, path) : null;

    /// <summary>Whether this combination equips a top whose tail visibility can be changed.</summary>
    public static bool HasBody(IEnumerable<Outfit> worn, IEnumerable<Slot> pieces, int? onlySet) =>
        pieces.Any(p => p.Item > 0 && p.Part == 1 && p.Gear.Set > 0 && (onlySet == null || p.Gear.Set == onlySet)) ||
        worn.Any(o => GearTables.Replaced(o.Active().Files.Keys).Any(c => c.Part == 1 && (onlySet == null || c.Set == onlySet)));

    /// <summary>Outfits show over the game's own gear.</summary>
    /// <param name="needs">Gets what can't be shown, or not in full.</param>
    public static List<string> Commands(IEnumerable<Outfit> worn, IEnumerable<Slot> pieces, byte[] look, Display display,
        bool headOnly = false, int? onlySet = null, bool hideTail = false, MeshVisibility? visibility = null,
        List<Need>? needs = null)
    {
        // The base skin sits under every outfit, including in an empty wardrobe.
        // Select the bare models after checking which adjacent pieces use the game's body.
        int wearer = GearTables.RaceCode(look);
        var files = BodyFiles.Where(f => !headOnly && !f.Key.EndsWith(".mdl")).ToDictionary();
        List<JsonNode> edits = [];
        var gear = new ulong[10];
        var claims = new List<(int Part, int Set, int Variant, List<int> Folders, Dyeing Dyes)>();
        var bringers = new Dictionary<string, Outfit>();        // of each model
        foreach (var slot in pieces)
            if (slot.Item > 0) claims.Add((slot.Part, slot.Gear.Set, slot.Gear.Variant, [], slot));
        foreach (var outfit in worn)
        {
            var (own, more) = outfit.Active();
            edits.AddRange(more);
            foreach (var (game, disk) in own) files[game] = disk;
            foreach (string model in own.Keys.Where(k => k.EndsWith(".mdl"))) bringers[model] = outfit;
            foreach (var (set, part) in GearTables.Replaced(own.Keys))
                claims.Add((part, set, 0, [.. own.Keys.Select(k => Regex.Match(k, $@"/[ea]{set:d4}/material/v(\d{{4}})/")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))], outfit.DyesOf(part)));
        }

        if (headOnly) claims.RemoveAll(c => c.Part != 0);
        if (onlySet.HasValue)
        {
            claims.RemoveAll(c => c.Set != onlySet);
            if (claims.Count == 0) throw new ArgumentException($"No active item uses set {onlySet}.");
        }
        // The last claim wins when assembling gear below. Override only the equipped top.
        int body = hideTail ? claims.LastOrDefault(c => c.Part == 1).Set : 0;
        if (hideTail && body == 0) throw new ArgumentException("--hide-tail needs an active Body item.");
        var tables = new List<string>();
        var variants = new Dictionary<(bool, int), byte[]?>();
        foreach (var key in claims.Select(c => (Accessory: c.Part >= 5, c.Set)).Distinct())
        {
            tables.AddRange(GearTables.Commands(key.Accessory, key.Set, edits, wearer, hideTail && key.Set == body));
            string name = $"{(key.Accessory ? 'a' : 'e')}{key.Set:d4}", path = $"chara/{(key.Accessory ? "accessory" : "equipment")}/{name}/{name}.imc";
            var imc = files.TryGetValue(path, out var disk) ? File.ReadAllBytes(disk) : GameFiles.Read(path);
            variants[key] = imc = GearTables.Variants(imc, key.Accessory, key.Set, edits);
            if (imc != null) files[path] = Keep(imc, path);
        }
        var materials = new int[10];
        foreach (var (part, set, known, folders, dyes) in claims)
        {
            var imc = variants[(part >= 5, set)];
            int variant = known > 0 ? known : GearTables.VariantFor(imc, part, folders);
            gear[part] = (uint)set | (ulong)(uint)variant << 16 | (ulong)(uint)dyes.First << 24 | (ulong)(uint)dyes.Second << 32;
            materials[part] = imc?[4 + (variant * 5 + part % 5) * 6] ?? 1;
        }

        var models = gear.Select((g, part) => GearTables.Model(part, (int)(g & 0xFFFF), edits, wearer)).ToArray();
        AddVanilla(files, models, gear, materials, look[6], wearer);
        ReplaceShader(files);
        if (headOnly || wearer != 801)
        {
            // Some clans reuse the first clan's face models. For a numbered
            // second set the game adds 100 to the face menu position.
            int face = DrawNames.Face(look);
            int skeleton = GearTables.Skeleton("faceskeletontemplate", wearer, face);
            if (skeleton == 0) throw new InvalidDataException($"No face skeleton for c{wearer:d4} f{face:d4}.");
            string human = $"chara/human/c{wearer:d4}";
            foreach (string part in new[] {
                $"{human}/obj/face/f{face:d4}/model/c{wearer:d4}f{face:d4}_fac.mdl",
                $"{human}/skeleton/face/f{skeleton:d4}/skl_c{wearer:d4}f{skeleton:d4}.sklb" })
                files.TryAdd(part, Vanilla(part) ?? throw new FileNotFoundException(part));
            // The newer Au Ra faces split the horns into their own material.
            // Keep the installed face's skin draws and maps together. The
            // benchmark alone lacks the horn material on all eight models.
            if (wearer is 1301 or 1401)
                AddFaceMaterials(files, wearer, face, look[4] == 12);
        }
        if (headOnly)
        {
            // A benchmark copy with another body in its archives can lack the other clans' skin materials.
            foreach (string part in new[] { "top", "dwn", "glv", "sho" })
            {
                string bare = $"chara/equipment/e0000/model/c0201e0000_{part}.mdl";
                if (Vanilla(bare) is { } original) files[bare] = original;
            }
        }
        else
        {
            AddBody(files, models, wearer);
            foreach (var (path, disk) in BodyFiles.Where(f => f.Key.EndsWith(".mdl"))) files.TryAdd(path, disk);
            if (RacePreview.Supports(look))
            {
                var lacks = RaceSkin.Apply(files, models, wearer, look[4]);
                needs?.AddRange(Need.Of(lacks, models, bringers, BodyFiles.Count > 0));
            }
        }
        string stand = headOnly ? "lift 0" : Stand(files, models, gear, edits, wearer);        // on the feet that are there in the end
        visibility?.Apply(files, models, gear, headOnly, look, materials);
        Displays.Apply(display, files);
        return ["file clear", .. files.Select(f => $"file {f.Key}|{f.Value}"), .. tables, $"look {Convert.ToHexString(look)}", stand, "wear " + string.Join(' ', gear.Select(g => g.ToString("x")))];
    }

    /// <summary>Face skin materials and their textures for the installed Au Ra mesh.</summary>
    static void AddFaceMaterials(Dictionary<string, string> files, int wearer, int face, bool xaela)
    {
        void Require(string path)
        {
            if (!files.ContainsKey(path)) files[path] = Vanilla(path) ?? throw new FileNotFoundException(path);
        }
        // Both clans share the mesh. Xaela use the second series of skin
        // materials for their dark scales, including the horn section.
        string root = $"chara/human/c{wearer:d4}/obj/face";
        string id = $"c{wearer:d4}f{face:d4}";
        int number = xaela ? face + 100 : face;
        var model = File.ReadAllBytes(files[$"{root}/f{face:d4}/model/{id}_fac.mdl"]);
        foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(model), @"/mt_c\d{4}f\d{4}_fac_\w+\.mtrl"))
        {
            string path = $"{root}/f{number:d4}/material" + m.Value.Replace(id, $"c{wearer:d4}f{number:d4}");
            Require(path);
            var material = Encoding.Latin1.GetString(File.ReadAllBytes(files[path]));
            foreach (Match map in Regex.Matches(material, @"chara/human/c\d{4}/obj/face/[\w/-]+\.tex"))
                Require(map.Value);
        }
    }

    static int RaceOf(string model) => int.Parse(Regex.Match(model, @"/c(\d{4})").Groups[1].Value);

    /// <summary>Game files the outfits and the haircut rely on that the benchmark may not have.</summary>
    static void AddVanilla(Dictionary<string, string> files, string[] models, ulong[] gear, int[] materials, int hair, int wearer)
    {
        void Add(string path)
        {
            if (!files.ContainsKey(path) && Vanilla(path) is { } disk) files[path] = disk;
        }
        string head = $"chara/human/c{wearer:d4}/obj/hair/h{hair:d4}/model/c{wearer:d4}h{hair:d4}_hir.mdl";
        Add(head);
        if (files.TryGetValue(head, out string? cut))
            foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(cut)), @"/mt_(c\d{4})(h\d{4})_\w+\.mtrl"))
                Add($"chara/human/{m.Groups[1].Value}/obj/hair/{m.Groups[2].Value}/material/v0001{m.Value}");
        // Extra skeletons follow the equipment model, which can be shared by several races.
        foreach (var (kind, table, set, race) in new[] {
            ("hair", "hairskeletontemplate", hair, wearer),
            ("met", "extra_met", (int)(gear[0] & 0xFFFF), RaceOf(models[0])),
            ("top", "extra_top", (int)(gear[1] & 0xFFFF), RaceOf(models[1])) })
        {
            string bones = $"{kind[0]}{GearTables.Skeleton(table, race, set):d4}";
            string folder = $"chara/human/c{race:d4}/skeleton/{kind}/{bones}";
            Add($"{folder}/skl_c{race:d4}{bones}.sklb");
            Add($"{folder}/phy_c{race:d4}{bones}.phyb");
        }

        for (int part = 0; part < 10; part++)
        {
            int set = (int)(gear[part] & 0xFFFF);
            if (set == 0) continue;
            Add(models[part]);
            string name = $"{(part >= 5 ? 'a' : 'e')}{set:d4}", folder = $"chara/{(part >= 5 ? "accessory" : "equipment")}/{name}";
            foreach (string model in files.Where(f => f.Key.StartsWith(folder + "/model/")).Select(f => f.Value).ToList())
                foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(model)), @"/mt_[\w.]+\.mtrl"))
                    Add($"{folder}/material/v{materials[part]:d4}{m.Value}");
        }
        foreach (string material in files.Where(f => f.Key.EndsWith(".mtrl")).Select(f => f.Value).ToList())
            foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(material)), @"chara/(equipment|accessory|common|human/c\d{4}/obj/hair)/[\w/-]+\.tex"))
                Add(m.Value);
    }

    /// <summary>The game's shader for see-through gear is newer than the benchmark, which would stop. There, the ordinary one does it.</summary>
    static void ReplaceShader(Dictionary<string, string> files)
    {
        const string newer = "charactertransparency.shpk";
        const uint solid = 0x29AC0223, newerSetting = 0xD925FF32;       // texels less solid than this are see-through
        foreach (string path in files.Keys.Where(k => k.EndsWith(".mtrl")).ToList())
        {
            byte[] material = File.ReadAllBytes(files[path]);
            int at = Encoding.Latin1.GetString(material).IndexOf(newer);
            if (at < 0) continue;
            Encoding.ASCII.GetBytes("character.shpk".PadRight(newer.Length, '\0')).CopyTo(material, at);

            int U16(int place) => BitConverter.ToUInt16(material, place);
            int shader = 16 + 4 * (material[12] + material[13] + material[14]) + U16(8) + material[15] + U16(6);
            int first = shader + 12 + 8 * U16(shader + 2), values = first + 8 * U16(shader + 4) + 12 * U16(shader + 6);
            var settings = Enumerable.Range(0, U16(shader + 4)).ToDictionary(i => BitConverter.ToUInt32(material, first + 8 * i), i => first + 8 * i);
            if (!settings.ContainsKey(solid) && settings.TryGetValue(newerSetting, out int setting))
            {
                BitConverter.TryWriteBytes(material.AsSpan(setting), solid);
                BitConverter.TryWriteBytes(material.AsSpan(values + U16(setting + 4)), 1f);
            }
            files[path] = Keep(material, path);
        }
    }

    /// <summary>Game gear comes with the game's own body, and most outfits with Bibo+, which the benchmark copy has. Bare parts take the one next to them, so that no seam shows.</summary>
    static void AddBody(Dictionary<string, string> files, string[] models, int wearer)
    {
        // whether the skin a piece shows is the game's own
        bool? Plain(int part) => files.TryGetValue(models[part], out string? disk) && Regex.Match(Encoding.Latin1.GetString(File.ReadAllBytes(disk)), @"/mt_c\d{4}b\d{4}_(\w+)\.mtrl") is { Success: true } skin ? skin.Groups[1].Value == "a" : null;
        bool top = Plain(1) ?? Plain(3) ?? Plain(2) ?? Plain(4) ?? false, legs = Plain(3) ?? top;
        foreach (var (part, plain) in new[] { (1, top), (2, top), (3, legs), (4, legs) })
        {
            string bare = GearTables.Model(part, 0, [], wearer);
            if (plain && models[part] == bare) files.TryAdd(bare, Vanilla(bare)!);
        }
    }

    /// <summary>How far the shoes raise the character, as SimpleHeels reads it from the model.</summary>
    static float Lift(Dictionary<string, string> files, ulong[] gear)
    {
        string model = $"e{gear[4] & 0xFFFF:d4}_sho.mdl";
        foreach (string disk in files.Where(f => f.Key.EndsWith(model)).Select(f => f.Value))
        {
            var m = Regex.Match(Encoding.Latin1.GetString(File.ReadAllBytes(disk)), @"heels_offset(=[-\d.]+|_[a-jn_]+)");
            if (!m.Success) continue;
            string text = m.Groups[1].Value[1..].Replace("n_", "-").Replace('_', '.');
            if (float.TryParse(string.Concat(text.Select(c => c is >= 'a' and <= 'j' ? (char)(c - 'a' + '0') : c)), CultureInfo.InvariantCulture, out float lift)) return lift;
        }
        return 0;
    }

    /// <summary>How the engine makes the character stand: raised by the shoes, or let down onto soles without any.</summary>
    static string Stand(Dictionary<string, string> files, string[] models, ulong[] gear, List<JsonNode> edits, int wearer)
    {
        float lift = Lift(files, gear);
        if (lift <= 0 && GearTables.HidesFeet(gear, edits)) return "lift 0";
        // Bibo+'s own feet ask SimpleHeels for 2 cm less. That much would also push a knee or the seat into the ground.
        string soles = lift > 0 || (files.TryGetValue(models[4], out string? disk) ? File.ReadAllBytes(disk) : RaceSkin.Baked(models[4])) is not { } model
            ? "" : BareFeet.Soles(model, RaceOf(models[4]), wearer, RaceSkin.Baked);
        return string.Create(CultureInfo.InvariantCulture, $"lift {(soles == "" ? lift : 0)}{soles}");
    }
}
