using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumina;

namespace AetherFrame;

/// <summary>Session-only edits to the resolved preview. Each model starts from its original bytes.</summary>
internal sealed class MeshVisibility(params string[] selectors)
{
    internal static readonly Lazy<GameData> Benchmark = new(() =>
        new GameData(Path.Combine(AppContext.BaseDirectory, "benchmark", "game", "sqpack")));

    public SkinSections Sections { get; private set; } = new();
    public bool TraceSources { get; set; }
    public SourceLookup? Sources { get; private set; }
    public bool TraceNames { get; set; }
    public DrawNames.Catalogue? Names { get; private set; }
    public List<MeshParts.Part> Parts { get; } = [];
    /// <summary>The character wearing the models, even when the models are shared.</summary>
    public int Wearer { get; private set; }
    /// <summary>For which people each slot's model is made, as in 201. Models for different ones don't fit together before the game fits them to her.</summary>
    public Dictionary<string, int> Races { get; } = [];
    /// <summary>Clothing actually equipped. Empty slots may still supply a model with underwear.</summary>
    public HashSet<string> Equipped { get; } = [];
    public HashSet<string> Hidden { get; set; } = [];
    /// <summary>With TraceSources, all that is worn, to say what a recording doesn't have.</summary>
    public List<DrawnParts.Cloth> Clothes { get; } = [];
    readonly Dictionary<string, string> identities = [];

    /// <summary>The same parts hidden of the same models.</summary>
    public MeshVisibility Copy()
    {
        var copy = new MeshVisibility { Hidden = [.. Hidden] };
        foreach (var (slot, hash) in identities) copy.identities[slot] = hash;
        return copy;
    }

    public void Apply(Dictionary<string, string> files, string[] models, ulong[] gear, bool headOnly, byte[] look, int[] materials)
    {
        Wearer = GearTables.RaceCode(look);
        Parts.Clear();
        Races.Clear();
        Equipped.Clear();
        Clothes.Clear();
        Sections = new();
        Sources = TraceSources || TraceNames ? new() : null;
        byte[]? Read(string path) => files.TryGetValue(path, out string? disk) ? File.ReadAllBytes(disk) :
            Benchmark.Value.GetFile(path)?.Data;
        Names = TraceNames ? new(Sources!, Read) : null;
        if (Names != null)
            foreach (var (slot, path) in DrawNames.Character(Wearer, look))
                Names.Add(slot, path);
        var current = new Dictionary<string, string>();
        var loaded = new Dictionary<string, MeshParts>();
        var clothes = new List<(string Slot, string Path, int Variant, IEnumerable<MeshParts.Part> Parts)>();
        for (int i = 0; i < models.Length; ++i)
        {
            string path = models[i], slot = GearTables.Parts[i];
            bool bare = (gear[i] & 0xFFFF) == 0;
            if (!bare) Equipped.Add(slot);
            if (bare && i is < 1 or > 4) continue;
            if (bare && headOnly)
            {
                Names?.Add(slot, path, bare);
                continue;
            }
            Names?.Equip(slot, path, bare, materials[i]);
            // The base skin can be in the benchmark's archives.
            // Importing the installed game's stock skin instead would change the fit.
            var bytes = Read(path);
            bool optional = Sources != null && selectors.Length == 0 && Hidden.Count == 0;
            if (bytes == null)
            {
                Sources?.Missing(slot);
                if (Sources != null && !bare) Clothes.Add(DrawnParts.Cloth.Unread(slot));
                if (bare || optional) continue;
                throw new InvalidDataException($"No preview model for {path}.");
            }
            MeshParts mesh;
            try { mesh = new MeshParts(bytes, slot, Sections); }
            catch (InvalidDataException) when (optional)
            {
                // An unsupported declaration can still render. Preserve the capture and
                // trace other slots, but never use a partially decoded model as a source.
                Sources!.Missing(slot);
                if (!bare) Clothes.Add(DrawnParts.Cloth.Unread(slot));
                continue;
            }
            current[slot] = Convert.ToHexString(SHA256.HashData(bytes));
            if (Regex.Match(path, @"/c(\d{4})[ea]\d{4}_\w+\.mdl$") is { Success: true } made) Races[slot] = int.Parse(made.Groups[1].Value);
            loaded[path] = mesh;
            Parts.AddRange(mesh.Parts);
            if (Sources != null && !bare) clothes.Add((slot, path, materials[i], mesh.Parts));
        }

        // A rebuild can reuse the same mesh number for a different part. Keep a studio
        // selection only while the specific underlying model is byte-for-byte identical.
        Hidden.RemoveWhere(id =>
        {
            var slot = id.Split('.')[0];
            return !current.TryGetValue(slot, out var hash) || identities.GetValueOrDefault(slot) != hash;
        });
        identities.Clear();
        foreach (var (slot, hash) in current) identities.Add(slot, hash);
        foreach (string selector in selectors)
        {
            var matches = Parts.Where(p => p.Is(selector)).ToList();
            if (matches.Count == 0)
                throw new ArgumentException($"No mesh matches '{selector}'. Use --list-meshes with these options first.");
            Hidden.UnionWith(matches.Select(p => p.Id));
        }
        foreach (var (slot, path, variant, parts) in clothes) Clothes.AddRange(DrawnParts.Cloth.Of(slot, path, variant, parts, Hidden, Read));
        foreach (var (path, mesh) in loaded)
        {
            if (Sources != null) mesh.IndexSources(Sources, Hidden);
            if (mesh.Parts.Any(p => Hidden.Contains(p.Id)))
                files[path] = Wardrobe.Keep(mesh.Hide(Hidden), path);
        }
    }

    public void Write(string file)
    {
        var info = new { Models = identities, Parts, Hidden = Hidden.Order().ToArray() };
        File.WriteAllText(file, JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(file);
    }
}
