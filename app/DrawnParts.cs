using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>Which piece each triangle of a captured pose belongs to, as a number: an island of the clothes, a part of the skin, or the face.</summary>
internal sealed partial class DrawnParts
{
    /// <param name="Id">As in --list-meshes. Cloth whose triangles lie twice in the same place has no single ID there, and is named after its mesh, as in "top.2, doubled piece 1".</param>
    /// <param name="Slot">As in sho, or nothing for the face and for what isn't in the outfit's models.</param>
    /// <param name="Garment">Not skin.</param>
    public sealed record Part(string Id, string Slot, string Material, bool Garment = true)
    {
        /// <summary>As in "top.2.1 (rib)".</summary>
        public string Name => Id + Cloth;
        /// <summary>The mesh, as in "top.2". Its pieces are the cords of a net or the stitches of a seam.</summary>
        public string Layer => Id.Contains(", ") ? Id.Split(", ")[0] : Slot == "" ? Id : Id[..Id.LastIndexOf('.')];
        public string LayerName => Layer + Cloth;
        string Cloth => Material == "" ? "" : $" ({MaterialName(Material)})";
    }
    [GeneratedRegex(@"^/?mt_(?:c\d{4}[a-z]\d{4}_(?:(?:met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)_)?)?(.+)\.mtrl$")]
    private static partial Regex Short();
    public static string MaterialName(string material) => Short().Replace(material, "$1");

    public static string? Stock(string slot, IReadOnlySet<string>? equipped) =>
        slot == "" || equipped == null || equipped.Contains(slot) ? null : slot == "dwn" ? "the game's shorts" : "the game's underwear";

    public IReadOnlyList<Part> Parts => parts;
    readonly List<Part> parts = [];
    /// <summary>The meshes of solid cloth with their materials. One that is glass or hidden isn't drawn as such, and a later comparison has to know.</summary>
    public SortedDictionary<string, string> Garments => new(parts.Where(p => p.Garment && p.Slot != "").DistinctBy(p => p.Layer)
        .ToDictionary(p => p.Layer, p => MaterialName(p.Material)), StringComparer.Ordinal);
    /// <summary>For each piece, a number for its mesh, below the number of pieces.</summary>
    public int[] Layers { get; }
    readonly Dictionary<string, int> layers = [];
    public int LayerOf(string layer) => layers[layer];
    readonly HashSet<string> solid, skin = [];
    // Meshes with triangles that are in another mesh too, and whether those are among the pieces, under whichever name.
    readonly Dictionary<string, bool> shared = [];
    // Meshes with triangles that were drawn, but that two slots have, so that they are in none.
    readonly HashSet<string> torn = [];
    /// <summary>A mesh of the clothes as the model has it, or a whole piece without any, as in top.</summary>
    /// <param name="Kind">What the game draws it as, if that isn't cloth, as in "drawn as glass". A recording never has it as cloth then.</param>
    /// <param name="Otherwise">Why a recording doesn't have it, if it is drawn as cloth.</param>
    public sealed record Cloth(string Id, string Material, string Kind, string Otherwise)
    {
        public string Slot => Id.Split('.')[0];
        /// <summary>As in "top.3 (lace)".</summary>
        public string Name => Material == "" ? Id : $"{Id} ({MaterialName(Material)})";
        /// <param name="shader">As in characterglass, or nothing if it isn't known.</param>
        public static Cloth By(string shader, string id, string material) => new(id, material,
            shader switch { "characterglass" => "drawn as glass", "skin" => AsSkin, "hair" => "drawn as hair", _ => "" },
            shader switch { "character" or "characterlegacy" => "hidden", "skin" => "hidden or drawn as skin", "" => "hidden or not drawn as cloth", _ => $"hidden or drawn by {shader}" });
        /// <summary>A piece whose model can't be read.</summary>
        public static Cloth Unread(string slot) => new(slot, "", "", "not readable");
        /// <summary>A piece that the engine doesn't draw (see <see cref="Need"/>). Some it draws all the same, and then this says nothing.</summary>
        public static Cloth LeftOut(string slot) => new(slot, "", "left out (its skin is missing)", "");

        /// <summary>All meshes of a piece, or the piece itself if it has none but skin.</summary>
        /// <param name="model">Its path in the game, which says where its materials are.</param>
        /// <param name="hidden">Parts that were taken away on purpose.</param>
        /// <param name="read">Reads a file of the game, or returns nothing if it isn't there.</param>
        public static Cloth[] Of(string slot, string model, int variant, IEnumerable<MeshParts.Part> parts, IReadOnlySet<string> hidden, Func<string, byte[]?> read)
        {
            var shaders = new Dictionary<string, string>();
            string Shader(string material)
            {
                if (shaders.TryGetValue(material, out string? known)) return known;
                try { return shaders[material] = read(DrawNames.MaterialFile(model, slot, variant, material)) is { } data ? DrawNames.ShaderName(data) : ""; }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return shaders[material] = ""; }
            }
            Cloth[] meshes = [.. parts.Where(p => p.Region == "" && !DrawNames.Catalogue.IsFar(p)).GroupBy(p => p.Group)
                .Select(m => m.All(p => hidden.Contains(p.Id)) ? new Cloth(m.Key, m.First().Material, "", "hidden") : By(Shader(m.First().Material), m.Key, m.First().Material))];
            return meshes.Length > 0 ? meshes : [new(slot, "", "", "only skin")];
        }
    }
    const string AsSkin = "drawn and counted as skin";
    public const string Doubled = "not told apart from another piece in the same place";
    /// <summary>Why a mesh of the clothes isn't among the pieces of solid cloth, or nothing if it is.</summary>
    public string Lacks(Cloth cloth) =>
        solid.Contains(cloth.Id) ? torn.Contains(cloth.Id) ? "partly " + Doubled : "" :
        cloth.Kind != "" && (cloth.Kind != AsSkin || skin.Contains(cloth.Id)) ? cloth.Kind :             // glass can lie on cloth, triangle for triangle
        shared.TryGetValue(cloth.Id, out bool there) && !sources!.HasOwn(cloth.Id) ? !there ? Doubled : torn.Contains(cloth.Id) ? "partly " + Doubled : "" : cloth.Otherwise;
    readonly int[][] of;
    readonly Vector3[]?[] bind;
    readonly SourceLookup? sources;
    readonly Dictionary<(int Draw, int Triangle), Place> places = [];

    /// <summary>The number of a triangle's piece, or -1 for a hidden one and for what is neither worn nor skin.</summary>
    public int At(int draw, int triangle) => of[draw].Length == 0 ? -1 : of[draw][triangle];

    public sealed record Place(string? Region, string Side);
    public readonly record struct Location(string? Region, string Side, int Pixels);

    static string ClothRegion(string bone)
    {
        if (!bone.StartsWith("j_sk_", StringComparison.Ordinal)) return MeshParts.RegionOf(bone);
        if (bone.EndsWith("_l", StringComparison.Ordinal)) return "skirt, left";
        if (bone.EndsWith("_r", StringComparison.Ordinal)) return "skirt, right";
        return "skirt";
    }

    /// <summary>Called for marked pixels after the patches are known. A single island may span both legs.</summary>
    public Place? PlaceAt(int draw, int triangle)
    {
        if (sources == null || bind[draw] is not { } p) return null;
        if (places.TryGetValue((draw, triangle), out var known)) return known;
        int i = 3 * triangle;
        var (a, b, c) = (p[i], p[i + 1], p[i + 2]);
        var votes = new Dictionary<string, int>();
        if (sources.Lookup(a, b, c) is { } face)
            foreach (var corner in face.Corners)
                foreach (var (bone, weight) in corner.Weights)
                {
                    string key = ClothRegion(bone);
                    votes[key] = votes.GetValueOrDefault(key) + weight;
                }
        string? region = votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key, StringComparer.Ordinal).FirstOrDefault().Key?.Replace('-', ' ');
        // Even a doubled or unmatched triangle has resting corners that tell us which side.
        double x = ((double)a.X + b.X + c.X) / 3;
        string side = x > .03 ? "left" : x < -.03 ? "right" : "middle";
        return places[(draw, triangle)] = region switch
        {
            null or "skin" => new(null, side),
            "skirt, left" => new("skirt", "left"),
            "skirt, right" => new("skirt", "right"),
            _ when region.StartsWith("left ", StringComparison.Ordinal) => new(region, "left"),
            _ when region.StartsWith("right ", StringComparison.Ordinal) => new(region, "right"),
            _ => new(region, side)
        };
    }

    public static Location[] CountPlaces(IEnumerable<Place?> pixels) =>
        MergePlaces(pixels.OfType<Place>().Select(p => new Location(p.Region, p.Side, 1)));

    public static Location[] MergePlaces(IEnumerable<Location> locations) =>
        [.. locations.AggregateBy(p => (p.Region, p.Side), 0, (n, p) => n + p.Pixels)
            .Select(g => new Location(g.Key.Region, g.Key.Side, g.Value))
            .OrderByDescending(p => p.Pixels).ThenBy(p => p.Region, StringComparer.Ordinal).ThenBy(p => p.Side, StringComparer.Ordinal)];

    public static string Label(string? region, string side) => string.IsNullOrEmpty(region) ? side :
        region.StartsWith(side + " ", StringComparison.Ordinal) ? region : $"{region}, {side}";

    public static string Describe(Location[] where) =>
        string.Join(", ", where.Take(3).Select(p => $"{Label(p.Region, p.Side)} {p.Pixels:N0}")) +
        (where.Length > 3 ? $", {where.Length - 3} more" : "");

    /// <summary>Whether two pieces have a common resting pose. Models that are made for different people have none.</summary>
    public bool Together(int a, int b, IReadOnlyDictionary<string, int>? race) =>
        a < 0 || b < 0 || race == null || !race.TryGetValue(parts[a].Slot, out int one) || !race.TryGetValue(parts[b].Slot, out int two) || one == two;
    public bool Together(in Pixel a, in Pixel b, IReadOnlyDictionary<string, int>? race) =>
        a.InverseW <= 0 || b.InverseW <= 0 || Together(At(a.Draw, a.Triangle), At(b.Draw, b.Triangle), race);

    public DrawnParts(Piece[] pieces, SourceLookup? sources)
    {
        this.sources = sources;
        bind = [.. pieces.Select(p => p.Bind)];
        of = new int[pieces.Length][];
        var numbers = new Dictionary<string, int>();
        int Number(int draw, string id, string slot, string material)
        {
            if (numbers.TryGetValue(id, out int known)) return known;
            parts.Add(new(id, slot, material, pieces[draw].Kind == Surface.Garment));
            return numbers[id] = parts.Count - 1;
        }
        int unnamed = 0;
        var placed = new Dictionary<MeshParts.Part[], bool>(new SameIslands());        // triangles that several meshes have, and whether any draw of cloth gives them to one
        for (int d = 0; d < pieces.Length; d++)
        {
            of[d] = [];
            if (pieces[d].Kind == Surface.Other || pieces[d].Bind is not { } p) continue;
            var own = of[d] = new int[p.Length / 3];
            if (pieces[d].Kind == Surface.Face) { Array.Fill(own, Number(d, "face", "", "")); continue; }
            var open = new List<int>();         // triangles that no single island claims
            for (int t = 0; t < own.Length; t++)
            {
                var (a, b, c) = (p[3 * t], p[3 * t + 1], p[3 * t + 2]);
                own[t] = -1;
                if (a == b || b == c || c == a) continue;
                if (sources?.PartOf(a, b, c) is { } part) own[t] = Number(d, part.Id, part.Id.Split('.')[0], part.Material);
                else if (sources?.Claims(a, b, c) is [var both]) own[t] = Number(d, both.Id, both.Id.Split('.')[0], both.Material);
                else open.Add(t);
            }
            if (open.Count == 0) continue;

            // They belong to the island that they touch. Those that touch none, or several, make up pieces of their own.
            var corners = new Dictionary<Vector3, int>();
            var parent = new List<int>();
            int Root(int v)
            {
                while (v != parent[v]) v = parent[v] = parent[parent[v]];
                return v;
            }
            // Triangles that are there twice say themselves what they belong to. Only those of the same islands are one piece: two sheets that share a lining aren't.
            var islands = new Dictionary<MeshParts.Part[], int>(new SameIslands());
            int Island(MeshParts.Part[] claims)
            {
                if (islands.TryGetValue(claims, out int known)) return known;
                islands[claims] = parent.Count;
                parent.Add(parent.Count);
                return parent.Count - 1;
            }
            int Corner(Vector3 v)
            {
                if (corners.TryGetValue(v, out int known)) return Root(known);
                corners[v] = parent.Count;
                parent.Add(parent.Count);
                return parent.Count - 1;
            }
            foreach (int t in open)
            {
                var claims = sources?.Claims(p[3 * t], p[3 * t + 1], p[3 * t + 2]) ?? [];
                if (claims.Length > 0) { Island(claims); continue; }        // where it is known, corners say nothing: a trim touches the cloth that it is sewn to
                parent[Corner(p[3 * t + 1])] = Corner(p[3 * t]);
                parent[Corner(p[3 * t + 2])] = Corner(p[3 * t]);
            }
            var touched = new Dictionary<int, int>();       // -1 for several
            for (int t = 0; t < own.Length; t++)
                if (own[t] >= 0)
                    for (int i = 3 * t; i < 3 * t + 3; i++)
                        if (corners.TryGetValue(p[i], out int corner) && Root(corner) is var root)
                            touched[root] = touched.TryGetValue(root, out int other) && other != own[t] ? -1 : own[t];
            // An island that has other triangles here gives them its name, if it is the only one of theirs that has.
            var named = own.Where(n => n >= 0).ToHashSet();
            foreach (var (claims, node) in islands)
                if (claims.Where(c => numbers.TryGetValue(c.Id, out int n) && named.Contains(n)).ToArray() is [var only]) touched[node] = numbers[only.Id];
            var made = new Dictionary<int, int>();
            foreach (int t in open)
            {
                int root = sources?.Claims(p[3 * t], p[3 * t + 1], p[3 * t + 2]) is { Length: > 0 } claims ? Island(claims) : Corner(p[3 * t]);
                if (touched.GetValueOrDefault(root, -1) is >= 0 and var island) { own[t] = island; continue; }
                if (!made.TryGetValue(root, out int number))
                {
                    string slot = sources?.SlotOf(p[3 * t], p[3 * t + 1], p[3 * t + 2]) ?? "";
                    // What is in none of the models that are worn belongs to the head, such as a flower in the hair.
                    if (sources != null && slot == "") { made[root] = -1; continue; }
                    var mesh = sources?.MeshOf(p[3 * t], p[3 * t + 1], p[3 * t + 2]);
                    made[root] = number = Number(d, slot == "" ? $"draw {d}, piece {++unnamed}" : $"{mesh?.Id ?? $"{slot} in draw {d}"}, doubled piece {++unnamed}", slot, mesh?.Material ?? "");
                }
                own[t] = number;
            }
            foreach (var (claims, node) in islands)
                if (pieces[d].Kind == Surface.Garment) placed[claims] = placed.GetValueOrDefault(claims) || touched.GetValueOrDefault(node, -1) >= 0 || made.GetValueOrDefault(node, -1) >= 0;
                else skin.UnionWith(claims.Select(c => c.Group));
        }
        foreach (var (claims, there) in placed)
            foreach (var claim in claims)
            {
                shared[claim.Group] = shared.GetValueOrDefault(claim.Group) || there;
                if (!there) torn.Add(claim.Group);
            }
        solid = [.. parts.Where(p => p.Garment && p.Slot != "").Select(p => p.Layer)];
        skin.UnionWith(parts.Where(p => !p.Garment && p.Slot != "").Select(p => p.Layer));
        foreach (var part in parts) layers.TryAdd(part.Layer, layers.Count);
        Layers = [.. parts.Select(p => layers[p.Layer])];
    }

    /// <summary>The lookup adds one island after the other, so the same islands always come in the same order.</summary>
    sealed class SameIslands : IEqualityComparer<MeshParts.Part[]>
    {
        public bool Equals(MeshParts.Part[]? a, MeshParts.Part[]? b) => a.AsSpan().SequenceEqual(b);
        public int GetHashCode(MeshParts.Part[] claims)
        {
            var hash = new HashCode();
            foreach (var part in claims) hash.Add(part.Id);
            return hash.ToHashCode();
        }
    }
}
