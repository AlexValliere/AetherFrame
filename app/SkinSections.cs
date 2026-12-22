using System.Numerics;

namespace AetherFrame;

/// <summary>Bind-pose corners survive draw reordering, splits, hidden sections and motion.</summary>
internal sealed class SkinSections
{
    readonly record struct Key(Vector3 A, Vector3 B, Vector3 C);
    readonly Dictionary<Key, string> regions = [];

    static Key Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        static bool After(Vector3 p, Vector3 q) =>
            p.X > q.X || p.X == q.X && (p.Y > q.Y || p.Y == q.Y && p.Z > q.Z);
        if (After(a, b)) (a, b) = (b, a);
        if (After(b, c)) (b, c) = (c, b);
        if (After(a, b)) (a, b) = (b, a);
        return new(a, b, c);
    }

    public void Add(Vector3 a, Vector3 b, Vector3 c, string region)
    {
        var key = Triangle(a, b, c);
        if (region == "skin" || (regions.TryGetValue(key, out string? previous) && previous != region))
            region = "unknown";
        regions[key] = region;
    }

    public string Lookup(Vector3 a, Vector3 b, Vector3 c) => regions.GetValueOrDefault(Triangle(a, b, c), "unknown");

    public static readonly (string Key, string Label, uint Colour)[] Legend =
    [
        ("torso", "Torso", 0x22D3CD), ("upper-arm", "Upper arm", 0xFF9953), ("forearm", "Forearm", 0xFFDB53),
        ("hand", "Hand", 0xF277BF), ("leg", "Leg", 0x66A8FF), ("foot", "Foot", 0xB594FB),
        ("neck", "Neck", 0xB5EF65), ("face", "Face", 0xE2B798), ("unknown", "Unmatched", 0xD4D8DC)
    ];

    public static uint Colour(string region)
    {
        string key = region.StartsWith("left-") ? region[5..] : region.StartsWith("right-") ? region[6..] : region;
        foreach (var item in Legend) if (key == item.Key) return item.Colour;
        return Legend[^1].Colour;
    }
}
