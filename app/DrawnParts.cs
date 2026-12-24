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
        string Cloth => Material == "" ? "" : $" ({Short().Replace(Material, "$1")})";
    }
    [GeneratedRegex(@"^/?mt_(?:c\d{4}[a-z]\d{4}_(?:(?:met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)_)?)?(.+)\.mtrl$")]
    private static partial Regex Short();

    public IReadOnlyList<Part> Parts => parts;
    readonly List<Part> parts = [];
    /// <summary>For each piece, a number for its mesh, below the number of pieces.</summary>
    public int[] Layers { get; }
    readonly Dictionary<string, int> layers = [];
    public int LayerOf(string layer) => layers[layer];
    readonly int[][] of;

    /// <summary>The number of a triangle's piece, or -1 for a hidden one and for what is neither worn nor skin.</summary>
    public int At(int draw, int triangle) => of[draw].Length == 0 ? -1 : of[draw][triangle];

    /// <summary>Whether two pieces have a common resting pose. Models that are made for different people have none.</summary>
    public bool Together(int a, int b, IReadOnlyDictionary<string, int>? race) =>
        a < 0 || b < 0 || race == null || !race.TryGetValue(parts[a].Slot, out int one) || !race.TryGetValue(parts[b].Slot, out int two) || one == two;
    public bool Together(in Pixel a, in Pixel b, IReadOnlyDictionary<string, int>? race) =>
        a.InverseW <= 0 || b.InverseW <= 0 || Together(At(a.Draw, a.Triangle), At(b.Draw, b.Triangle), race);

    public DrawnParts(Piece[] pieces, SourceLookup? sources)
    {
        of = new int[pieces.Length][];
        var numbers = new Dictionary<string, int>();
        int Number(int draw, string id, string slot, string material)
        {
            if (numbers.TryGetValue(id, out int known)) return known;
            parts.Add(new(id, slot, material, pieces[draw].Kind == Surface.Garment));
            return numbers[id] = parts.Count - 1;
        }
        int unnamed = 0;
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
        }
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
