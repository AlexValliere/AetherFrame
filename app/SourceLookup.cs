using System.Numerics;

namespace AetherFrame;

/// <summary>Exact bind-space correspondence between submitted triangles and equipment MDLs.
/// Coordinates stay in metres. Only the three positions identify a triangle across reordered
/// draws, so coincident candidates must remain ambiguous, even on the same material.</summary>
internal sealed class SourceLookup
{
    public readonly record struct Weight(string Bone, int Packed);
    public sealed record Corner(int Vertex, Weight[] Weights);
    public sealed record Face(string Slot, string PartId, string Material, string Region,
        int Lod, int Mesh, int Triangle, Corner[] Corners);

    internal sealed record Source(string Slot, int Lod, int Mesh, MeshParts.Part Part);
    readonly record struct Entry(Source? Source, int Triangle, Corner A, Corner B, Corner C, string? Slot, string? Mesh, string? Material, MeshParts.Part[]? Claims = null);
    readonly record struct Key(Vector3 A, Vector3 B, Vector3 C);
    readonly Dictionary<Key, Entry> faces = [];
    HashSet<string>? own;
    public string[] MissingSlots { get; private set; } = [];
    internal void Missing(string slot) => MissingSlots = [.. MissingSlots, slot];

    static Key Ordered(Vector3 a, Vector3 b, Vector3 c)
    {
        static bool After(Vector3 p, Vector3 q) =>
            p.X > q.X || p.X == q.X && (p.Y > q.Y || p.Y == q.Y && p.Z > q.Z);
        if (After(a, b)) (a, b) = (b, a);
        if (After(b, c)) (b, c) = (c, b);
        if (After(a, b)) (a, b) = (b, a);
        return new(a, b, c);
    }

    internal void Add(Source source, int triangle, Vector3 a, Vector3 b, Vector3 c,
        Corner first, Corner second, Corner third)
    {
        own = null;
        var key = Ordered(a, b, c);
        Corner At(Vector3 p) => p == a ? first : p == b ? second : third;
        string mesh = source.Part.Id[..Math.Max(0, source.Part.Id.LastIndexOf('.'))];
        if (a == b || b == c || c == a ||
            !faces.TryAdd(key, new(source, triangle, At(key.A), At(key.B), At(key.C), source.Slot, mesh, source.Part.Material)))
        {
            var other = faces.GetValueOrDefault(key);
            faces[key] = new() { Slot = other.Slot == source.Slot ? source.Slot : null, Mesh = other.Mesh == mesh ? mesh : null, Material = other.Mesh == mesh ? other.Material : null,
                Claims = [.. (other.Claims ?? (other.Source is { } o ? [o.Part] : [])).Append(source.Part).Distinct()] };
        }
    }

    public bool IsAmbiguous(Vector3 a, Vector3 b, Vector3 c) =>
        faces.TryGetValue(Ordered(a, b, c), out var entry) && entry.Source == null;

    /// <summary>The slot of a triangle. Cloth with a back of its own has each triangle twice, and both are in the same slot.</summary>
    public string? SlotOf(Vector3 a, Vector3 b, Vector3 c) => faces.GetValueOrDefault(Ordered(a, b, c)).Slot;

    /// <summary>The mesh of a triangle, as in top.2, and its material. Of one that is there twice, if both are in the same mesh.</summary>
    public (string Id, string Material)? MeshOf(Vector3 a, Vector3 b, Vector3 c) =>
        faces.GetValueOrDefault(Ordered(a, b, c)) is { Mesh: { } mesh, Material: var material } ? (mesh, material ?? "") : null;

    /// <summary>The islands that a triangle is in, if it is there more than once.</summary>
    public MeshParts.Part[] Claims(Vector3 a, Vector3 b, Vector3 c) => faces.GetValueOrDefault(Ordered(a, b, c)).Claims ?? [];

    // Per-triangle scans need only the stable island ID. No per-query allocations.
    public string? PartId(Vector3 a, Vector3 b, Vector3 c) =>
        PartOf(a, b, c)?.Id;

    /// <summary>Whether at least one triangle is in this mesh and in no other.</summary>
    public bool HasOwn(string mesh) => (own ??= [.. faces.Values.Select(f => f.Mesh).OfType<string>()]).Contains(mesh);

    /// <summary>Whether at least one triangle of this part can be told apart.</summary>
    public bool Knows(MeshParts.Part part) => faces.Values.Any(f => f.Source?.Part == part);

    public MeshParts.Part? PartOf(Vector3 a, Vector3 b, Vector3 c) =>
        faces.GetValueOrDefault(Ordered(a, b, c)).Source?.Part;

    /// <summary>A unique match, or all the islands sharing it. A draw can disambiguate the mesh by its other triangles.</summary>
    internal (MeshParts.Part? One, MeshParts.Part[]? Many) Candidates(Vector3 a, Vector3 b, Vector3 c)
    {
        var entry = faces.GetValueOrDefault(Ordered(a, b, c));
        return (entry.Source?.Part, entry.Claims);
    }

    public Face? Lookup(Vector3 a, Vector3 b, Vector3 c)
    {
        var key = Ordered(a, b, c);
        if (!faces.TryGetValue(key, out var entry) || entry.Source is not { } s) return null;
        // Barycentric coefficients refer to the submitted order, not MDL index order.
        Corner At(Vector3 p) => p == key.A ? entry.A : p == key.B ? entry.B : entry.C;
        return new(s.Slot, s.Part.Id, s.Part.Material, s.Part.Region, s.Lod, s.Mesh,
            entry.Triangle, [At(a), At(b), At(c)]);
    }
}
