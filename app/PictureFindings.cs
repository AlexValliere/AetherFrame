using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>What the checks measured in two pictures of the same view, from the JSON files beside them.
/// Their own pixels hold a painted caption, which changes with every number in it.</summary>
internal sealed partial class PictureFindings
{
    internal const string Changed = "Changed", Partly = "Partly compared", Near = "Nearly the same", Equal = "Equal", Unknown = "Not compared",
        Unreadable = "Unreadable", OtherSize = "Different size";

    // What two runs of the same files differ by, with some room. Measured on 100 pairs of equal pictures of
    // three outfits in six moments, before the last digits of a pose were the same in every run:
    // skin 7 of 936 px, the tail 14 of 2,332, hair 18 of 404, crossings 78 of 1,388 in all and 38 of 49 for one pair of materials,
    // backs 51 of 115 for one material, openings 2 in the picture and none from all round, or 9 of 1,549 at rest.
    // A fold turns by a hair between two runs, and a row of pixels beside it changes sides. In 150 pairs the largest sums differed by no more than the small ones:
    // 100 of 27,049 px of cloth, 49 of 12,504 of backs. So a share of a large sum has an end, or it would hide a new fault.
    // The deepest place of one fault moved by 1.2 mm.
    const double Share = .04, Most = 30, Folds = 60, FoldShare = .1, MostFolds = 150, Deep = 2;
    static readonly (string Check, string Text)[] Limits =
    [
        ("Clipping", "skin by more than 10 px or the tail by more than 12 px, and by more than 4% of the larger number. Skin, tail or hair by more than 30 px always. The depth of one fault of the skin: more than 2 mm, where both sides have a place of more than 5 px"),
        ("Cloth", "more than 60 px and 10%, or more than 150 px. The deepest cloth never counts, because a few pixels can move it by some mm"),
        ("Backs", "more than 60 px and 10%, or more than 150 px"),
        ("Gaps", "more than 10 px and 4%, or more than 30 px. From all round the same in mm². Openings that are there at rest too: more than 25 px or mm² and 10%, or more than 150, and from all round the largest side of each place counts. One under 25 mm² that was seen from one side only doesn't count, nor one that is there at rest on one side of the comparison only"),
        ("Clearance", "the measured cloth, or what stands off by more than 10 mm, by more than 100 px and 1%. The mean: more than 0.1 mm"),
        ("Sections", "a part of the body by more than 60 px and 4%"),
        ("Layers", "the distance by more than 0.05 mm, or the contact pairs by more than 5 and 4%"),
        ("Bend", "more than 1°")
    ];
    /// <summary>The rule, and the limits of these checks.</summary>
    internal static string[] Usual(IEnumerable<string> checks) =>
        [.. checks.Distinct().ToArray() is var used && Limits.Where(l => used.Contains(l.Check)).ToArray() is { Length: > 0 } limits
            ? limits.Select(l => $"{l.Check}: {l.Text}.").Prepend("Two runs of the same files differ a little as well. A finding has changed when it differs by more than this, in all or in one fault. " +
                "One fault is the skin of one part of the body through one slot, tail or hair through one material, one material through another on one part of the body, two layers of one slot in the same place, or the openings on one part of the body. Pixels are for 1024 × 1280.") : []];

    /// <summary>All pixels of one fault, such as the skin of one part of the body through one slot, on both sides.</summary>
    /// <param name="Change">New, Gone, Grew, Shrank, Deeper, Shallower or Not compared.</param>
    /// <param name="Unit">Pixels, or square millimetres for what was found from all round.</param>
    /// <param name="Earlier">Null where that side couldn't look. What can't be compared has both if the other side shows something at that place.</param>
    /// <param name="X">The largest place of it, on the side with more.</param>
    internal sealed record Fault(string Change, string What, string Unit, int? Earlier, int? Current, int? X, int? Y)
    {
        /// <summary>By more than two runs of the same files differ.</summary>
        public bool Counts { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; init; }
        /// <summary>The deepest place of it, where that changed by more than two runs differ.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? EarlierMm { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? CurrentMm { get; init; }
        [JsonIgnore] public int Size => Math.Max(Earlier ?? 0, Current ?? 0);
        [JsonIgnore] public int Delta => Math.Abs((Current ?? 0) - (Earlier ?? 0));
        public override string ToString() => $"{Change}  {What}, " + (Earlier > 0 && Current > 0 && Earlier != Current ? FormattableString.Invariant($"{Earlier:N0} -> {Current:N0}") : FormattableString.Invariant($"{Size:N0}")) +
            $" {Unit}" + (EarlierMm == null ? "" : FormattableString.Invariant($", {EarlierMm:0.0} -> {CurrentMm:0.0} mm")) + (X == null ? "" : FormattableString.Invariant($" at {X},{Y}")) + (Note == null ? "" : $" ({Note})");
    }
    /// <param name="Changed">By more than two runs of the same files differ.</param>
    internal sealed record Number(string Name, string Unit, double? Earlier, double? Current, bool Changed)
    {
        [JsonIgnore] public bool Shown => Earlier != null && Current != null && Said(Unit, Earlier) != Said(Unit, Current);
        internal static string Said(string unit, double? value) => value!.Value.ToString(unit switch { "mm" => "0.00", "°" or "mm²" => "0.#", _ => "N0" }, CultureInfo.InvariantCulture);
        internal static string End(string unit) => unit is "" or "°" ? unit : " " + unit;
        public override string ToString() => $"{Name} {Said(Unit, Earlier)} -> {Said(Unit, Current)}{End(Unit)}";
    }
    internal sealed record Finding(string Picture, int Baseline, string Check, string Status, string? Detail = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EarlierPicture { get; init; }
        /// <summary>The largest change of a number in pixels, or of one fault.</summary>
        public int ChangedPixels { get; init; }
        public Number[] Numbers { get; init; } = [];
        public Fault[] Faults { get; init; } = [];
        [JsonIgnore] public string Text => string.Join(", ", Numbers.Where(n => n.Shown));
    }

    /// <param name="Of">What was looked at: "" for the check itself, or the tail, the hair, a strap, the search from all round.</param>
    /// <param name="Floor">A smaller change says nothing. Infinite where the number is only shown.</param>
    /// <param name="Both">It counts only where both sides have some.</param>
    /// <param name="Most">A larger change always says something.</param>
    sealed record Reading(string Of, string Name, string Unit, double? Value, double Floor, double Share = 0, bool Both = false, double Most = double.PositiveInfinity)
    {
        public override string ToString() => $"{Name} {Number.Said(Unit, Value)}{Number.End(Unit)}";
    }
    /// <summary>One place, or one piece of the clothes. Its deepest point moves by some pixels between two runs of the same files, and a place falls into two.
    /// So only the sum of all with the same key is compared.</summary>
    /// <param name="Key">What makes it the same fault. Numbers of meshes change between builds, so it has none.</param>
    /// <param name="Floor">A smaller change of the sum says nothing.</param>
    /// <param name="Most">A larger change of the sum always says something.</param>
    sealed record Spot(string Of, string Key, string What, int Pixels, double Floor, double Share = Share, double Most = Most)
    {
        /// <summary>The readings that hold its pixels.</summary>
        public string[] Totals { get; init; } = [];
        public Vector2? At { get; init; }
        /// <summary>The part of the body, where only a newer version knows it.</summary>
        public string Where { get; init; } = "";
        public string[] Slots { get; init; } = [];
        /// <summary>The meshes that it is about, as in top.3, with their materials as in cotton. Empty where an older version didn't save the material.</summary>
        public Dictionary<string, string> Meshes { get; init; } = [];
        /// <summary>In mm. 0 where it isn't known, or where only a few pixels say so.</summary>
        public double Depth { get; init; }
        /// <summary>The part of it where one looks inside a sleeve.</summary>
        public int Inside { get; init; }
        /// <summary>Small, and seen from one side only.</summary>
        public bool Glimpse { get; init; }
        /// <summary>An opening's place on the resting skin and how far it reaches, in mm.</summary>
        public Vector3? Rest { get; init; }
        public double Reach { get; init; }
        /// <summary>The side that shows it, for a list with an entry for each of the 36 sides.</summary>
        public string? From { get; init; }
        /// <summary>They can be the same opening. Always, where the check doesn't save the place.</summary>
        public bool At30Mm(Spot other) => Rest is not { } a || other.Rest is not { } b || Vector3.Distance(a, b) <= GapMap.SamePlaceMm + Math.Max(Reach, other.Reach);
    }
    sealed class Side(string check, JsonObject json)
    {
        public readonly string Check = check;
        public readonly double Width = (double?)json["Width"] ?? 0, Height = (double?)json["Height"] ?? 0;
        /// <summary>What was looked at, with the reason if it couldn't be measured.</summary>
        public readonly Dictionary<string, string> Looked = [];
        /// <summary>What has a number that can be too low, with the reason.</summary>
        public readonly Dictionary<string, string> Unsure = [];
        /// <summary>A tail or hair that isn't in this picture.</summary>
        public readonly HashSet<string> Away = [];
        public readonly List<Reading> Readings = [];
        public readonly List<Spot> Spots = [];
        public readonly string[] LeftOut = [.. Texts(json["LeftOut"]), .. (bool?)json["Gap"]?["Complete"] == false ||
            (json["Straps"] as JsonArray ?? []).OfType<JsonObject>().Any(s => (bool?)s["Complete"] == false) ? new[] { "a part of the measured mesh" } : []];
        /// <summary>Slots that nothing is known of.</summary>
        public readonly HashSet<string> Unchecked = [.. new[] { "Unseen", "SeeThroughOrHidden" }.SelectMany(name => Texts(json[name]))];
        /// <summary>Slots that lie outside this picture. The search from all round sees them.</summary>
        readonly string[] outside = Texts(json["NotInPicture"]);
        /// <summary>Slots that weren't checked against each other.</summary>
        public readonly string[][] Apart = [.. (json["NotCompared"] as JsonArray ?? []).OfType<JsonArray>().Select(Texts)];
        /// <summary>Slots in the picture, where the check lists them.</summary>
        public readonly string[]? Worn = (json["Worn"] as JsonObject)?.Select(w => w.Key).ToArray();
        /// <summary>The material of each mesh that is open work. Empty where an older version didn't save it.</summary>
        public Dictionary<string, string> OpenWork = [];
        /// <summary>Whether it counts the skin that one sees inside a sleeve. Null for the other checks.</summary>
        public bool? Inside;
        /// <summary>The solid cloth that the check had: the number of meshes, or of draws, by slot and material. Null where an older version didn't save it.</summary>
        public Dictionary<(string Slot, string Material), int>? Garments;
        /// <summary>The same with the number of each mesh, where the check saved it.</summary>
        public Dictionary<string, string>? Numbers;
        /// <summary>Whether the places have their part of the body. Null for a check without them, or without a place.</summary>
        public bool? Placed;
        /// <summary>Whether places were taken out, so that numbers which can't be split no longer hold.</summary>
        public bool Reduced { get; private set; }
        /// <summary>The picture whose recording was searched from all round.</summary>
        public string? Recording;
        /// <summary>The two pieces that Layers measured, and their materials.</summary>
        public (string Ids, string Materials)? Pieces;

        static string[] Texts(JsonNode? list) => [.. (list as JsonArray ?? []).OfType<JsonValue>().Select(v => (string)v!)];
        public string[] NotChecked => [.. Unchecked.Union(outside).Select(s => Sight.Said([s])).Concat(Apart.Select(p => string.Join(" against ", p.Select(s => Sight.Said([s])))))];
        public void Forget(string of)
        {
            Looked.Remove(of);
            Readings.RemoveAll(r => r.Of == of);
            Spots.RemoveAll(s => s.Of == of);
        }
        /// <summary>A mesh at this place that is open work on this side only. Each mesh is judged by itself, so one that is open work on both sides says nothing of another one in the same material.</summary>
        string? Opened(Spot spot, Side other)
        {
            foreach (var (mesh, material) in spot.Meshes)
            {
                string[] Open(Side side) => [.. side.OpenWork.Where(o => Same(o.Key, o.Value, mesh, material)).Select(o => o.Key)];
                string[] here = Open(this), there = Open(other);
                // Numbers say which one it is only where no mesh was added or taken away.
                bool numbered = Numbers != null && other.Numbers != null && In(Numbers).SetEquals(In(other.Numbers));
                if (numbered ? here.Contains(mesh) && !there.Contains(mesh) : here.Length > there.Length)
                    return numbered ? mesh : here.Except(there).FirstOrDefault() ?? here[0];
                HashSet<(string, string)> In(Dictionary<string, string> all) => [.. all.Where(m => m.Key.Split('.')[0] == mesh.Split('.')[0]).Select(m => (m.Key, m.Value))];
            }
            return null;
        }
        /// <summary>Where a mesh has another name now and is open work, nobody can say that an opening at the old one is gone.</summary>
        public string? Remade(Spot spot, Side other)
        {
            if (Garments == null || other.Garments == null) return null;
            var slots = spot.Meshes.Where(m => m.Value != "" && !Garments.ContainsKey((m.Key.Split('.')[0], m.Value))).Select(m => m.Key.Split('.')[0]).ToHashSet();
            // A net that was open work before, and has another name now too, says nothing of the cloth beside it.
            static int In(Side side, string slot) => side.OpenWork.Keys.Count(m => m.Split('.')[0] == slot);
            slots.RemoveWhere(s => In(this, s) <= In(other, s));
            return OpenWork.FirstOrDefault(o => o.Value != "" && slots.Contains(o.Key.Split('.')[0]) && !other.Garments.ContainsKey((o.Key.Split('.')[0], o.Value))).Key is { } mesh ? $"{Named(mesh)} is open work" : null;
        }
        /// <summary>Why this side can't know of a place that the other side has, or null.</summary>
        public string? Blind(Spot spot, Side other) =>
            Opened(spot, other) is { } mesh ? $"{Named(mesh)} is open work" :
            spot.Slots.FirstOrDefault(s => Unchecked.Contains(s) || spot.Of != Round && outside.Contains(s)) is { } slot ? $"{Sight.Said([slot])} isn't checked" :
            Apart.Any(p => spot.Slots.Length == 2 && p.ToHashSet().SetEquals(spot.Slots)) ? "the two aren't checked against each other" : null;
        /// <summary>The cloth of a place that this side didn't have, in words, or null: it was see-through or hidden, or another build has no such part.
        /// Where a slot has other cloth instead, somebody made it anew.</summary>
        public string? Lacks(Spot spot, Side other)
        {
            var gone = Lacking(other).ToArray();
            if (gone.Length == 0) return null;
            var anew = other.Lacking(this).Select(g => g.Slot).ToHashSet();
            foreach (var (mesh, material) in spot.Meshes)
                // Two meshes can have the same material, and their numbers say nothing.
                if (gone.Where(g => g.Slot == mesh.Split('.')[0] && !anew.Contains(g.Slot) && (material == "" || g.Material == material)).ToArray() is { Length: > 0 } some)
                    return $"{Listed(some)} isn't there or can't be checked";
            return null;
        }
        /// <summary>The cloth that only the other side had, in slots that both had.</summary>
        public IEnumerable<(string Slot, string Material, int Meshes, int Of)> Lacking(Side other) => Garments == null || other.Garments == null ? [] :
            other.Garments.Where(g => Garments.GetValueOrDefault(g.Key) < g.Value && Garments.Keys.Any(own => own.Slot == g.Key.Slot))
                .Select(g => (g.Key.Slot, g.Key.Material, g.Value - Garments.GetValueOrDefault(g.Key), g.Value)).Order();
        public static string Listed((string Slot, string Material, int Meshes, int Of)[] garments) =>
            string.Join(", ", garments.Take(garments.Length > 3 ? 1 : 3).Select(g => (g.Meshes < g.Of ? $"{g.Meshes} of {g.Of} parts in " : "") + $"{g.Material} ({g.Slot})")) + (garments.Length > 3 ? $" and {garments.Length - 1} more" : "");
        /// <summary>Numbers of meshes change between builds. The slot and the material don't.</summary>
        public static bool Same(string mesh, string material, string other, string otherMaterial) =>
            material == "" || otherMaterial == "" ? mesh == other : material == otherMaterial && mesh.Split('.')[0] == other.Split('.')[0];
        public string Named(string mesh) => OpenWork[mesh] == "" ? mesh : $"{mesh} ({OpenWork[mesh]})";
        /// <summary>The number of places of the skin that are left, and the deepest of them.</summary>
        public void Recount()
        {
            var skin = Spots.Where(s => s.Of == "").ToArray();
            foreach (var (name, value) in new[] { ("places", skin.Length), ("deepest", skin.Select(s => s.Depth).DefaultIfEmpty().Max()) })
                if (Readings.FindIndex(r => r.Of == "" && r.Name == name) is >= 0 and var i) Readings[i] = Readings[i] with { Value = value };
        }
        /// <summary>A pixel can be in two crossings, and counts once in the total. Where some of them were taken out, both sides add up those that are left.</summary>
        public void AddUp()
        {
            for (int i = 0; i < Readings.Count; i++)
                if (Readings[i] is { Value: not null } total) Readings[i] = total with { Value = Spots.Where(s => s.Totals.Contains(total.Name)).Sum(s => s.Pixels) };
        }
        /// <summary>Takes pixels out of a place and out of the totals that hold it.</summary>
        public void Drop(Spot spot, int pixels)
        {
            Reduced = true;
            int at = Spots.IndexOf(spot);
            if (pixels < spot.Pixels) Spots[at] = spot with { Pixels = spot.Pixels - pixels, Inside = 0 };
            else Spots.RemoveAt(at);
            for (int i = 0; i < Readings.Count; i++)
                if (Readings[i] is var total && spot.Totals.Contains(total.Name)) Readings[i] = total with { Value = Math.Max(0, (total.Value ?? 0) - pixels) };
        }
        public string Total(string of) => string.Join(", ", Readings.Where(r => r.Of == of && r.Value != null).OrderBy(r => r.Floor == double.PositiveInfinity).Where((r, i) => i == 0 || r.Value != 0).Take(of == "" ? 2 : 1));
    }

    [GeneratedRegex(@"(?:^|, )(Clipping|Clearance|Cloth|Backs|Gaps|Sections|Parts|Layers|Bend)(?:, (?:stripe|light) \d+ \([^)]*\))?(?:, (?:before|after))?\.png$", RegexOptions.IgnoreCase)]
    private static partial Regex Ending();
    [GeneratedRegex(@"_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)\.mdl$")]
    private static partial Regex Slotted();
    readonly Dictionary<string, JsonObject?> read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The check that painted this picture, or null for a photograph. Either side can lack its JSON file.</summary>
    /// <param name="files">The picture on each side that has it.</param>
    public string? Check(IEnumerable<string> files)
    {
        string[] sides = [.. files];
        if (sides.Any(f => PictureComparison.Inspection(f) != null)) return null;
        foreach (string file in sides)
            try { if (Read(file) is { } json) return Kind(json) ?? "Bend"; }
            catch (Exception e) when (Broken(e)) { } // The comparison says so.
        if (Ending().Match(Path.GetFileName(sides[0])) is { Success: true } name) return name.Groups[1].Value;
        // Only a check keeps an original beside its picture.
        return sides.Any(f => new[] { ", original.png", "-original.png" }.Select(end => Path.ChangeExtension(f, null) + end)
            .Any(o => PictureComparison.Inspection(o) != null && File.Exists(o))) ? "Check" : null;
    }

    static bool Broken(Exception e) => e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException;
    // Layers has no Mode in its JSON file, and Bend only a line in bend.json.
    static string? Kind(JsonObject json) => (string?)json["Mode"] ?? (json["Gap"] is JsonObject ? "Layers" : null);

    JsonObject? Read(string picture)
    {
        JsonObject? Parse(string file)
        {
            if (!read.TryGetValue(file, out var json))
                read[file] = json = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null;
            return json;
        }
        if (Parse(Path.ChangeExtension(picture, ".json")) is { } own && Kind(own) != null) return own;
        string name = Path.GetFileName(picture);
        return (Parse(Path.Combine(Path.GetDirectoryName(picture)!, "bend.json"))?["Shots"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(s => name.Equals((string?)s["Picture"], StringComparison.OrdinalIgnoreCase));
    }

    // Every picture of a moment repeats what was found from all round, and any of them can have made the recording.
    readonly HashSet<string> round = new(StringComparer.OrdinalIgnoreCase);

    public Finding Compare(string check, string name, int baseline, string earlier, string current)
    {
        try
        {
            var (then, now) = (Open(earlier), Open(current));
            var start = new Finding(name, baseline, check, Unknown);
            if (then == null || now == null) return start with { Detail = $"No numbers beside {(then != null ? "the current" : now != null ? "the earlier" : "either")} picture" };
            if (then.Check != now.Check) return start with { Detail = $"{then.Check} before and {now.Check} now" };
            if ((then.Width, then.Height) != (now.Width, now.Height))
                return start with { Status = OtherSize, Detail = FormattableString.Invariant($"{then.Width} × {then.Height} and {now.Width} × {now.Height}") };
            if ((now.Recording ?? then.Recording) is { } recording && !round.Add($"{baseline} {Path.GetDirectoryName(earlier)} {Path.Combine(Path.GetDirectoryName(current)!, recording)}"))
                foreach (var side in new[] { then, now }) side.Forget(Round);
            return Judge(start, then, now);
        }
        catch (Exception e) when (Broken(e)) { return new(name, baseline, check, Unreadable, e.Message); }

        Side? Open(string file) => Read(file) is { } json ? Take(json) : null;
    }

    const string Bare = "bare skin", Doubled = "front and back in one place", Round = "openings from all round", Strap = "strap ", Crossings = "crossings ", Square = "mm²", AtRest = " at rest";
    const int Small = 25;

    /// <summary>What both sides looked at. Whatever only one of them could check is said, and nothing in it counts as new or repaired.</summary>
    static Finding Judge(Finding finding, Side then, Side now)
    {
        double area = Math.Max(1, now.Width * now.Height / (1024 * 1280));
        List<string> open = [], notes = [];
        string earlier = then.Total(""), current = now.Total("");
        string whole = "";

        // Mesh numbers shift between builds.
        if (finding.Check == "Bend" && then.Looked.Count == now.Looked.Count && !then.Looked.Keys.ToHashSet().SetEquals(now.Looked.Keys))
        {
            // In the order in which they were asked for.
            static string[] Straps(Side side) => [.. side.Readings.Select(r => r.Of).Distinct()];
            static string Ids(string[] straps) => string.Join(" and ", straps.Select(s => s[Strap.Length..]));
            string[] was = Straps(then), strap = Straps(now);
            var looks = was.Select(s => then.Looked[s]).ToArray();
            then.Looked.Clear();
            for (int i = 0; i < was.Length; i++) then.Looked[strap[i]] = looks[i];
            for (int i = 0; i < then.Readings.Count; i++)
                if (then.Readings[i] is var one && Array.IndexOf(was, one.Of) is var at)
                    then.Readings[i] = one with { Of = strap[at], Name = strap[at][Strap.Length..] + one.Name[(was[at].Length - Strap.Length)..] };
            notes.Add(was.Length == 1 ? $"The strap was {Ids(was)} in the earlier picture" : $"The straps were {Ids(was)} in the earlier picture and are {Ids(strap)} now, compared in this order");
        }
        if (then.Pieces is { } a1 && now.Pieces is { } b1 && a1 != b1)
        {
            if (a1.Materials != b1.Materials) return finding with { Detail = $"The pieces were {a1.Ids} ({a1.Materials}) in the earlier picture and are {b1.Ids} ({b1.Materials}) now" };
            notes.Add($"The pieces were {a1.Ids} in the earlier picture and are {b1.Ids} now");
        }

        // Clipping only leaves out of its list what it can't see.
        if (then.Worn != null && now.Worn != null)
            foreach (var (side, other) in new[] { (then, now), (now, then) }) side.Unchecked.UnionWith(other.Worn!.Except(side.Worn!));
        if (then.Inside != null && now.Inside != then.Inside)
        {
            var side = now.Inside == true ? now : then;
            var inside = side.Spots.Where(s => s.Inside > 0).ToArray();
            foreach (var spot in inside) side.Drop(spot, spot.Inside);
            if (inside.Length > 0) open.Add($"Only the {(side == now ? "current" : "earlier")} check counts skin where one looks inside: {inside.Length} {(inside.Length == 1 ? "place" : "places")}");
        }
        // An older version doesn't tell folds within one cloth from other crossings.
        if (finding.Check == "Cloth" && new[] { then, now }.Any(s => s.Spots.Any(p => p.Of == "")))
        {
            if (then.Spots.Concat(now.Spots).Any(p => p.Of != ""))
                notes.Add("A version before 1.7 counted only the deepest crossing of each pixel, so the newer check can find more in the same clothes");
            foreach (var side in new[] { then, now })
                for (int i = 0; i < side.Spots.Count; i++) side.Spots[i] = side.Spots[i] with { Of = "" };
        }
        // Overlap is also found through a stocking that lies under the skin, where nobody sees it.
        if (finding.Check == "Clipping")
            foreach (var side in new[] { then, now }) side.Unchecked.RemoveWhere(slot => side.Spots.Any(s => s.Slots.Contains(slot)));
        bool places = then.Placed != false && now.Placed != false;
        if (!places && then.Placed != null && now.Placed != null)
            (then.Placed == now.Placed ? notes : open).Add($"The {(now.Placed == true ? "earlier check" : then.Placed == true ? "current check" : "checks")} didn't save the part of the body, so a fault that moved isn't noticed");
        (string, string, string) Same(Spot spot) => (spot.Of, spot.Key, places ? spot.Where : "");
        // Each of the 36 sides lists what is bare at rest, so one opening stands there several times. For each place one side of each version is enough.
        foreach (var part in then.Spots.Concat(now.Spots).Where(s => s.From != null).GroupBy(Same).ToList())
        {
            var left = part.OrderByDescending(s => s.Pixels).ToList();
            for (int place = 1; left.Count > 0; place++)
            {
                // What lies within 30 mm of its largest opening, and of those again.
                List<Spot> chain = [left[0]];
                left.RemoveAt(0);
                for (int i = 0; i < chain.Count; i++)
                {
                    chain.AddRange(left.Where(chain[i].At30Mm));
                    left.RemoveAll(chain[i].At30Mm);
                }
                var here = chain.ToHashSet<Spot>(ReferenceEqualityComparer.Instance);
                Dictionary<string, int> Sizes(Side side) => side.Spots.Where(here.Contains).GroupBy(s => s.From!).ToDictionary(g => g.Key, g => g.Sum(s => s.Pixels));
                var (a, b) = (Sizes(then), Sizes(now));
                string? was = a.Count > 0 ? a.MaxBy(s => s.Value).Key : null, from = b.Count > 0 ? b.MaxBy(s => s.Value).Key : null;
                // Where both show most of it from the same side, that is the better measure. A large opening may have an edge all round it from one side only.
                if (a.Keys.Where(b.ContainsKey).MaxBy(f => Math.Min(a[f], b[f])) is { } same && Math.Max(a[same], b[same]) * 2 >= Math.Max(a[was!], b[from!])
                    && Math.Abs(a[same] - b[same]) < Math.Abs(a[was!] - b[from!])) was = from = same;
                foreach (var (side, one) in new[] { (then, was), (now, from) })
                {
                    side.Spots.RemoveAll(s => here.Contains(s) && s.From != one);
                    for (int i = 0; i < side.Spots.Count; i++) if (here.Contains(side.Spots[i])) side.Spots[i] = side.Spots[i] with { Where = $"{place}" };
                }
            }
        }
        List<Fault> unknown = [];
        List<(Side Other, Spot Spot, int Unknown)> taken = [];
        foreach (var (side, other, name) in new[] { (then, now, "current"), (now, then, "earlier") })
        {
            // A fault isn't repaired where its cloth became see-through. One in cloth that is new counts.
            string? Why(Spot spot) => other.Blind(spot, side) ?? (side == then ? other.Remade(spot, side) : null) ?? (side == then && !other.Spots.Any(s => Same(s) == Same(spot)) && other.Lacks(spot, side) is { } cloth ? cloth : null);
            foreach (var hidden in side.Spots.Select(s => (Spot: s, Why: Why(s))).Where(s => s.Why != null).ToArray().GroupBy(s => (s.Spot.Of, s.Spot.Key, s.Why)))
            {
                foreach (var (spot, _) in hidden)
                {
                    side.Drop(spot, spot.Pixels);
                    taken.Add((other, spot, unknown.Count));
                }
                unknown.Add(Sum("Not compared", hidden.Select(h => h.Spot), side == then, $"{hidden.Key.Why} in the {name} picture"));
            }
        }
        // The other side may show the same opening at the meshes beside it. What lies at the place of the one that was taken out here is no news there.
        foreach (var of in taken.GroupBy(t => (t.Other, Same(t.Spot))))
        {
            var (other, same) = of.Key;
            Spot[] There(Side side) => [.. side.Spots.Where(s => Same(s) == same && of.Any(t => t.Spot.At30Mm(s)))];
            int gone = of.Sum(t => t.Spot.Pixels);
            int More(Func<Spot, bool> which) => There(other).Where(which).Sum(s => s.Pixels) - There(other == then ? now : then).Where(which).Sum(s => s.Pixels);
            int extra = More(_ => true);
            // Two runs of the same files differ by the rest. An opening that is more than twice as large is news, as in Gaps with --before, and then all of it is.
            double room = of.All(t => t.Spot.Rest != null) ? gone : of.First().Spot.Floor;
            int all = extra - gone <= room ? extra : More(s => s.Pixels <= 2 * gone) is var small && small > gone + room ? gone : Math.Clamp(small, 0, extra);
            for (int more = all; more > 0;)
            {
                var spot = There(other).OrderBy(s => s.Pixels > 2 * gone).ThenBy(s => of.Min(t => t.Spot.Rest is { } a && s.Rest is { } b ? Vector3.Distance(a, b) : 0)).ThenBy(s => Math.Abs(s.Pixels - more)).First();
                int part = Math.Min(more, spot.Pixels);
                other.Drop(spot, part);
                more -= part;
            }
            // Not without a word.
            int line = of.First().Unknown;
            if (all > 0) unknown[line] = other == now ? unknown[line] with { Current = (unknown[line].Current ?? 0) + all } : unknown[line] with { Earlier = (unknown[line].Earlier ?? 0) + all };
        }
        if (finding.Check == "Clipping")
            foreach (var side in new[] { then, now }) side.Recount();
        else if (then.Reduced || now.Reduced)
            foreach (var side in new[] { then, now })
            {
                side.Readings.RemoveAll(r => r.Name is "places" or "deepest" or "area");
                if (finding.Check == "Cloth") side.AddUp();
            }

        string[] looked = [.. now.Looked.Keys.Union(then.Looked.Keys)];
        HashSet<string> shared = [];
        foreach (string of in looked)
        {
            string? a = then.Looked.GetValueOrDefault(of), b = now.Looked.GetValueOrDefault(of);
            if (a == "" && b == "") { shared.Add(of); continue; }
            if (whole != "" && of.StartsWith(Crossings)) continue;     // the reason is the same
            if (of == "")
                whole = a == "" ? $"Not measured in the current picture: {b}. Earlier: {earlier}" :
                    b == "" ? $"Not measured in the earlier picture: {a}. Current: {current}" : $"Not measured on either side: {b}";
            else if (a == null || b == null)
            {
                var side = a == null ? now : then;
                if (finding.Check == "Bend" && then.Looked.Count != now.Looked.Count && then.Looked.Keys.Intersect(now.Looked.Keys).Any() && notes.Count == 0)
                    notes.Add("Straps are compared by their numbers, and those shift when a mesh is added or taken away: see that they are the same straps");
                string total = side.Total(of);
                if (side.Looked[of] == "" && side.Readings.Any(r => r.Of == of && r.Value > 0))
                    open.Add($"Only the {(a == null ? "current" : "earlier")} check looked at the {of}: {(total.StartsWith(of + " ") ? total[(of.Length + 1)..] : total)}");
            }
            else open.Add($"The {of} {(of == Round ? "were" : "was")} not measured in the {(a == "" ? "current" : b == "" ? "earlier" : "earlier and the current")} picture: {(b == "" ? a : b)}");
        }

        foreach (string of in shared)
        {
            string? a = then.Unsure.GetValueOrDefault(of), b = now.Unsure.GetValueOrDefault(of);
            if (a != null || b != null)
                (a == b ? notes : open).Add($"The {of} was not measured in full in the {(a == null ? "current" : b == null ? "earlier" : "earlier and the current")} picture: {b ?? a}");
            foreach (var (side, other, name) in new[] { (then, now, "earlier"), (now, then, "current") })
                if (side.Away.Contains(of) && other.Readings.Any(r => r.Of == of && r.Value > 0)) notes.Add($"The {of} isn't in the {name} picture");
        }

        // What differs by more than two runs of the same files.
        double Room(double floor, double share, double most, double larger, double grown) => Math.Max(floor * grown, Math.Min(share * larger, most * grown));
        List<(string Of, string Key, Fault Fault)> summed = [];
        foreach (var all in then.Spots.Select(s => (Spot: s, Then: true)).Concat(now.Spots.Select(s => (Spot: s, Then: false))).Where(s => shared.Contains(s.Spot.Of))
            .GroupBy(s => Same(s.Spot)))
        {
            Spot[] a = [.. all.Where(s => s.Then).Select(s => s.Spot)], b = [.. all.Where(s => !s.Then).Select(s => s.Spot)];
            int x = a.Sum(s => s.Pixels), y = b.Sum(s => s.Pixels), firmX = a.Where(s => !s.Glimpse).Sum(s => s.Pixels), firmY = b.Where(s => !s.Glimpse).Sum(s => s.Pixels);
            double before = a.Select(s => s.Depth).DefaultIfEmpty().Max(), after = b.Select(s => s.Depth).DefaultIfEmpty().Max();
            bool deep = before > 0 && after > 0 && Math.Abs(after - before) > Deep;
            var limit = all.First().Spot;
            bool Beyond(int by) => by > Room(limit.Floor, limit.Share, limit.Most, Math.Max(x, y), limit.Of == Round ? 1 : area);
            // What only one side of her shows can come and go, and so can the second side of it. A large opening in the place of some of those is news.
            // Only what such openings have beyond the size of a glimpse tells that, or one that shows from a second side now would too.
            static int Large(Spot[] spots) => spots.Sum(s => Math.Max(0, s.Pixels - Small));
            bool Against() => Math.Sign(y - x) * Math.Sign(firmY - firmX) < 0;
            if (Beyond(Math.Abs(Large(b) - Large(a))) && (Against() || !Beyond(Math.Abs(y - x)))) (a, b, x, y) = ([.. a.Where(s => !s.Glimpse)], [.. b.Where(s => !s.Glimpse)], firmX, firmY);
            if (x == y && !deep) continue;
            bool more = !Against() && Beyond(Math.Min(Math.Abs(y - x), Math.Abs(firmY - firmX)));
            var side = more || !deep ? y >= x ? b : a : after > before ? b : a;
            var fault = Sum(x == 0 ? "New" : y == 0 ? "Gone" : more || !deep ? y > x ? "Grew" : "Shrank" : after > before ? "Deeper" : "Shallower", side, side == a,
                (more || deep) && side.Select(s => side == a ? now.Lacks(s, then) : then.Lacks(s, now)).FirstOrDefault(c => c != null) is { } cloth ? $"{cloth} in the {(side == a ? "current" : "earlier")} picture" : null);
            if (!more && deep && side.MaxBy(s => s.Depth)!.At is { } at) fault = fault with { X = (int)at.X, Y = (int)at.Y };
            summed.Add((limit.Of, limit.Key, fault with { Earlier = x, Current = y, EarlierMm = deep ? before : null, CurrentMm = deep ? after : null, Counts = more || deep }));
        }
        // Where half of a small opening was covered at rest, one side can say that it is there at rest too, and the other one not.
        bool Flipped((string Of, string Key, Fault Fault) one) => one.Fault.Delta < Small && summed.Any(o => o.Of == one.Of && (o.Key == one.Key + AtRest || o.Key + AtRest == one.Key)
            && o.Fault.Delta < Small && Up(o.Fault) != Up(one.Fault) && Math.Abs(o.Fault.Delta - one.Fault.Delta) <= 10);
        static bool Up(Fault fault) => fault.Current > (fault.Earlier ?? 0);
        List<Fault> faults = [.. summed.Select(s => Flipped(s) ? s.Fault with { Counts = false } : s.Fault)];
        int turned = summed.Where(s => s.Of == "" && finding.Check == "Gaps" && !s.Key.EndsWith(AtRest) && Flipped(s)).Sum(s => s.Fault.Current - s.Fault.Earlier) ?? 0;

        double change = faults.Select(f => (double)f.Delta).DefaultIfEmpty().Max();
        List<Number> numbers = [];
        foreach (var (of, name) in then.Readings.Concat(now.Readings).Where(r => shared.Contains(r.Of)).Select(r => (r.Of, r.Name)).Distinct())
        {
            Reading? left = then.Readings.Find(r => (r.Of, r.Name) == (of, name)), right = now.Readings.Find(r => (r.Of, r.Name) == (of, name));
            var limit = (right ?? left)!;
            double? a = left?.Value, b = right?.Value;
            if (finding.Check == "Sections") (a, b) = (a ?? 0, b ?? 0);     // a part of the body that isn't seen has no entry
            if (limit.Both && (a == 0 || b == 0)) continue;     // the place itself is new or gone
            double delta = Math.Abs((b - a ?? 0) - (name == Bare ? turned : 0));
            bool pixels = limit.Unit == "px";
            if (pixels) change = Math.Max(change, delta);
            numbers.Add(new(name, limit.Unit, a, b, delta > Room(limit.Floor, limit.Share, limit.Most, Math.Max(a ?? 0, b ?? 0), pixels ? area : 1)));
            if (limit.Floor < double.PositiveInfinity && a == null != (b == null)) open.Add($"Only the {(a == null ? "current" : "earlier")} picture has a number for {right ?? left}");
        }

        // What the numbers can't know of.
        void Lacking(IEnumerable<string> a, IEnumerable<string> b, string what)
        {
            foreach (var (only, side) in new[] { (b.Except(a), "current"), (a.Except(b), "earlier") })
                if (only.ToArray() is { Length: > 0 } names) open.Add($"{what} in the {side} picture: {string.Join(", ", names)}");
        }
        Lacking(then.NotChecked, now.NotChecked, "Not checked");
        Lacking(OnlyOpen(then, now), OnlyOpen(now, then), "Open work, so not checked,");
        foreach (var (side, other, name) in new[] { (then, now, "earlier"), (now, then, "current") })
            if (other.Lacking(side).ToArray() is { Length: > 0 } only) notes.Add($"Cloth in the {name} picture only: {Side.Listed(only)}");
        if ((then.Reduced || now.Reduced) && (numbers.Any(n => n.Shown) || faults.Any(f => f.Counts))) notes.Add("The totals leave out what couldn't be compared");
        // Without any clothes Clipping has none to save either, and then it found nothing.
        if (then.Garments == null != (now.Garments == null) && (finding.Check is "Cloth" or "Backs" or "Gaps" || finding.Check == "Clipping" && (then.Garments == null ? then : now).Spots.Count > 0))
            notes.Add($"The {(then.Garments == null ? "earlier" : "current")} check didn't save its cloth, so a part that only one side has isn't noticed");
        if (!then.LeftOut.ToHashSet().SetEquals(now.LeftOut)) open.Add($"Parts were missing in the {(then.LeftOut.Length == 0 ? "current" : now.LeftOut.Length == 0 ? "earlier" : "earlier and the current")} picture");
        else if (now.LeftOut.Length > 0) notes.Add("Parts were missing in the earlier and the current picture");

        bool changed = numbers.Any(n => n.Changed) || faults.Any(f => f.Counts);
        return finding with
        {
            Status = changed ? Changed : whole != "" || shared.Count == 0 ? Unknown : open.Count + unknown.Count > 0 ? Partly :
                numbers.Any(n => n.Shown) || faults.Count > 0 ? Near : Equal,
            Detail = open.Concat(notes).ToList() is var said && whole != "" ? string.Join(". ", said.Prepend(whole)) : said.Count > 0 ? string.Join(". ", said) : null,
            ChangedPixels = (int)change, Numbers = [.. numbers],
            Faults = [.. faults.OrderByDescending(f => f.Counts).ThenByDescending(f => f.Delta), .. unknown.OrderByDescending(f => f.Size)]
        };

        // Named after its largest place.
        static Fault Sum(string change, IEnumerable<Spot> spots, bool earlier, string? note)
        {
            var most = spots.MaxBy(s => s.Pixels)!;
            int sum = spots.Sum(s => s.Pixels);
            return new(change, most.What, most.Of == Round ? Square : "px", earlier ? sum : null, earlier ? null : sum, (int?)most.At?.X, (int?)most.At?.Y) { Note = note };
        }

        // A mesh that is open work on one side only. Its number may have moved, so count those of one slot and material.
        static string[] OnlyOpen(Side side, Side other)
        {
            var rest = other.OpenWork.ToList();
            List<string> only = [];
            foreach (var (mesh, material) in side.OpenWork.OrderBy(m => !other.OpenWork.ContainsKey(m.Key)).ThenBy(m => m.Key, StringComparer.Ordinal))
            {
                int at = rest.FindIndex(o => o.Key == mesh && Side.Same(mesh, material, o.Key, o.Value));
                if (at < 0) at = rest.FindIndex(o => material == "" || o.Value == "" ? mesh.Split('.')[0] == o.Key.Split('.')[0] : Side.Same(mesh, material, o.Key, o.Value));
                if (at < 0) only.Add(side.Named(mesh));
                else rest.RemoveAt(at);
            }
            return [.. only];
        }
    }

    static Side? Take(JsonObject json)
    {
        string check = Kind(json) ?? "Bend";
        var side = new Side(check, json);
        const double Never = double.PositiveInfinity;
        static IEnumerable<JsonObject> Each(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonObject>();
        static string Words(JsonNode? region) => ((string?)region ?? "skin").Replace('-', ' ');
        static string Slot(JsonNode? id) => $"{id}".Split('.')[0];
        static string Material(JsonNode? id, JsonNode? material) => (string?)material is { Length: > 0 } m ? DrawnParts.MaterialName(m) : Slot(id);
        static string Named(JsonNode? id, JsonNode? material) => (string?)material is { Length: > 0 } m ? $"{id} ({DrawnParts.MaterialName(m)})" : $"{id}";
        void Read(string name, string unit, double? value, double floor, double share = 0, bool both = false, string of = "", double most = double.PositiveInfinity) =>
            side.Readings.Add(new(of, name, unit, value, floor, share, both, most));
        static Dictionary<string, string> Meshes(params (JsonNode? Id, JsonNode? Material)[] pieces) => pieces.Where(p => p.Id != null).Select(p => (Mesh: string.Join('.', $"{p.Id}".Split('.', ',').Take(2)),
            Material: DrawnParts.MaterialName($"{p.Material}"))).DistinctBy(p => p.Mesh).ToDictionary(p => p.Mesh, p => p.Material);
        static string[] Slots(params JsonNode?[] ids) => [.. ids.Where(id => id != null).Select(Slot).Distinct()];
        Spot Found(JsonObject at, string what, string key, double floor, string of = "", double share = Share, double most = Most) =>
            new(of, key, what, (int)at["Pixels"]!, floor, share, most) { At = new((float)at["X"]!, (float)at["Y"]!) };
        // One entry for each part of the body.
        IEnumerable<Spot> Spread(Spot spot, JsonNode? where) => Each(where).ToArray() is { Length: > 0 } parts
            ? parts.Select(p => Words(p["Region"]) is var region ? spot with { Where = region, What = $"{spot.What}, {region}", Pixels = (int)p["Pixels"]! } : spot) : [spot];
        double? pixels = (double?)json["Pixels"];
        // Sections, Layers and Bend have no total in pixels.
        side.Looked[""] = check == "Sections" && json["RegionTriangles"] is JsonObject { Count: 0 } ? "no character in this picture" : pixels != null || check is "Sections" or "Layers" ? "" : new[] { json["NotMeasured"], json["Unknown"] }.Select(n => (string?)n).FirstOrDefault(n => n is { Length: > 0 })
            ?? (side.LeftOut.Length > 0 ? "parts are missing" : "the clothes are not in the picture");
        static Dictionary<(string, string), int> Counted(IEnumerable<(string, string)> cloth) => cloth.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        if (json["Garments"] is JsonObject saved)
        {
            side.Numbers = saved.ToDictionary(s => s.Key, s => $"{s.Value}");
            side.Garments = Counted(side.Numbers.Select(s => (Slot(s.Key), s.Value)));
        }
        else if (check == "Clipping" && Each(json["Pieces"]).Where(p => (string?)p["Surface"] == "Garment" && Slotted().IsMatch($"{p["Model"]}")).ToArray() is { Length: > 0 } drawn)
            side.Garments = Counted(drawn.Select(p => (Slotted().Match($"{p["Model"]}").Groups[1].Value, DrawnParts.MaterialName($"{p["Material"]}".Split('/')[^1]))));
        switch (check)
        {
            case "Clipping":
                Read("skin", "px", pixels, 10, Share, most: Most);
                foreach (var spot in Each(json["Spots"]))
                    side.Spots.Add(Found(spot, Words(spot["Region"]) + ((string?)spot["Garment"] is { } garment ? " through " + garment : ""), $"{spot["Region"]} {Slot(spot["Garment"])}", 10) with
                    { Slots = Slots(spot["Garment"]), Meshes = Meshes((spot["Garment"], spot["Material"])), Totals = ["skin"], Depth = (int)spot["Pixels"]! > 5 ? (double)spot["Millimetres"]! : 0 });
                Read("places", "", 0, Never);
                Read("deepest", "mm", 0, Deep, both: true);
                side.Recount();
                foreach (string kind in new[] { "Tail", "Hair" })
                    if (json[kind] is JsonObject contact)
                    {
                        string name = kind.ToLowerInvariant();
                        bool tail = kind == "Tail";
                        // One that isn't in the picture comes through nothing.
                        double? count = (int?)contact["Seen"] == 0 ? 0 : (double?)contact["Pixels"];
                        string why = (string?)contact["Unmeasured"] ?? "";
                        side.Looked[name] = count != null ? "" : why != "" ? why : "no reason is given";
                        if ((int?)contact["Seen"] == 0) side.Away.Add(name);
                        else if (count != null && why != "") side.Unsure[name] = why;
                        Read(name, "px", count, tail ? 12 : 30, Share, of: name, most: Most);
                        foreach (var piece in Each(contact["Pieces"]))
                            side.Spots.Add(Found(piece, $"{name} through {Named(piece["Id"], piece["Material"])}", $"{Slot(piece["Id"])} {Material(piece["Id"], piece["Material"])}", tail ? 12 : 30, name) with
                                { Slots = Slots(piece["Id"]), Meshes = Meshes((piece["Id"], piece["Material"])), Totals = [name] });
                    }
                break;
            case "Clearance":
                var gaps = json["Clearance"];
                Read("measured", "px", pixels, 100, .01);
                Read("over 10 mm", "px", (double?)gaps?["Above10Mm"], 100, .01);
                Read("mean", "mm", (double?)gaps?["MeanMm"], .1);
                Read("largest", "mm", (double?)gaps?["MaximumMm"], Never);
                break;
            case "Sections":
                foreach (var (region, count) in json["RegionPixels"]!.AsObject()) Read(Words(region), "px", (double?)count, 60, Share);
                break;
            case "Cloth":
                Read("cloth", "px", pixels, Folds, FoldShare, most: MostFolds);
                // A new fault can hide in an equal total, where a fold within one cloth became smaller. Other groups split the total elsewhere.
                string groups = json["OneClothGroups"] is JsonArray { Count: > 0 } given ? $" ({string.Join(" ", given)} as one)" : "";
                foreach (var (kind, name) in new[] { ("OtherCloth", Crossings + "through other cloth" + groups), ("OneCloth", Crossings + "within one cloth" + groups) })
                    if (json[kind] is JsonObject part)
                    {
                        side.Looked[name] = side.Looked[""];
                        Read(name, "px", (double?)part["Pixels"], Folds, FoldShare, of: name, most: MostFolds);
                    }
                Read("places", "", Each(json["Crossings"]).Sum(c => (int)c["Places"]!), Never);
                Read("deepest", "mm", (double?)json["PeakMm"], Never);
                foreach (var crossing in Each(json["Crossings"]))
                {
                    string of = (bool?)crossing["SameCloth"] is { } same ? Crossings + (same ? "within one cloth" : "through other cloth") + groups : "";
                    foreach (var pair in Each(crossing["Pairs"]))
                        side.Spots.AddRange(Spread(Found(pair, $"{Named(pair["Inner"], crossing["InnerMaterial"])} through {Named(pair["Outer"], crossing["OuterMaterial"])}",
                            $"{Slot(pair["Inner"])} {Material(pair["Inner"], crossing["InnerMaterial"])} through {Slot(pair["Outer"])} {Material(pair["Outer"], crossing["OuterMaterial"])}", Folds, of, FoldShare, MostFolds) with
                            { Slots = Slots(pair["Inner"], pair["Outer"]), Meshes = Meshes((pair["Inner"], crossing["InnerMaterial"]), (pair["Outer"], crossing["OuterMaterial"])), Totals = ["cloth", of] }, pair["Where"]));
                }
                if (side.Spots.Count > 0) side.Placed = side.Spots.Any(s => s.Where != "");
                break;
            case "Backs":
                Read("backs", "px", pixels, Folds, FoldShare, most: MostFolds);
                Read(Doubled, "px", Each(json["FrontAndBackInOnePlace"]).Sum(b => (int)b["Pixels"]!), Folds, FoldShare, most: MostFolds);
                foreach (var layer in Each(json["Backs"]))
                    foreach (var piece in Each(layer["Pieces"]))
                        side.Spots.AddRange(Spread(Found(piece, $"{Named(piece["Id"], layer["Material"])}, {(string?)layer["Fault"] switch { "Lit" => "lit from the wrong side", "Through" => "seen through", _ => "the back is seen" }}",
                            $"{Slot(piece["Id"])} {Material(piece["Id"], layer["Material"])}, {layer["Fault"]}", Folds, share: FoldShare, most: MostFolds) with
                            { Slots = Slots(piece["Id"]), Meshes = Meshes((piece["Id"], layer["Material"])), Totals = ["backs"] }, piece["Where"]));
                if (side.Spots.Count > 0) side.Placed = side.Spots.Any(s => s.Where != "");
                // Its mesh is saved with the material, as in "top.3 (cotton)".
                foreach (var pair in Each(json["FrontAndBackInOnePlace"]))
                    if ($"{pair["Mesh"]}".Split(" (") is var mesh)
                        side.Spots.Add(new("", $"{Slot(mesh[0])}, {Doubled}", $"{pair["Mesh"]}, {Doubled}", (int)pair["Pixels"]!, Folds, FoldShare, MostFolds)
                            { Slots = Slots(mesh[0]), Meshes = Meshes((mesh[0], mesh.ElementAtOrDefault(1)?.TrimEnd(')'))), Totals = [Doubled] });
                break;
            case "Gaps":
                static string Skin(JsonObject patch) => $"{Words(patch["Region"])} at {string.Join(", ", (patch["Pieces"] as JsonArray ?? []).Take(3))}";
                static Dictionary<string, string> Around(JsonObject patch) => Meshes([.. (patch["Pieces"] as JsonArray ?? []).Select((p, i) => (p, (patch["Materials"] as JsonArray)?.ElementAtOrDefault(i)))]);
                side.Inside = json.ContainsKey("InsideMm2");
                side.OpenWork = (json["OpenWork"] as JsonObject ?? []).ToDictionary(m => m.Key, m => $"{json["OpenWorkMaterials"]?[m.Key]}");
                // An opening that is there at rest too has its own sum, so one that is now in the model itself isn't repaired.
                Spot Opening(JsonObject patch, bool rest, string of = "") => new(of, $"{patch["Region"]}{(rest ? AtRest : "")}", Skin(patch) + (rest ? ", there at rest too" : "") + (of == Round ? ", from all round" : ""),
                    (int)patch["Pixels"]!, rest ? 25 : 10, rest ? FoldShare : Share, rest ? MostFolds : Most)
                {
                    At = of == Round ? null : new((float)patch["X"]!, (float)patch["Y"]!), Meshes = Around(patch), Slots = [.. Around(patch).Keys.Select(m => m.Split('.')[0]).Distinct()],
                    Inside = (int?)patch["InsidePixels"] ?? 0, Totals = rest ? [] : [of == Round ? Round : Bare],
                    Rest = patch["RestMm"] is JsonObject at ? new((float)at["X"]!, (float)at["Y"]!, (float)at["Z"]!) : null, Reach = Math.Sqrt(((double?)patch["AreaMm2"] ?? 0) / Math.PI),
                    From = rest && of == Round && patch["Direction"] is JsonObject side ? $"{side["Yaw"]} {side["Pitch"]}" : null
                };
                Read(Bare, "px", pixels, 10, Share, most: Most);
                Read("area", Square, (double?)json["AreaMm2"], Never);
                Read("places", "", (double?)json["Places"], Never);
                foreach (var patch in Each(json["Patches"])) side.Spots.Add(Opening(patch, rest: false));
                foreach (var patch in Each(json["BareAtRest"])) side.Spots.Add(Opening(patch, rest: true));
                if (json["AllRound"] is not JsonObject around) break;
                side.Recording = (string?)around["Picture"] ?? "";
                side.Looked[Round] = (string?)around["NotMeasured"] ?? "";
                foreach (var place in Each(around["Places"]))
                    if (place["Largest"] is JsonObject largest) side.Spots.Add(Opening(largest, false, Round) with { Glimpse = (int?)place["Sides"] == 1 && (int)largest["Pixels"]! < Small });
                Read(Round, Square, side.Spots.Where(s => s.Of == Round).Sum(s => s.Pixels), Never, of: Round);
                foreach (var patch in Each(around["BareAtRest"])) side.Spots.Add(Opening(patch, true, Round));
                break;
            case "Layers":
                Read("distance", "mm", (double?)json["Gap"]!["DistanceMm"], .05);
                Read("contact pairs", "", (double?)json["Gap"]!["ContactPairs"], 5, Share);
                var measured = new[] { "First", "Second" }.Select(name => json["Gap"]![name]).Where(p => p?["Id"] != null).Select(p => (Id: $"{p!["Id"]}", Material: Material(p["Id"], p["Material"]))).OrderBy(p => p.Id).ToArray();
                if (measured.Length == 2) side.Pieces = (string.Join(" and ", measured.Select(p => p.Id)), string.Join(" and ", measured.Select(p => p.Material).Order()));
                break;
            case "Bend":
                side.Looked.Remove("");
                foreach (var strap in Each(json["Straps"]))
                {
                    string id = $"{strap["Id"]}", of = Strap + id;
                    double? worst = (double?)strap["Worst"]?["ChangeDegrees"];
                    side.Looked[of] = worst != null ? "" : "no bend was measured";
                    Read($"{id} bends", "°", worst, 1, of: of);
                    Read($"{id} at its ends", "°", (double?)strap["AtEnds"]?["ChangeDegrees"], Never, of: of);
                }
                break;
            default: return null;
        }
        return side;
    }
}
