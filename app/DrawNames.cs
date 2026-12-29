using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Names are independent of the shader kind. One submitted draw can cover several islands of one mesh.</summary>
internal sealed class DrawNames(DrawNames.Info[] draws, Func<(string Mesh, string Material)[]>? meshes = null)
{
    public sealed record Info(string Name, string? Model = null, string? Material = null, string? Mesh = null,
        string? Piece = null, string? Region = null, bool? AlphaTest = null)
    {
        public bool Worn => Name == "outfit";
        /// <summary>Made by a package, and so with a colour of its own in Parts. What hangs on her tail isn't clothing.</summary>
        public bool Made => Worn || Name == Ornament;
    }
    public const string Ornament = "tail ornament";

    readonly Info?[]?[] islands = new Info?[draws.Length][];
    public int Count => draws.Length;
    public Info this[int draw] => draws[draw];
    public Info At(int draw, int triangle) => islands[draw]?[triangle] ?? draws[draw];
    public string[] Notes { get; private set; } = [];

    /// <summary>What a mesh is called through all options: its slot, its material and which mesh with that material it is.
    /// The meshes that aren't drawn are here too, so hiding one changes nothing for the others.</summary>
    public IReadOnlyDictionary<string, string> Keys => keys ??= (meshes?.Invoke() ?? [])
        .Concat(draws.Where(d => d.Made && d.Mesh != null).Select(d => (Mesh: d.Mesh!, Material: d.Material ?? ""))).DistinctBy(m => m.Mesh)
        .GroupBy(m => $"{m.Mesh.Split('.')[0]} {DrawnParts.MaterialName(m.Material)}")
        .SelectMany(same => same.OrderBy(m => int.Parse(m.Mesh.Split('.')[1])).Select((m, i) => (m.Mesh, Key: $"{same.Key} {i + 1}")))
        .ToDictionary(m => m.Mesh, m => m.Key);
    Dictionary<string, string>? keys;

    internal static int Face(byte[] look) => look[5] + (look[4] is 2 or 4 or 8 or 10 ? 100 : 0);

    internal static IEnumerable<(string Slot, string Model)> Character(int wearer, byte[] look)
    {
        string root = $"chara/human/c{wearer:d4}/obj";
        string Model(string folder, string id, string part) => $"{root}/{folder}/{id}/model/c{wearer:d4}{id}_{part}.mdl";
        yield return ("face", Model("face", $"f{Face(look):d4}", "fac"));
        yield return ("hair", Model("hair", $"h{look[6]:d4}", "hir"));
        if (wearer is 701 or 801 or 1301 or 1401 or 1501 or 1601)
            yield return ("tail", Model("tail", $"t{look[22]:d4}", "til"));
        if (wearer is 1701 or 1801)
            yield return ("ears", Model("zear", $"z{look[22]:d4}", "zer"));
    }

    /// <summary>Keep the extra models out of the sources used to measure clothes and skin.</summary>
    internal sealed class Catalogue(SourceLookup equipment, Func<string, byte[]?> read)
    {
        readonly SourceLookup character = new();
        readonly Dictionary<string, (string Path, bool Bare, int Variant, SourceLookup Lookup)> models = [];
        readonly Dictionary<string, Info> meshes = [];
        readonly Dictionary<string, Info> pieces = [];
        readonly List<string> missing = [];
        (string Mesh, string Material)[]? made;
        bool fur;

        public void Equip(string slot, string path, bool bare, int variant) => models[slot] = (path, bare, variant, equipment);

        public void Add(string slot, string path, bool bare = false)
        {
            try
            {
                if (read(path) is { } data)
                {
                    var mesh = new MeshParts(data, slot);
                    mesh.IndexSources(character);
                    mesh.IndexShapes(character);
                    models[slot] = (path, bare, 1, character);
                    if (slot == "tail") fur = mesh.Parts.Any(p => IsFur(p.Material));
                    return;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
            missing.Add($"Could not read {path}. Its draws cannot be named.");
        }

        // The game calls the material of every tail mt_c0801t0003_a. Packages put a word there, as in mt_c0801t0003_xmas01_gold.
        static bool IsFur(string material) => Regex.IsMatch(material, @"^/?mt_c\d{4}t\d{4}_[a-z]\.mtrl$");

        // Everything that packages made. The lookups leave out what is hidden, so the models are read once more.
        (string Mesh, string Material)[] Made() => made ??= [.. models.Where(m => !m.Value.Bare).SelectMany(m =>
        {
            var (slot, (path, _, _, lookup)) = m;
            bool worn = lookup == equipment;
            if (!worn && !(slot == "tail" && fur)) return [];
            try
            {
                return read(path) is not { } data ? [] : new MeshParts(data, slot).Parts
                    .Where(p => p.Region == "" && !IsFar(p) && (worn || !IsFur(p.Material))).Select(p => (p.Group, p.Material)).Distinct();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return []; }
        })];

        // The same mesh can be there again for a distance. Up close the game draws the first.
        internal static bool IsFar(MeshParts.Part part) => part.Label.Contains(" · LOD ");

        Info Mesh(MeshParts.Part part, FitMap.Surface kind)
        {
            if (meshes.TryGetValue(part.Group, out var known)) return known;
            string slot = part.Group.Split('.')[0], material = part.Material;
            var (path, bare, variant, _) = models[slot];
            string name = slot switch
            {
                "hair" when material.Contains("_acc_") => "hair ornament",
                "face" when material.Contains("_iri_") => "irises",
                "face" when material.Contains("_etc_") => "brows and lashes",
                // A bow or bells. A tail whose fur has another name stays the tail, and so does what has the shader of fur or skin.
                "tail" when fur && kind == FitMap.Surface.Garment && !IsFur(material) => Ornament,
                "hair" or "face" or "tail" or "ears" => slot,
                _ when part.Region != "" || kind == FitMap.Surface.Body => "skin",
                "dwn" when bare => "shorts",
                _ when bare => "underwear",
                _ => "outfit"
            };
            bool? alpha = null;
            try { if (read(MaterialFile(path, slot, variant, material)) is { } bytes) alpha = AlphaTest(bytes); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
            return meshes[part.Group] = new(name, path, material, part.Group, AlphaTest: alpha);
        }

        // A hidden part can remove any number of triangles. Intersect the claims of the remaining ones until
        // their mesh is known. A triangle shared by two levels of detail need not make the draw ambiguous.
        Info? Identify(Vector3[] bind, FitMap.Surface kind)
        {
            var possible = new Dictionary<string, MeshParts.Part>();
            var matches = new Dictionary<string, MeshParts.Part>();
            void Match(SourceLookup lookup, int i)
            {
                var (one, many) = lookup.Candidates(bind[i], bind[i + 1], bind[i + 2]);
                if (one != null) matches[one.Group] = one;
                if (many != null) foreach (var part in many) matches[part.Group] = part;
            }
            for (int i = 0; i < bind.Length; i += 3)
            {
                if (bind[i] == bind[i + 1] || bind[i + 1] == bind[i + 2] || bind[i] == bind[i + 2]) continue;
                matches.Clear();
                Match(equipment, i);
                Match(character, i);
                if (matches.Count == 0) continue;
                if (possible.Count == 0) (possible, matches) = (matches, possible);
                else foreach (string key in possible.Keys) if (!matches.ContainsKey(key)) possible.Remove(key);
                if (possible.Count <= 1) break;
            }
            if (possible.Count > 1 && possible.Values.Where(p => !IsFar(p)).ToArray() is [var near]) return Mesh(near, kind);
            if (possible.Count == 1) return Mesh(possible.Values.First(), kind);
            if (possible.Values.Select(p => Mesh(p, kind) with { Mesh = null }).Distinct().ToArray() is [var shared]) return shared;
            return null;
        }

        public DrawNames Identify(FitMap.Piece[] captures)
        {
            var draws = new Info[captures.Length];
            var names = new DrawNames(draws, Made);
            var notes = new List<string>(missing);
            foreach (string slot in equipment.MissingSlots) notes.Add($"Could not read the {slot} model. Its draws cannot be named.");
            for (int d = 0; d < captures.Length; d++)
            {
                var capture = captures[d];
                var info = capture.Bind is { } p ? Identify(p, capture.Kind) : null;
                if (info == null)
                {
                    // Some skin seams have no corresponding model triangle. The shader still tells us which
                    // skin they belong to. It cannot tell clothing from underwear, or hair from a tail.
                    draws[d] = new(capture.Kind switch
                    {
                        FitMap.Surface.Body => "skin", FitMap.Surface.Face => "face", _ => "unknown"
                    });
                    // A seam with a known skin shader needs no warning on every job. Its
                    // null model and material still distinguish it from an exact match.
                    if (draws[d].Name == "unknown" && (capture.Bind == null || HasTriangle(capture.Bind)))
                        notes.Add($"Some {capture.Kind} draws have no matching model. Their parts and materials are unknown.");
                    continue;
                }
                draws[d] = info;
                if (info.Mesh == null || capture.Bind is not { } bind) continue;
                var lookup = models[info.Mesh.Split('.')[0]].Lookup;
                var ids = names.islands[d] = new Info?[bind.Length / 3];
                for (int i = 0; i < bind.Length; i += 3)
                {
                    var (one, many) = lookup.Candidates(bind[i], bind[i + 1], bind[i + 2]);
                    if (many != null)
                        foreach (var candidate in many)
                            if (candidate.Group == info.Mesh)
                            {
                                if (one != null) { one = null; break; }
                                one = candidate;
                            }
                    if (one == null || one.Group != info.Mesh) continue;
                    if (!pieces.TryGetValue(one.Id, out var piece))
                        pieces[one.Id] = piece = info with { Piece = one.Id, Region = one.Region == "" ? null : one.Region };
                    ids[i / 3] = piece;
                }
            }
            names.Notes = [.. notes.Distinct()];
            return names;
        }
    }

    /// <summary>What is hidden keeps its corners, all in one place for each triangle.</summary>
    internal static bool HasTriangle(Vector3[] p)
    {
        for (int i = 0; i < p.Length; i += 3)
            if (p[i] != p[i + 1] && p[i + 1] != p[i + 2] && p[i] != p[i + 2]) return true;
        return false;
    }

    /// <summary>Where the game looks for a material that a model names. It knows no capitals.</summary>
    internal static string MaterialFile(string model, string slot, int variant, string material)
    {
        string folder = model[..model.LastIndexOf("/model/", StringComparison.Ordinal)] + "/material";
        if (slot != "face" && slot != "ears") folder += $"/v{Math.Max(1, variant):d4}";
        // A shared hairstyle can use another race's textures.
        if (Regex.Match(material, @"^/?mt_(c\d{4})([htb]\d{4})_") is { Success: true } match)
        {
            string id = match.Groups[2].Value;
            string obj = id[0] switch { 'h' => "hair", 't' => "tail", _ => "body" };
            folder = $"chara/human/{match.Groups[1].Value}/obj/{obj}/{id}/material/v0001";
        }
        return $"{folder}/{material.TrimStart('/')}".ToLowerInvariant();
    }

    // Where the settings of the shader begin, or -1.
    static int Shader(byte[] data)
    {
        if (data.Length < 16) return -1;
        int at = 16 + 4 * (data[12] + data[13] + data[14]) + BitConverter.ToUInt16(data, 8) + data[15] + BitConverter.ToUInt16(data, 6);
        return at + 12 <= data.Length ? at : -1;
    }

    /// <summary>The shader that draws a material, as in characterglass, or nothing if it can't be read.</summary>
    internal static string ShaderName(byte[] data)
    {
        if (Shader(data) < 0) return "";
        int start = 16 + 4 * (data[12] + data[13] + data[14]) + BitConverter.ToUInt16(data, 10);
        int end = start < data.Length ? Array.IndexOf(data, (byte)0, start) : -1;
        return end < 0 ? "" : Path.GetFileNameWithoutExtension(Encoding.Latin1.GetString(data, start, end - start));
    }

    /// <summary>g_AlphaThreshold in the material's shader constants. Missing or unsupported doesn't mean opaque.</summary>
    internal static bool? AlphaTest(byte[] data)
    {
        int U16(int at) => BitConverter.ToUInt16(data, at);
        int shader = Shader(data);
        if (shader < 0) return null;
        int start = shader + 12 + U16(shader + 2) * 8, end = start + U16(shader + 4) * 8;
        int values = end + U16(shader + 6) * 12;
        if (values + U16(shader) > data.Length) return null;
        for (int at = start; at < end; at += 8)
            if (BitConverter.ToUInt32(data, at) is 0x29AC0223 or 0xD925FF32 &&
                U16(at + 6) >= 4 && U16(at + 4) + 4 <= U16(shader))
                return BitConverter.ToSingle(data, values + U16(at + 4)) > 0;
        return null;
    }
}
