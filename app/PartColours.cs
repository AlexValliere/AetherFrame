namespace AetherFrame;

/// <summary>Each outfit mesh has one tint across its islands. Shading changes its brightness only.</summary>
internal static class PartColours
{
    // Computed once. By CIEDE2000, also with one of the two in shade, the first 24 lie 14.6 apart from each other
    // and from her own tints, and the first 64 lie 9.8 apart. The rest lie 7 apart, and 9.8 from hers.
    static readonly int[] Tiers = [24, 64, 128];
    static readonly uint[] Tints =
    [
        0xFFFF0C, 0x9C18C0, 0x486C00, 0x0C6C48, 0xA8FFFF, 0x786000, 0x1860A8, 0x90FF00, 0xB42478, 0xFCE4D8, 0xF0FFF0, 0x3C3CFF,
        0x9CA848, 0xF0B400, 0xFF6024, 0x785484, 0x18B454, 0x0CCCFF, 0xFFE4FC, 0xC00018, 0x6CA8FF, 0x009C9C, 0xC0FFB4, 0x905424,
        0xFFFCFF, 0xC0CCFF, 0x904848, 0x0C6078, 0x60A800, 0xCCB454, 0xFFC0E4, 0xA81848, 0xE460FC, 0xE4FC84, 0xF060A8, 0x606C54,
        0x789C90, 0x9C849C, 0xD8E4B4, 0xFF6C60, 0x546078, 0x0CA884, 0xA89078, 0xC0FFE4, 0xFF0CCC, 0xC07890, 0x785460, 0xFC8400,
        0x54FFA8, 0x9C3000, 0x78A878, 0x60489C, 0x846054, 0xD8B4FF, 0x6C6C30, 0x6C6048, 0x60909C, 0xA8E4FC, 0x6C78FC, 0x0C6060,
        0xFFCCA8, 0xB4843C, 0x8484C0, 0x9C9C78, 0x90FF84, 0x6C7878, 0x3C5454, 0x0C54D8, 0x00E4FF, 0x9C9C90, 0x009CFC, 0x9C84B4,
        0x6078C0, 0x18F0F0, 0x3C4884, 0x90B400, 0xB46048, 0x6000C0, 0x30F030, 0xA87854, 0xFFD8D8, 0x84849C, 0xCCFC00, 0xB49C9C,
        0xA8E46C, 0x903CFF, 0xF0CCFF, 0x786C6C, 0x9C8454, 0xFC8460, 0xFC9C00, 0x006C24, 0x544854, 0x609C48, 0x78C0F0, 0xB4A8B4,
        0x604830, 0xFF3C3C, 0x489084, 0x0090C0, 0xFFFCF0, 0xFFE40C, 0x009CB4, 0x9CB4FF, 0xA85490, 0xB40030, 0x9C48A8, 0xE418FF,
        0xFF0084, 0xFF1800, 0x009C00, 0x843024, 0x545478, 0x849C60, 0xF0B4C0, 0x6C306C, 0x486C3C, 0x9CB4B4, 0x6C6C60, 0xD8FFFF,
        0x484848, 0xFFC060, 0x845400, 0x783C54, 0xB4A800, 0x547860, 0x60849C, 0xA80090
    ];
    internal static IEnumerable<uint> Palette => Tints.Concat(Darker());

    // No outfit has asked for this many yet. Dark colours can still repeat a neighbour, but none looks like her.
    static IEnumerable<uint> Darker()
    {
        for (uint c = 0x9E3779; ; c = (c + 0x9E3779) & 0xFFFFFF)
            if (Math.Max(c >> 16, Math.Max((c >> 8) & 255, c & 255)) is >= 72 and <= 112 && !Tints.Contains(c)) yield return c;
    }

    internal static readonly Dictionary<string, uint> Hers = new()
    {
        ["skin"] = 0xFFAB69, ["shorts"] = 0xAD79FF, ["underwear"] = 0xE78BDF, ["tail"] = 0x22F5CC, ["hair"] = 0xF65674,
        ["face"] = 0xFFE9B0, ["ears"] = 0xE49C90, ["unknown"] = 0xB0BECF
    };
    static string Group(string name) => name switch
    {
        "hair ornament" => "hair",
        "irises" or "brows and lashes" => "face",
        _ => Hers.ContainsKey(name) ? name : "unknown"
    };

    internal sealed class Sample(string id, uint colour, string? material)
    {
        public string Id => id;
        public string? Material => material;
        public uint Colour => colour;
        public int Pixels { get; private set; }
        public List<int> Draws { get; } = [];
        public string Label => material == null ? id : $"{id}  ({DrawnParts.MaterialName(material)})";
        // What this part has in the picture, from its darkest to its brightest twentieth, fills the whole shade.
        // In black cloth the folds are hardly darker than the rest, and show only this way.
        readonly int[] bright = new int[256];
        int high = -1, room;
        static uint Bright(uint pixel) => (((pixel >> 16) & 255) * 3 + ((pixel >> 8) & 255) * 6 + (pixel & 255)) / 10;
        public void Count(uint pixel)
        {
            ++Pixels;
            ++bright[Bright(pixel)];
        }
        public uint Paint(uint pixel)
        {
            if (high < 0)
            {
                int At(int rank) { int i = 0; for (int n = bright[0]; n <= rank; n += bright[++i]) ; return i; }
                high = At(Pixels - 1 - Pixels / 20);
                room = Math.Max(high - At(Pixels / 20), 16);
            }
            uint light = 255 - Shade * (uint)Math.Clamp(high - (int)Bright(pixel), 0, room) / (uint)room;
            uint Channel(int shift) => ((colour >> shift) & 255) * light / 255;
            return Channel(16) << 16 | Channel(8) << 8 | Channel(0);
        }
    }
    /// <summary>Enough to show a fold, and too little to look like another part.</summary>
    internal const uint Shade = 40;

    // The colours that were handed out, for the whole run: with other options, in another view and in the earlier version a
    // mesh stays as it was. The packages of other jobs don't take them, however long the list is.
    sealed record Outfit(HashSet<string> Packages, Dictionary<string, uint> Colours);
    static readonly List<Outfit> given = [];
    static Outfit worn = new([], []);
    /// <summary>As in a run of its own, for the tests.</summary>
    internal static void Forget()
    {
        given.Clear();
        worn = new([], []);
    }

    /// <summary>What the next pictures show, both versions of --before together.</summary>
    public static void Begin(IEnumerable<string> packages)
    {
        var all = packages.DefaultIfEmpty("").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = given.Where(o => o.Packages.Overlaps(all)).ToArray();
        given.RemoveAll(before.Contains);
        worn = before.Length > 0 ? before[0] : new(new(StringComparer.OrdinalIgnoreCase), []);
        given.Add(worn);
        worn.Packages.UnionWith(all.Concat(before.SelectMany(o => o.Packages)).ToArray());
        // Two outfits that were apart until now. The first keeps its colours, and the other one those that are still free.
        foreach (var (key, colour) in before.Skip(1).SelectMany(o => o.Colours))
            if (!worn.Colours.ContainsValue(colour)) worn.Colours.TryAdd(key, colour);
    }

    static Dictionary<string, uint> Assign(string[] keys)
    {
        var colours = worn.Colours;
        var used = colours.Values.ToHashSet();
        foreach (string key in keys.Where(k => !colours.ContainsKey(k)).OrderBy(k => Hash(k)).ThenBy(k => k, StringComparer.Ordinal))
            colours[key] = Choices(key).First(used.Add);
        return colours;
    }

    // Each mesh has an order of its own for the colours, the clearest first. One mesh more or less then moves few others in
    // another run, where a list by number moved them all.
    static IEnumerable<uint> Choices(string key) => Tiers.Zip(Tiers.Prepend(0), (end, start) => Tints[start..end])
        .SelectMany(tier => tier.OrderBy(c => Hash($"{key} {c}"))).Concat(Darker());

    // string.GetHashCode changes with each run.
    static uint Hash(string text)
    {
        uint h = 2166136261;
        foreach (char c in text) h = (h ^ c) * 16777619;
        h = (h ^ h >> 16) * 0x85EBCA6B;
        h = (h ^ h >> 13) * 0xC2B2AE35;
        return h ^ h >> 16;
    }

    public static Sample[] Paint(uint[] pixels, FitMap.Pixel[] seen, DrawNames names)
    {
        // Neither the number of a mesh nor its place in the list survives another option.
        string?[] keys = [.. Enumerable.Range(0, names.Count).Select(i => !names[i].Made ? null :
            names[i].Mesh is { } mesh ? names.Keys[mesh] : $"outfit {DrawnParts.MaterialName(names[i].Material ?? "")}")];
        string[] all = [.. names.Keys.Values.Concat(keys.OfType<string>()).Distinct()];
        // Colours don't depend on the view, unless there are more meshes than clear colours. Then the unseen ones wait.
        if (all.Length > Tiers[1])
            all = [.. seen.Where(p => p.InverseW > 0).Select(p => p.Draw).Distinct().Select(d => keys[d]).OfType<string>().Distinct()];
        var colours = Assign(all);
        var groups = new Dictionary<string, Sample>();
        var byDraw = new Sample?[names.Count];
        for (int i = 0; i < byDraw.Length; ++i)
        {
            string id = keys[i] ?? Group(names[i].Name);
            if (!groups.TryGetValue(id, out var group))
            {
                if (keys[i] == null) group = new(id, Hers[id], null);
                else if (colours.TryGetValue(id, out uint colour)) group = new(names[i].Mesh ?? "outfit", colour, names[i].Material);
                else continue;
                groups[id] = group;
            }
            byDraw[i] = group;
            group.Draws.Add(i);
        }
        for (int i = 0; i < seen.Length; ++i)
        {
            ref readonly var pixel = ref seen[i];
            if (pixel.InverseW > 0) byDraw[pixel.Draw]!.Count(pixels[i]);
        }
        for (int i = 0; i < seen.Length; ++i)
            if (seen[i].InverseW > 0) pixels[i] = byDraw[seen[i].Draw]!.Paint(pixels[i]);
        return [.. groups.Values.Where(g => g.Pixels > 0).OrderByDescending(g => g.Pixels)];
    }

    /// <summary>The corner where a box covers the least of her, and how many pixels of each part are under it there.</summary>
    public static (int X, int Y, Dictionary<Sample, int> Under) Corner(FitMap.Pixel[] seen, int width, int height, int w, int h, int margin, Sample[] legend)
    {
        var parts = legend.SelectMany(s => s.Draws.Select(d => (d, s))).ToDictionary();
        int right = width - w - margin, low = height - h - margin;
        (int X, int Y)[] corners = [(margin, low), (right, low), (margin, margin), (right, margin)];
        return corners.Select(at =>
        {
            var under = new Dictionary<Sample, int>();
            for (int y = at.Y; y < at.Y + h; ++y)
                for (int x = at.X; x < at.X + w; ++x)
                    if (seen[y * width + x] is { InverseW: > 0 } pixel)
                        under[parts[pixel.Draw]] = under.GetValueOrDefault(parts[pixel.Draw]) + 1;
            return (at.X, at.Y, Under: under);
        }).MinBy(c => c.Under.Values.Sum());
    }
}
