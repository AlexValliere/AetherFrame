using System.IO;
using System.Text.Json;

namespace AetherFrame;

/// <summary>Compare the same picture in two versions. Mesh and piece numbers can change between builds.</summary>
internal static class ClothReport
{
    public sealed record Totals(int? OtherClothPixels, int? OneClothPixels);
    public sealed record Shot(string Picture, bool Before, Totals Totals, string Incomplete, IReadOnlyList<ClothMap.Layer> Layers)
    {
        public string[] SeeThroughOrHidden { get; init; } = [];
        public string[] NotInPicture { get; init; } = [];
        public (string, string)[] Apart { get; init; } = [];
        public IReadOnlySet<string>? Equipped { get; init; }
        /// <summary>The meshes of solid cloth with their materials.</summary>
        public IReadOnlyDictionary<string, string> Garments { get; init; } = new Dictionary<string, string>();
    }
    sealed record Key(string InnerSlot, string InnerMaterial, string OuterSlot, string OuterMaterial,
        bool SameCloth, string? Region, string Side);
    sealed record Line(Key Key, int? Before, int? After, string? NotCompared, string Pair)
    {
        public int Difference => Before.HasValue && After.HasValue ? Math.Abs(After.Value - Before.Value) : 0;
        public bool Changed => Difference > 20 && Difference > Math.Max(Before ?? 0, After ?? 0) / 4.0;
    }
    sealed record Comparison(string Picture, string? NotCompared, string? OneClothNotCompared, Totals Before, Totals After, Line[] Lines);

    static Dictionary<Key, int> Count(Shot shot)
    {
        var counts = new Dictionary<Key, int>();
        foreach (var layer in shot.Layers)
        {
            var inner = layer.Deepest.Inner;
            var outer = layer.Deepest.Outer;
            string one = DrawnParts.MaterialName(inner.Material), two = DrawnParts.MaterialName(outer.Material);
            // Without a source lookup the crossing still contributes its pixels, with no body location.
            DrawnParts.Location[] places = layer.Where.Length > 0 ? layer.Where : [new(null, "", layer.Pixels)];
            foreach (var place in places)
            {
                var key = new Key(inner.Slot, one, outer.Slot, two, layer.Own, place.Region, place.Side);
                counts[key] = counts.GetValueOrDefault(key) + place.Pixels;
            }
        }
        return counts;
    }

    // A close view may leave the same slots out on both sides. A hidden slot was never checked,
    // and a pair made for different people says nothing about other pairs in either slot.
    sealed record Exclusion(string Slot, string? Other, bool Before, string? Material = null, string Count = "")
    {
        public bool Includes(Key key) => Material != null ? (key.InnerSlot, key.InnerMaterial) == (Slot, Material) || (key.OuterSlot, key.OuterMaterial) == (Slot, Material) :
            Other == null ? key.InnerSlot == Slot || key.OuterSlot == Slot :
            (key.InnerSlot, key.OuterSlot) == (Slot, Other) || (key.OuterSlot, key.InnerSlot) == (Slot, Other);
        public string Reason => Material != null ? $"{Count}{Material} ({Slot}) isn't there or can't be checked {(Before ? "before" : "after")}" :
            $"{Sight.Said([Slot])}{(Other == null ? "" : " and " + Sight.Said([Other]))} not checked {(Before ? "before" : "after")}";
    }

    static IEnumerable<Exclusion> Excluded(Shot shot, Shot other)
    {
        foreach (string slot in shot.SeeThroughOrHidden.Union(shot.NotInPicture.Except(other.NotInPicture)))
            yield return new(slot, null, shot.Before);
        foreach (var (a, b) in shot.Apart) yield return new(a, b, shot.Before);
    }

    // A mesh that is see-through, hidden or gone in the later version. Its crossings end with it, and nobody repaired them.
    // A mesh that only the later version has can bring new ones, which count.
    // Where the slot has other cloth instead, somebody made it anew, and the numbers say what came of it. PictureFindings has the same rule.
    static IEnumerable<Exclusion> Lacking(Shot shot, Shot other)
    {
        static Dictionary<(string Slot, string Material), int> Cloth(Shot shot) =>
            shot.Garments.GroupBy(g => (g.Key.Split('.')[0], g.Value)).ToDictionary(g => g.Key, g => g.Count());
        static (string Slot, string Material, int Left, int Of)[] Only(Dictionary<(string Slot, string Material), int> one, Dictionary<(string Slot, string Material), int> two) =>
            [.. one.Where(g => two.GetValueOrDefault(g.Key) < g.Value && two.Keys.Any(k => k.Slot == g.Key.Slot))
                .Select(g => (g.Key.Slot, g.Key.Material, g.Value - two.GetValueOrDefault(g.Key), g.Value)).Order()];
        var (mine, theirs) = (Cloth(shot), Cloth(other));
        var anew = Only(mine, theirs).Select(g => g.Slot).ToHashSet();
        foreach (var (slot, material, left, of) in Only(theirs, mine))
            if (!anew.Contains(slot)) yield return new(slot, null, shot.Before, material, left < of ? $"{left} of {of} parts in " : "");
    }

    static Comparison Compare(Shot before, Shot after)
    {
        static string? Reasons(IEnumerable<Exclusion> exclusions) =>
            string.Join("; ", exclusions.Select(e => e.Reason)) is { Length: > 0 } text ? text : null;
        if (before.Incomplete != "" || after.Incomplete != "")
        {
            string why = string.Join("; ", new[] { before, after }.Where(s => s.Incomplete != "")
                .Select(s => $"{s.Incomplete} {(s.Before ? "before" : "after")}"));
            return new(before.Picture, why, why, before.Totals, after.Totals, []);
        }
        var was = Count(before);
        var now = Count(after);
        Key[] keys = [.. was.Keys.Union(now.Keys)];
        // A crossing that is still there was measured, whatever became of the mesh. One without a crossing leaves the totals as they are.
        bool Applies(Exclusion exclusion, Key key) => exclusion.Includes(key) && (exclusion.Material == null || !now.ContainsKey(key));
        var excluded = Excluded(before, after).Concat(Excluded(after, before))
            .Concat(Lacking(after, before).Where(e => keys.Any(k => Applies(e, k)))).ToArray();
        var lines = keys.Select(key =>
        {
            var skipped = excluded.Where(e => Applies(e, key)).ToArray();
            return new Line(key, skipped.Any(e => e.Before) ? null : was.GetValueOrDefault(key),
                skipped.Any(e => !e.Before) ? null : now.GetValueOrDefault(key), Reasons(skipped),
                Pair(key, (now.ContainsKey(key) ? after : before).Equipped));
        }).OrderByDescending(l => l.Difference);
        return new(before.Picture, Reasons(excluded), Reasons(excluded.Where(e => e.Other == null && (e.Material == null || keys.Any(k => k.SameCloth && Applies(e, k))))), before.Totals, after.Totals, [.. lines]);
    }

    static string Pair(Key key, IReadOnlySet<string>? equipped)
    {
        string Name(string slot, string material, bool showSlot) => DrawnParts.Stock(slot, equipped) ??
            (showSlot ? slot + " " : "") + (material == "" ? "unknown material" : material);
        string one = Name(key.InnerSlot, key.InnerMaterial, true);
        string two = key.SameCloth && key.InnerMaterial == key.OuterMaterial ? "itself" :
            Name(key.OuterSlot, key.OuterMaterial, key.InnerSlot != key.OuterSlot);
        string where = key.Side == "" ? "" : ", " + DrawnParts.Label(key.Region, key.Side);
        return $"{one} through {two}{where}";
    }

    static string Change(int? before, int? after, string? reason) => reason != null ? "not compared: " + reason : (before, after) switch
    {
        (0, 0) => "none -> none",
        (null, _) or (_, null) => "not measured",
        _ => $"{before:N0} -> {after:N0} px"
    };

    public static void Write(string folder, List<Shot> shots, bool frames, Action<string> print)
    {
        var pictures = shots.GroupBy(s => s.Picture).Select(g => Compare(g.Last(s => s.Before), g.Last(s => !s.Before))).ToArray();
        static string Name(string picture) => picture.EndsWith(", Cloth", StringComparison.Ordinal) ? picture[..^7] : picture;
        static string Detail(Line line) => $"{line.Pair}   {Change(line.Before, line.After, line.NotCompared)}";
        print("Cloth, before and after");
        foreach (var picture in pictures)
        {
            print($"   {Name(picture.Picture)}   other cloth {Change(picture.Before.OtherClothPixels, picture.After.OtherClothPixels, picture.NotCompared)}" +
                $"   ·   within one cloth {Change(picture.Before.OneClothPixels, picture.After.OneClothPixels, picture.OneClothNotCompared)}");
            foreach (var line in picture.Lines)
                if (line.NotCompared != null || !frames && line.Changed) print($"      {Detail(line)}");
        }
        if (frames)
        {
            // Rank across the whole range, keeping a place for a small strap among large folds.
            var changed = pictures.SelectMany(p => p.Lines.Where(l => l.Changed).Select(l => (p.Picture, Line: l)))
                .OrderByDescending(c => c.Line.Difference).ToArray();
            int more = changed.Length;
            foreach (var (picture, line) in changed.Where(c => !c.Line.Key.SameCloth).Take(8)
                .Concat(changed.Where(c => c.Line.Key.SameCloth).Take(3)))
            {
                print($"      {Name(picture)}   {Detail(line)}");
                more--;
            }
            if (more > 0) print($"      and {more} more changes, in cloth.json");
        }
        string path = Path.Combine(folder, "cloth.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            Pictures = pictures.Select(p => new
            {
                p.Picture, Compared = p.NotCompared == null, p.NotCompared, p.OneClothNotCompared, p.Before, p.After,
                Lines = p.Lines.Select(l => new
                {
                    l.Key.InnerSlot, l.Key.InnerMaterial, l.Key.OuterSlot, l.Key.OuterMaterial, l.Key.SameCloth,
                    l.Key.Region, l.Key.Side, l.Before, l.After, l.Changed, Compared = l.NotCompared == null, l.NotCompared
                })
            })
        }, new JsonSerializerOptions { WriteIndented = true }));
        print(path);
    }
}
