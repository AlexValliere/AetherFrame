using System.IO;
using System.Numerics;
using System.Text.Json;
using static AetherFrame.GapMap;

namespace AetherFrame;

/// <summary>Compare by position on the resting skin. Piece numbers, cameras and the
/// number of patches visible from one side can all change between packages.</summary>
internal static class GapReport
{
    public sealed record Sighting(string Moment, string Picture, Patch Largest, int Sides, string[] Pieces, string? CameraArguments = null)
    {
        internal string[] Materials { get; init; } = [];
        internal int[] Skin { get; init; } = [];
    }
    /// <param name="Round">All sides, with the picture whose recording supplied them.</param>
    /// <param name="Absent">Slots of the clothes that were see-through, hidden or unmatched.</param>
    public sealed record Shot(string Subject, string Moment, bool Before, string Picture, int? Pixels, bool Unseen,
        string NotMeasured, string AllRoundNotMeasured, CameraPose Camera, View View, Round? Round = null, string[]? Absent = null)
    {
        internal bool Measured => Round != null && AllRoundNotMeasured == "";
        // Of the picture and of all sides.
        internal IEnumerable<Patch> Patches => View.Patches.Concat(Round?.Patches ?? []);
        internal IEnumerable<Patch> BareAtRest => View.BareAtRest.Concat(Round?.BareAtRest ?? []);
    }
    /// <param name="Reason">Why a place that one version lacks is neither new nor gone.</param>
    public sealed record Entry(string? Change, Sighting? Before, Sighting? After, string Reason = "");
    /// <param name="OpenIn">The moment that showed most openings at this mesh.</param>
    public sealed record Aside(string Version, string Mesh, string Material, string OpenIn, Sighting[] Places);
    /// <param name="Glimpse">Seen from one side only, and in no picture.</param>
    public sealed record AtRest(string OnlyIn, Sighting Place, bool Glimpse);
    /// <summary>Openings between models for different people, in this version only.</summary>
    public sealed record Apart(string OnlyIn, string[] Models, Sighting[] Places);
    public sealed record Summary(string[] Incomplete, Entry[] Places, Aside[] BesideOpenWork, AtRest[] OpenAtRest, Apart[] BetweenModels);
    public sealed record OpenMesh(string Version, string Moment, string Mesh, string Material, int Openings, Sighting? Largest);
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    /// <summary>In square millimetres. Below this, an edge that lies elsewhere by a millimetre decides.</summary>
    const int Tiny = 4;

    static string Version(bool compare, bool before) => !compare ? "" : before ? "before" : "after";
    static string Build(bool before) => before ? "the old build" : "the new build";

    /// <summary>What is open work in one moment is open work in all of them: otherwise a lacing that opens a little further
    /// in one pose looks like something that the pose did to the seams beside it.</summary>
    static Dictionary<string, int> OpenWork(IEnumerable<Shot> shots, bool before) =>
        shots.Where(s => s.Before == before && s.Round != null).SelectMany(s => s.Round!.OpenWork)
            .GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.Max(m => m.Value));

    /// <summary>Everything that one version recorded in some moments, for the questions of the other one.</summary>
    sealed class Known(IEnumerable<Shot> shots)
    {
        readonly ILookup<string, (Direction? From, int[] Spots, byte[] Eighths)> skin = shots.Where(s => s.Round != null)
            .SelectMany(s => s.Round!.Skin.Select(v => (s.Moment, View: v))).ToLookup(v => v.Moment, v => v.View);

        /// <summary>Whether most of the same skin shows in the same moment from there or the next sides, whatever surrounds it. From far
        /// round the corner, one can look into a wide sleeve and see the skin that a slit bares.</summary>
        public bool Shows(string moment, Patch patch)
        {
            var from = patch.Direction ?? patch.Taken;
            // An edge may lie elsewhere by a millimetre. That is much of a tiny place, so for those the whole spot counts, and the sides from above and level alike.
            bool tiny = patch.AreaMm2 < Tiny;
            var views = skin[moment].Where(v => from == null || v.From == null || Math.Abs((from.Yaw - v.From.Yaw + 540) % 360 - 180) <= 20).ToList();
            // From above one looks into a stocking. A photograph from high above has no side near it.
            if (!tiny && views.Where(v => from == null || v.From == null || Math.Abs(from.Pitch - v.From.Pitch) <= 10).ToList() is { Count: > 0 } level) views = level;
            int all = 0, shown = 0;
            for (int i = 0; i < patch.Skin.Length; i++)
            {
                int own = patch.Eighths.Length == 0 ? 255 : patch.Eighths[i], there = 0;
                foreach (var view in views)
                    if (Array.BinarySearch(view.Spots, patch.Skin[i]) is >= 0 and var at) there |= view.Eighths.Length == 0 ? 255 : view.Eighths[at];
                all += tiny ? 1 : BitOperations.PopCount((uint)own);
                shown += tiny ? Math.Sign(there) : BitOperations.PopCount((uint)(own & there));
            }
            return all > 0 && shown * 2 >= all;
        }
    }

    /// <summary>One patch, from one side of one moment, and what the other version says about that skin there.</summary>
    sealed record Find(Shot Shot, Patch Patch, string Change, string Reason = "")
    {
        public bool Before => Shot.Before;
        public string Moment => Shot.Moment;
        public (bool, string, Direction?) View => (Before, Patch.Direction == null ? Shot.Picture : "", Patch.Direction);
    }

    /// <summary>One opening in one moment: patches that show the same skin, in one version or in both. Sizes and words are only
    /// compared within one of these. What lies near it or shows in another moment is another one.</summary>
    sealed class Opening
    {
        readonly List<Find> finds;
        public string Reason = "";
        public Opening(IEnumerable<Find> finds) => this.finds = [.. finds.OrderByDescending(f => f.Patch.AreaMm2)];
        public IReadOnlyList<Find> Finds => finds;
        public string Moment => finds[0].Moment;
        public Patch Largest => finds[0].Patch;
        public int[] Spots => [.. finds.SelectMany(f => f.Patch.Skin).Distinct()];
        public Find? Of(bool version) => finds.Find(f => f.Before == version);
        public double Area(bool version) => Of(version)?.Patch.AreaMm2 ?? 0;
        /// <param name="around">Those beside it, which may be more of the same opening seen from other sides.</param>
        public Sighting? Sight(bool version, IEnumerable<Opening>? around = null) => Of(version) == null ? null
            : Seen([.. finds.Concat((around ?? []).SelectMany(o => o.finds)).Where(f => f.Before == version).Select(f => (f.Shot, f.Patch))]);
        public void Add(Find find) => finds.Insert(finds.TakeWhile(f => f.Patch.AreaMm2 >= find.Patch.AreaMm2).Count(), find);
    }

    /// <param name="Openings">Those within 30 mm of each other, the largest first. The line gives the size of the largest.</param>
    sealed record Line(string Change, List<Opening> Openings)
    {
        public readonly List<string> Reasons = [];
        public Sighting? Before = Openings[0].Sight(true, Openings.Skip(1)), After = Openings[0].Sight(false, Openings.Skip(1));
        /// <summary>The line that it lies beside.</summary>
        public Line? Beside;
        public Entry Entry => new(Change, Before, After, string.Join("; ", Reasons));
        public double Area => Openings[0].Largest.AreaMm2;
        public IEnumerable<Patch> Patches => Openings.SelectMany(o => o.Finds).Select(f => f.Patch);
        public bool Near(Opening other) => Patches.Any(p => GapMap.Same(p, other.Largest));
    }

    static int[] Eighths(Patch patch) => patch.Eighths.Length == 0 ? [.. Enumerable.Repeat(255, patch.Skin.Length)] : [.. patch.Eighths.Select(e => (int)e)];
    static int Squares(Patch patch) => Eighths(patch).Sum(e => BitOperations.PopCount((uint)e));
    static Dictionary<int, int> Skin(IEnumerable<Patch> patches)
    {
        Dictionary<int, int> skin = [];
        foreach (var patch in patches)
            foreach (var (spot, eighths) in patch.Skin.Zip(Eighths(patch))) skin[spot] = skin.GetValueOrDefault(spot) | eighths;
        return skin;
    }
    static int Shared(Dictionary<int, int> skin, Patch patch) => patch.Skin.Zip(Eighths(patch)).Sum(s => BitOperations.PopCount((uint)(skin.GetValueOrDefault(s.First) & s.Second)));
    /// <summary>One of them lies mostly inside the other one.</summary>
    static bool Mostly(Patch a, Patch b) => Math.Min(Squares(a), Squares(b)) is > 0 and var smaller && Shared(Skin([a]), b) * 2 >= smaller;
    /// <summary>What shares a spot of skin, also through a third one.</summary>
    static List<List<T>> Joined<T>(IEnumerable<T> items, Func<T, Patch> patch)
    {
        List<(List<T> Items, HashSet<int> Skin)> all = [];
        foreach (var item in items)
        {
            var spots = patch(item).Skin;
            var own = all.Where(o => o.Skin.Overlaps(spots)).ToList();
            all.RemoveAll(own.Contains);
            all.Add(([.. own.SelectMany(o => o.Items), item], [.. own.SelectMany(o => o.Skin), .. spots]));
        }
        return [.. all.Select(o => o.Items)];
    }
    static List<Opening> Openings(IEnumerable<Find> finds) => [.. finds.GroupBy(f => f.Moment).SelectMany(m => Joined(m, f => f.Patch)).Select(g => new Opening(g))];
    /// <summary>From the same side or the next one. On cloth that stands off, a hole shows other skin from further round, and that may be the skin behind the hole beside it.</summary>
    static bool Facing(Patch a, Patch b) => (a.Direction ?? a.Taken, b.Direction ?? b.Taken) is not ({ } one, { } two) || Math.Abs((one.Yaw - two.Yaw + 540) % 360 - 180) <= 20;
    /// <summary>The same skin, and in no view beside the other one, but for a crumb: that is the same opening from further round.</summary>
    static bool FurtherRound(Opening a, Opening b)
    {
        static IEnumerable<(bool, string, Direction?)> Views(Opening o) => o.Finds.Where(f => f.Patch.AreaMm2 >= Tiny).Select(f => f.View);
        return a.Moment == b.Moment && a.Spots.Intersect(b.Spots).Any() && !Views(a).Intersect(Views(b)).Any();
    }
    /// <summary>Follows each opening from side to side, and from one version to the other. Two patches of one view stay two openings,
    /// and the pairs that are most alike come first.</summary>
    static List<List<Find>> Followed(IEnumerable<Find> finds) => [.. finds.GroupBy(f => f.Moment).SelectMany(moment =>
    {
        Find[] all = [.. moment];
        var skin = all.Select(f => Skin([f.Patch])).ToArray();
        int[] squares = [.. all.Select(f => Squares(f.Patch))];
        var at = all.SelectMany((f, i) => f.Patch.Skin.Select(spot => (spot, i))).ToLookup(s => s.spot, s => s.i);
        List<(double Alike, int One, int Two)> pairs = [];
        for (int i = 0; i < all.Length; i++)
            foreach (int j in all[i].Patch.Skin.SelectMany(spot => at[spot]).Where(j => j > i).Distinct())
                if (Facing(all[i].Patch, all[j].Patch) && Shared(skin[i], all[j].Patch) is var shared && shared > 0 && shared * 2 >= Math.Min(squares[i], squares[j]))
                    pairs.Add((shared / (double)(squares[i] + squares[j] - shared), i, j));
        var groups = Enumerable.Range(0, all.Length).Select(i => new List<int> { i }).ToArray();
        foreach (var (_, one, two) in pairs.OrderByDescending(p => p.Alike).ThenBy(p => p.One).ThenBy(p => p.Two))
        {
            var (a, b) = (groups[one], groups[two]);
            if (a == b || a.Select(i => all[i].View).Intersect(b.Select(i => all[i].View)).Any()) continue;
            a.AddRange(b);
            foreach (int i in b) groups[i] = a;
        }
        return groups.Distinct().Select(g => g.Select(i => all[i]).ToList());
    })];
    /// <summary>The second time, two places with skin in common are one.</summary>
    static List<List<Opening>> Places(IEnumerable<Opening> openings) => [.. Group(Group(openings, o => o.Largest, o => o.Spots), g => g[0].Largest, g => [.. g.SelectMany(o => o.Spots).Distinct()])
        .Select(places => places.SelectMany(p => p).OrderByDescending(o => o.Largest.AreaMm2).ToList())];
    /// <summary>A slit of 1 mm that lies a few millimetres further on shows other skin. A wide hole beside a mended one doesn't lie within 4 mm of it.</summary>
    static bool Moved(Opening a, Opening b)
    {
        static bool Along(Patch patch, Opening other)
        {
            HashSet<int> there = [.. other.Finds.Select(f => f.Patch).Where(p => Facing(p, patch)).SelectMany(p => p.Skin)];
            return patch.Skin.Count(s => Enumerable.Range(0, 27).Any(n => there.Contains(s + ((n / 9 - 1) << 20) + ((n / 3 % 3 - 1) << 10) + n % 3 - 1))) * 2 >= patch.Skin.Length;
        }
        return a.Moment == b.Moment && Math.Max(a.Largest.AreaMm2, b.Largest.AreaMm2) <= 2 * Math.Min(a.Largest.AreaMm2, b.Largest.AreaMm2) && Along(a.Largest, b) && Along(b.Largest, a);
    }

    /// <summary>What one version recorded in one moment.</summary>
    sealed class Recorded(IEnumerable<Shot> shots, bool version, string moment)
    {
        readonly List<Shot> shots = [.. shots.Where(s => s.Before == version && s.Moment == moment)];
        // Only one of the pictures has the sides.
        public List<(Shot Shot, Patch Patch)> Patches => field ??= [.. shots.SelectMany(s => s.Patches.Select(p => (s, p))).DistinctBy(p => p.p, ReferenceEqualityComparer.Instance)];
        public List<(IReadOnlyDictionary<string, string> Meshes, Patch Patch)> Aside => field ??= [.. shots.Where(s => s.Round != null)
            .SelectMany(s => s.Round!.Unjudged.Select(p => (s.Round.Meshes, p))).DistinctBy(p => p.p, ReferenceEqualityComparer.Instance)];
        public Dictionary<int, int> Open => field ??= Skin(Patches.Select(p => p.Patch));
        readonly Dictionary<int, Dictionary<int, int>> from = [];
        public Dictionary<int, int> OpenFrom(Patch patch) => (patch.Direction ?? patch.Taken) is not { } side ? Open
            : from.TryGetValue(side.Yaw, out var known) ? known : from[side.Yaw] = Skin(Patches.Select(p => p.Patch).Where(p => Facing(p, patch)));
        public Dictionary<int, int> AsideSkin => field ??= Skin(Aside.Select(p => p.Patch));
        public List<(Shot Shot, Patch Patch)> BareAtRest => field ??= [.. shots.SelectMany(s => s.BareAtRest.Select(p => (s, p))).DistinctBy(p => p.p, ReferenceEqualityComparer.Instance)];
        public string Missing => shots.Count == 0 ? $"no picture of {moment}" : shots.Any(s => s.Measured) ? "" : shots[0].AllRoundNotMeasured is { Length: > 0 } why ? why : "not measured from all round";
        public IReadOnlyDictionary<string, string> Meshes => shots.Find(s => s.Round != null)?.Round!.Meshes ?? new Dictionary<string, string>();
        /// <summary>The skin of one slit shows in several patches: its ends, and the same part from other sides.</summary>
        public (HashSet<int> Skin, double Area) Slit(Patch patch) => (slits ??= Joined(Patches, p => p.Patch)
            .Select(g => (Skin: g.SelectMany(p => p.Patch.Skin).ToHashSet(), Area: g.Max(p => p.Patch.AreaMm2), g))
            .SelectMany(s => s.g.Select(p => (p.Patch, s.Skin, s.Area))).ToDictionary(s => s.Patch, s => (s.Skin, s.Area), (IEqualityComparer<Patch>)ReferenceEqualityComparer.Instance))[patch];
        Dictionary<Patch, (HashSet<int> Skin, double Area)>? slits;
    }

    internal static Summary Combine(IEnumerable<Shot> shots, IEnumerable<Shot>? everything = null)
    {
        var all = shots.ToList();
        var whole = everything?.ToList() ?? all;
        bool compare = all.Any(s => s.Before);
        bool[] both = [true, false];
        var absent = both.ToDictionary(b => b, b => all.Where(s => s.Before == b).SelectMany(s => s.Absent ?? []).ToHashSet());
        // Without the shoes in one version, their openings can't be compared.
        var missing = all.Where(s => s.AllRoundNotMeasured != "" || compare && s.Absent?.Except(absent[!s.Before]).Any() == true).ToList();
        var open = both.ToDictionary(b => b, b => OpenWork(whole, b));
        var kept = all.Select(s => s with { View = s.View.Exclude(open[s.Before]), Round = s.Round?.Exclude(open[s.Before]) }).ToList();
        Aside[] beside = [.. both.SelectMany(b => Beside(all.Where(s => s.Before == b), whole, compare, open[b]))];
        string[] incomplete = [.. missing.Select(s => s.Picture)];
        if (!compare) return new(incomplete, [.. Group(kept.SelectMany(Sightings), p => p.Largest, p => p.Skin).Select(g => new Entry(null, null, g[0]))], beside, [], []);

        var known = both.ToDictionary(b => b, b => new Known(kept.Where(s => s.Before == b)));
        var recorded = kept.Select(s => s.Moment).Distinct().SelectMany(m => both.Select(b => (b, m))).ToDictionary(k => k, k => new Recorded(kept, k.b, k.m));
        var lines = Compared([.. recorded.Values.SelectMany(r => r.Patches.Select(p => Judged(p.Shot, p.Patch, recorded, known, absent[!p.Shot.Before], open)))], recorded, known, open);
        AtRest[] rest = [.. new[] { false, true }.SelectMany(b => RestOnly(kept, known[!b], b, lines))];
        // A line that lies beside another one comes right after it, and what one side alone shows comes last.
        var ordered = lines.Where(l => l.Beside == null).Select(l => lines.Where(o => o.Beside == l).OrderByDescending(o => o.Area).Prepend(l).ToList()).OrderByDescending(g => g.Max(l => l.Area)).SelectMany(g => g);
        return new(incomplete, [.. ordered.Select(l => l.Entry).OrderBy(e => e.Change == "Glimpse")], beside, rest,
            [.. new[] { false, true }.Select(b => Between(kept, known[!b], b, open[b])).OfType<Apart>()]);
    }

    static string Open(Patch patch, IReadOnlyDictionary<string, string> meshes, bool version, Dictionary<string, int> open) =>
        patch.Meshes.Where(open.ContainsKey).ToArray() is { Length: > 0 } names
            ? $"open work in {Build(version)}: {Listed([.. names.Select(m => Named(m, meshes))])}" : $"it lies between models for different people in {Build(version)}";

    /// <summary>Each patch by itself. Judging only the largest one of a place hides a new hole beside an old one.</summary>
    static Find Judged(Shot shot, Patch patch, Dictionary<(bool, string), Recorded> recorded, Dictionary<bool, Known> known, HashSet<string> absent, Dictionary<bool, Dictionary<string, int>> open)
    {
        bool other = !shot.Before;
        var there = recorded[(other, shot.Moment)];
        Find Not(string why) => new(shot, patch, "Not compared", why);
        if (patch.Meshes.Select(m => m.Split('.')[0]).Where(absent.Contains).Distinct().ToArray() is { Length: > 0 } slots)
            return Not($"{Sight.Said(slots)} see-through, hidden or unmatched in {Build(other)}");
        // Seen from the next side, the same opening may show more of its skin. From further round, another one may.
        bool opening = Shared(there.OpenFrom(patch), patch) * 2 >= Squares(patch), shows = opening || known[other].Shows(shot.Moment, patch);
        if (opening || shows && patch.Skin.Any(there.Open.ContainsKey)) return new(shot, patch, "Both");
        if (there.Missing != "") return Not($"{there.Missing} in {Build(other)}");
        // Numbers change between builds. The slot and the material don't.
        static HashSet<string> Named(Patch p, IReadOnlyDictionary<string, string> meshes) => [.. p.Meshes.Select(m => $"{m.Split('.')[0]} {meshes.GetValueOrDefault(m, "")}")];
        var slit = recorded[(shot.Before, shot.Moment)].Slit(patch);
        var own = Named(patch, recorded[(shot.Before, shot.Moment)].Meshes);
        // A quarter of it may be what is left of the opening.
        if (shot.Before && !shows && Shared(there.AsideSkin, patch) * 4 >= Squares(patch) && there.Aside.Where(u => Shared(Skin([u.Patch]), patch) > 0).OrderByDescending(u => u.Patch.AreaMm2).FirstOrDefault() is { Patch: not null } left)
            return Not(Open(left.Patch, left.Meshes, other, open[other]));
        // A hole of a net says nothing of a much larger one that shares a spot with it.
        if (there.Aside.FirstOrDefault(u => u.Patch.AreaMm2 * 2 >= slit.Area && (slit.Skin.Overlaps(u.Patch.Skin) || !shows && Near(u.Patch, patch) && own.Overlaps(Named(u.Patch, u.Meshes)))) is { Patch: { } aside } unjudged)
            return Not(Open(aside, unjudged.Meshes, other, open[other]));
        return new(shot, patch, shows ? "Both" : other ? "New" : "Gone");
    }

    static List<Line> Compared(List<Find> finds, Dictionary<(bool, string), Recorded> recorded, Dictionary<bool, Known> known, Dictionary<bool, Dictionary<string, int>> open)
    {
        var followed = Followed(finds.Where(f => f.Change != "Not compared"));
        var both = followed.SelectMany(o => o).Where(f => f.Change == "Both").ToHashSet<Find>(ReferenceEqualityComparer.Instance);
        var only = new[] { true, false }.ToDictionary(lacking => lacking, lacking => followed.Select(o => o.Where(f => f.Change == (lacking ? "New" : "Gone")).ToList()).Where(o => o.Count > 0).Select(o => new Opening(o)).ToList());
        // The sides from which the other version shows this opening too. What has no counterpart there may be a part of it from any side.
        List<Find> Within(IReadOnlyList<Find> opening)
        {
            var own = opening.ToHashSet<Find>(ReferenceEqualityComparer.Instance);
            var whole = Skin(own.Select(f => f.Patch));
            List<Find> within = [];
            foreach (var other in followed.Where(o => o[0].Moment == opening[0].Moment))
                if (other.All(f => f.Before == opening[0].Before)) within.AddRange(other.Where(f => both.Contains(f) && Shared(whole, f.Patch) * 2 >= Squares(f.Patch)));
                else if (other.Any(own.Contains)) within.AddRange(other.Where(both.Contains));
            return within;
        }
        List<Opening> same = [];
        void Join(IEnumerable<Find> opening, List<Find> within, string reason = "")
        {
            same.Add(new(opening.Concat(within)) { Reason = reason });
            both.ExceptWith(within);
        }
        foreach (var now in only[true].OrderByDescending(o => o.Largest.AreaMm2).ToList())
            if (only[false].Where(then => Moved(now, then)).MinBy(o => Vector3.DistanceSquared(o.Largest.RestMm, now.Largest.RestMm)) is { } then)
            {
                Join(now.Finds.Concat(then.Finds), [.. Within(now.Finds), .. Within(then.Finds)], "it moved, so it shows the skin beside it");
                only[true].Remove(now);
                only[false].Remove(then);
            }
        // An opening that became smaller isn't gone, and one that grew by less than its own size isn't new.
        foreach (bool lacking in new[] { true, false })
            foreach (var opening in only[lacking].ToList())
                if (Within(opening.Finds) is var within && within.Any(f => f.Before == lacking && (!lacking || f.Patch.AreaMm2 * 2 >= opening.Largest.AreaMm2)))
                {
                    // From one side it may read New and from the next one Gone.
                    var group = followed.First(o => o.Contains(opening.Finds[0]));
                    var rest = only[!lacking].Where(o => o.Finds.Any(group.Contains)).ToList();
                    Join(opening.Finds.Concat(rest.SelectMany(o => o.Finds)), within);
                    only[lacking].Remove(opening);
                    only[!lacking].RemoveAll(rest.Contains);
                }
        // An opening that both have shows a little more of itself from further round. That is no second one.
        foreach (bool lacking in new[] { true, false })
            foreach (var opening in only[lacking].ToList())
                if (followed.Find(g => !g.Contains(opening.Finds[0]) && !only[lacking].Any(o => o.Finds.Any(g.Contains)) && new Opening(g) is var whole && whole.Area(true) > 0 && whole.Area(false) > 0
                    && whole.Area(!lacking) > whole.Area(lacking) && whole.Area(!lacking) > opening.Largest.AreaMm2 && FurtherRound(opening, whole)) is { } more)
                {
                    only[lacking].Remove(opening);
                    if (same.Find(o => o.Finds.Any(more.Contains)) is { } joined) opening.Finds.ToList().ForEach(joined.Add);
                    else { more.AddRange(opening.Finds); both.UnionWith(opening.Finds); }
                }
        List<Line> lines = [];
        foreach (bool lacking in new[] { true, false })
            foreach (var place in Places(only[lacking]))
            {
                bool near = both.Any(f => place.Any(o => Same(f.Patch, o.Largest))) || same.Any(s => place.Any(o => Same(s.Largest, o.Largest)));
                // The edge of an opening lies elsewhere by a millimetre.
                if (place[0].Largest.AreaMm2 < Tiny && (near || lines.Any(l => l.Change != "Glimpse" && l.Near(place[0])))) continue;
                var seen = place.SelectMany(o => o.Finds).ToList();
                HashSet<int> skin = [.. seen.SelectMany(f => f.Patch.Skin)];
                // Another side may show the same opening as bare at rest: a little more or less of it was covered.
                var also = seen.Select(f => f.Shot).Distinct().SelectMany(s => s.BareAtRest.Where(p => skin.Overlaps(p.Skin) && !known[lacking].Shows(s.Moment, p)).Select(p => (s.Moment, p)));
                bool glimpse = Glimpse(seen.Select(f => (f.Moment, f.Patch)).Concat(also), eachMoment: near);
                if (glimpse)
                {
                    lines.Add(new("Glimpse", place));
                    continue;
                }
                // What was there already belongs to this line, not to one of its own.
                List<(Opening Own, Opening Whole, Opening? Was)> all = [];
                foreach (var opening in place)
                {
                    var inside = Within(opening.Finds);
                    Opening? was = lacking && inside.Any(f => f.Before) ? new(inside.Where(f => f.Before)) : null;
                    // The side that shows most of it may be one from which the other version shows some of it.
                    var after = inside.Where(f => !f.Before && lacking).ToList();
                    bool larger = was != null && after.Any(f => f.Patch.AreaMm2 > Math.Max(opening.Largest.AreaMm2, 2 * was.Largest.AreaMm2));
                    all.Add((opening, larger ? new(opening.Finds.Concat(after)) : opening, was));
                    // Much more of it from sides where the other version shows that skin too, though not as an opening: that is a line of its own.
                    if (was != null || !inside.Any(f => f.Patch.AreaMm2 > 2 * opening.Largest.AreaMm2)) both.ExceptWith(inside);
                }
                all = [.. all.OrderByDescending(o => o.Whole.Largest.AreaMm2)];
                var (most, _, before) = all[0];
                Line line = new(lacking ? "New" : "Gone", [.. all.Select(o => o.Whole)]);
                if (before != null) line.Before = before.Sight(true);
                lines.Add(line);
                string[] later = [.. place.Select(o => o.Moment).Where(m => m != most.Moment).Distinct()];
                if (later.Length > 0) line.Reasons.Add($"also in {Listed(later)}");
                var beside = all.Skip(1).Where(o => o.Own.Moment == most.Moment && o.Whole.Largest.AreaMm2 >= Tiny && !FurtherRound(o.Own, most)).ToList();
                if (beside.Find(o => o.Was != null) is { Was: { } small } grown) line.Reasons.Add($"another one there went from {Size(small.Largest)} to {Size(grown.Whole.Largest)}");
                if (beside.Find(o => o.Was == null) is { Own: not null } more) line.Reasons.Add($"more of it or another one within {SamePlaceMm} mm, up to {Size(more.Whole.Largest)}");
                string[] openIn = [.. both.Where(f => f.Before == lacking && f.Moment != most.Moment && !later.Contains(f.Moment) && Mostly(f.Patch, most.Largest)).Select(f => f.Moment).Distinct()];
                if (openIn.Length > 0) line.Reasons.Add($"{Build(lacking)} has it open in {Listed(openIn)}");
            }
        same.AddRange(followed.Select(o => o.Where(both.Contains).ToList()).Where(o => o.Count > 0).Select(o => new Opening(o)));
        foreach (var opening in same)
            foreach (bool version in new[] { true, false })
            {
                // One version may have the same opening at rest too, and then it is no opening of the pose there.
                double size = opening.Area(!version);
                var (own, other) = (recorded[(version, opening.Moment)], recorded[(!version, opening.Moment)]);
                var rest = own.BareAtRest.Where(r => r.Patch.AreaMm2 > opening.Area(version) && opening.Finds.Any(f => f.Before != version && Facing(r.Patch, f.Patch) && Mostly(r.Patch, f.Patch))
                    && !other.BareAtRest.Any(o => o.Patch.AreaMm2 * 2 >= r.Patch.AreaMm2 && Mostly(o.Patch, r.Patch))).ToList();
                if (rest.Count == 0) continue;
                // A bare thigh may take it in, and then the two sizes say nothing of each other.
                bool alike = rest.Max(r => r.Patch.AreaMm2) <= 2 * size;
                if (alike) rest.ForEach(r => opening.Add(new(r.Shot, r.Patch, "Both")));
                opening.Reason = alike ? $"open at rest too in {Build(version)}" : $"part of a larger opening in {Build(version)}, which is there at rest too";
            }
        // One that only this version shows from its side says less than one with two sizes.
        var shared = Places(same).Select(g => new Line("Both", [.. g.OrderByDescending(o => o.Area(true) > 0 && o.Area(false) > 0 && o.Largest.AreaMm2 * 2 >= g[0].Largest.AreaMm2)])).ToList();
        foreach (var line in shared)
        {
            var first = line.Openings[0];
            if (first.Reason != "") line.Reasons.Add(first.Reason);
            else if (line.Before == null || line.After == null) line.Reasons.Add($"{Build(line.Before == null)} shows this skin too, under 1 mm² or in a larger opening");
            // The line gives the size of one of them. Another one beside it, or the same in another moment, may have changed more.
            double told = first.Area(false);
            // Its skin is bare in the other version too, and a small closed rest of it is all that has an edge there.
            string Torn(Opening o, string word) => o.Reason != "" ? "" : string.Concat(new[] { true, false }.Where(version => o.Area(!version) > 0 && o.Of(version) is { Change: "Both", Patch: { AreaMm2: >= 10 } patch }
                && Shared(recorded[(!version, o.Moment)].OpenFrom(patch), patch) * 2 < Squares(patch)).Select(version => $"{word}{Build(!version)} shows most of those {Size(o.Of(version)!.Patch)} outside this opening, in a larger one or past an edge"));
            if (Torn(first, "") is { Length: > 0 } torn) line.Reasons.Add(torn);
            string Which(Opening o) => o.Moment != first.Moment && Mostly(o.Largest, first.Largest) ? "it" : "another one there";
            var others = line.Openings.Skip(1).Where(o => !FurtherRound(o, first)).ToList();
            var changed = others.Where(o => o.Area(true) > 0 && o.Area(false) > 0 && Math.Abs(o.Area(true) - o.Area(false)) is var by
                && Math.Max(o.Area(true), o.Area(false)) is var size && (by >= 10 && by * 3 >= size || by >= 25 && by * 10 >= size)).ToList();
            foreach (bool grew in new[] { true, false })
                if (changed.Where(o => o.Area(false) > o.Area(true) == grew).MaxBy(o => Math.Abs(o.Area(true) - o.Area(false))) is { } most) Tell(most);
            // What became smaller may lie beside a larger one that is still open.
            if (others.Where(o => o.Area(true) > 0 && o.Area(false) >= 10 && o.Area(false) > told).MaxBy(o => o.Area(false)) is { } still) Tell(still);
            // The other version may have no edge round it any more.
            foreach (bool version in new[] { false, true })
                if (others.Where(o => o.Area(version) >= 10 && o.Area(!version) == 0 && !Glimpse(o.Finds.Select(f => (f.Moment, f.Patch)))).MaxBy(o => o.Area(version)) is { } alone)
                    line.Reasons.Add($"{Which(alone)} has {Size(alone.Of(version)!.Patch)} in {alone.Moment} of {Build(version)}, "
                        + (alone.Reason != "" ? alone.Reason : $"and {Build(!version)} shows that skin under 1 mm² or in a larger opening"));
            void Tell(Opening one)
            {
                line.Reasons.Add(Which(one) + (changed.Contains(one) ? $" went from {Size(one.Of(true)!.Patch)} to {Size(one.Of(false)!.Patch)}" : $" stays at {Size(one.Of(false)!.Patch)}") + $" in {one.Moment}{Torn(one, ", and ")}");
                others.Remove(one);
                told = Math.Max(told, one.Area(false));
            }
        }
        foreach (var line in lines)
        {
            // Lines beside this one stand after it, so it stands beside no other.
            var near = shared.Concat(lines.TakeWhile(l => l != line).Where(l => l.Change != "Glimpse" && l.Beside == null)).FirstOrDefault(l => line.Openings.Any(l.Near));
            if (near == null) continue;
            line.Reasons.Add(line.Change == "Glimpse" ? "beside another place" : "beside the place before it");
            if (line.Change != "Glimpse") line.Beside = near;
        }
        lines.InsertRange(0, shared);
        foreach (var line in lines.Where(l => l.Change is "Both" or "Gone"))
        {
            HashSet<int> skin = [.. line.Openings[0].Spots];
            List<(IReadOnlyDictionary<string, string> Meshes, Patch Patch)> Aside(bool version) => [.. recorded[(version, line.Openings[0].Moment)].Aside.Where(u => skin.Overlaps(u.Patch.Skin))];
            foreach (var (version, place) in new[] { (true, line.Before), (false, line.After) })
                if (Aside(!version).Count == 0 && Aside(version).Where(u => u.Patch.AreaMm2 > (place?.Largest.AreaMm2 ?? 0)).OrderByDescending(u => u.Patch.AreaMm2).FirstOrDefault() is { Patch: { } larger } part)
                    line.Reasons.Add($"{Size(larger)} there is {Open(larger, part.Meshes, version, open[version])}");
        }
        lines.AddRange(finds.Where(f => f.Change == "Not compared").GroupBy(f => (f.Before, f.Reason)).SelectMany(g => Places(Openings(g)).Select(p =>
        {
            Line line = new("Not compared", p);
            line.Reasons.Add(g.Key.Reason);
            return line;
        })));
        return lines;
    }

    static Sighting Seen(List<(Shot Shot, Patch Patch)> place)
    {
        var (shot, patch) = place[0];
        var there = place.Where(b => b.Shot.Moment == shot.Moment).Select(b => b.Patch).ToList();
        var around = there.SelectMany(p => p.Pieces.Zip(p.Materials)).DistinctBy(p => p.First).ToArray();
        // Those of all sides are in the axes of the recording that supplied them.
        var camera = patch.Direction == null ? shot.Camera : shot.Round!.Camera;
        return new(shot.Moment, shot.Picture, patch, there.Select(p => p.Direction).OfType<Direction>().Distinct().Count(), [.. around.Select(p => p.First)], Aim(patch, camera))
            { Materials = [.. around.Select(p => p.Second)], Skin = [.. place.SelectMany(p => p.Patch.Skin).Distinct()] };
    }

    /// <summary>The moments that this version measured.</summary>
    static List<Shot> Where(IEnumerable<Shot> shots, bool version, bool measuredIn)
    {
        var there = shots.Where(s => s.Before == measuredIn && s.Measured).Select(s => s.Moment).ToHashSet();
        return [.. shots.Where(s => s.Before == version && there.Contains(s.Moment))];
    }

    /// <summary>Small, and seen from one side only, in one moment and in no picture. Half a degree can hide such a place.</summary>
    /// <param name="eachMoment">Beside another opening the same may happen in several moments.</param>
    static bool Glimpse(IEnumerable<(string Moment, Patch Patch)> seen, bool eachMoment = false)
    {
        var all = seen.ToList();
        var from = all.Select(s => (s.Moment, s.Patch.Direction)).Distinct().ToList();
        return all.All(s => s.Patch.AreaMm2 < 25) && from.All(f => f.Direction != null) && (eachMoment ? from.DistinctBy(f => f.Moment).Count() == from.Count : from.Count == 1);
    }

    /// <summary>The places of all sides, and of the picture: a close photograph can resolve a slit missed by all 36 coarser views.</summary>
    static IEnumerable<Sighting> Sightings(Shot s)
    {
        foreach (var p in s.Round?.Places ?? [])
            yield return new(s.Moment, s.Picture, p.Largest, p.Sides, p.Pieces, p.CameraArguments) { Materials = p.Materials, Skin = p.Skin };
        foreach (var g in Group(s.View.Patches, p => p))
            yield return new(s.Moment, s.Picture, g[0], 0, g[0].Pieces, Aim(g[0], s.Camera)) { Materials = g[0].Materials, Skin = [.. g.SelectMany(p => p.Skin)] };
    }

    static IEnumerable<Aside> Beside(IEnumerable<Shot> shots, List<Shot> whole, bool compare, Dictionary<string, int> open) =>
        shots.SelectMany(Sightings).Where(p => Touches(p.Largest, open)).GroupBy(p => p.Largest.Meshes.First(open.ContainsKey)).Select(g =>
        {
            var worst = whole.Where(s => s.Round != null && s.Before == shots.First().Before).MaxBy(s => s.Round!.OpenWork.GetValueOrDefault(g.Key))!;
            return new Aside(Version(compare, worst.Before), g.Key, worst.Round!.Meshes.GetValueOrDefault(g.Key, ""), worst.Moment,
                [.. Group(g, p => p.Largest, p => p.Skin).Select(p => p[0])]);
        });

    /// <summary>Openings that are there at rest too, such as a sleeve that is too short, where the other version covers that skin.</summary>
    /// <param name="lines">What is in the list already.</param>
    static IEnumerable<AtRest> RestOnly(List<Shot> shots, Known other, bool before, List<Line> lines)
    {
        var told = lines.Select(l => (Line: l, Skin: l.Openings.SelectMany(o => o.Finds).Where(f => f.Before == before).SelectMany(f => f.Patch.Skin).ToHashSet())).ToList();
        // A line says nothing of a sleeve that is too short beside its place.
        var bare = Where(shots, before, measuredIn: !before).SelectMany(s => s.BareAtRest.Where(p => !other.Shows(s.Moment, p)).Select(p => (Shot: s, Patch: p)))
            .ToLookup(b => told.Find(o => b.Patch.Skin.Count(o.Skin.Contains) * 2 >= b.Patch.Skin.Length).Line);
        // Whoever reads a new opening looks for the pose that opened it. The model may have it too, or its cloth hangs that far off.
        foreach (var line in lines.Where(l => l.Change == (before ? "Gone" : "New")))
            if (bare[line].Select(b => b.Patch).MaxBy(p => p.AreaMm2) is { } most && most.AreaMm2 >= Math.Max(Tiny, line.Area / 10))
                line.Reasons.Add($"no cloth within 15 mm at rest either, {Size(most)}{(most.Direction is { } d ? $" from {From(d)}" : "")}");
        return Group(bare[null!], b => b.Patch).Select(g => new AtRest(Version(true, before), Seen(g), Glimpse(g.Select(b => (b.Shot.Moment, b.Patch)))));
    }

    /// <summary>Openings that aren't judged because their models are made for different people, where the other version covers that skin.</summary>
    static Apart? Between(List<Shot> shots, Known other, bool before, Dictionary<string, int> open)
    {
        var places = Group(Where(shots, before, measuredIn: !before).Where(s => s.Round != null).SelectMany(s => s.Round!.Unjudged
            .Where(p => p.AreaMm2 >= Tiny && !Touches(p, open) && !other.Shows(s.Moment, p)).Select(p => (Shot: s, Patch: p))), p => p.Patch);
        return places.Count == 0 ? null : new(Version(true, before), [.. places.SelectMany(g => g).SelectMany(p => p.Shot.Round!.Apart).Distinct().Order().Select(a => $"{Sight.Said([a.Item1])} and {Sight.Said([a.Item2])}")],
            [.. places.Select(Seen)]);
    }

    /// <summary>What was left out as open work in each moment, with the largest opening at it.</summary>
    static OpenMesh[] OpenMeshes(IEnumerable<Shot> shots, bool compare, Func<Shot, Patch, bool>? which = null) => [.. shots.Where(s => s.Round != null).SelectMany(s => s.Round!.OpenWork.Select(m =>
    {
        var largest = s.Round.Unjudged.Where(p => p.Meshes.Contains(m.Key) && which?.Invoke(s, p) != false)
            .OrderBy(p => p.Direction == null).ThenByDescending(p => p.AreaMm2).FirstOrDefault();
        return new OpenMesh(Version(compare, s.Before), s.Moment, m.Key, s.Round.Meshes.GetValueOrDefault(m.Key, ""), m.Value, largest == null ? null :
            new(s.Moment, s.Picture, largest, 0, largest.Pieces, largest.Direction == null ? null : Aim(largest, s.Round.Camera)) { Materials = largest.Materials });
    }))];

    /// <summary>A damaged seam can make the whole mesh of a cuff open work. Then its new opening is in no list, so say it here.
    /// Numbers change between builds. The slot and the material don't.</summary>
    /// <returns>Meshes that are open work in this version only, and those of both, each with the largest opening that the other version covers.</returns>
    internal static (OpenMesh[] Alone, OpenMesh[] Both) OpenIn(List<Shot> shots, bool before)
    {
        var other = new Known(shots.Where(s => s.Before != before));
        static string Key(OpenMesh m) => $"{m.Mesh.Split('.')[0]} {m.Material}";
        List<OpenMesh> Meshes(bool version, Func<Shot, Patch, bool>? which) => [.. OpenMeshes(Where(shots, version, measuredIn: !version), true, which)
            .GroupBy(m => m.Mesh).Select(g => g.OrderByDescending(m => m.Largest?.Largest.AreaMm2 ?? 0).First() with { Openings = g.Max(m => m.Openings) })];
        var there = Meshes(!before, null).GroupBy(Key).ToDictionary(g => g.Key, g => g.Select(m => m.Mesh).ToList());
        List<OpenMesh> alone = [], both = [];
        foreach (var group in Meshes(before, (s, p) => !other.Shows(s.Moment, p)).GroupBy(Key))
        {
            var pairs = there.GetValueOrDefault(group.Key, []);
            var ordered = group.OrderByDescending(m => pairs.Contains(m.Mesh)).ThenBy(m => m.Largest?.Largest.AreaMm2 ?? 0).ToList();
            both.AddRange(ordered.Take(pairs.Count));
            alone.AddRange(ordered.Skip(pairs.Count));
        }
        return ([.. alone], [.. both]);
    }

    public static string Count(int n) => $"{n} place{(n == 1 ? "" : "s")}";
    static string Named(string mesh, string material) => material == "" ? mesh : $"{mesh} ({material})";
    static string Named(string mesh, IReadOnlyDictionary<string, string> materials) => Named(mesh, materials.GetValueOrDefault(mesh, ""));
    public static string Listed(string[] names) => names.Length switch
    {
        0 => "", 1 => names[0], <= 3 => $"{string.Join(", ", names[..^1])} and {names[^1]}", _ => $"{string.Join(", ", names.Take(3))} and {names.Length - 3} more"
    };
    static string Where(Patch p, string[] pieces, string[] materials) =>
        $"{Listed([.. pieces.Select((id, i) => i < materials.Length && materials[i] != "" ? $"{id} ({materials[i]})" : id)])}, {Region(p)}";
    static string Region(Patch p) => p.Region.Replace('-', ' ');
    public static string Size(Patch p) => Size(p.AreaMm2, p.InsideMm2);
    static string Size(double area, double inside) => $"{area:#,0.#} mm²" + (inside < .05 ? "" : $" ({area - inside:#,0.#} mm² of skin, {inside:#,0.#} mm² where one looks inside)");
    static string From(Direction d) => $"{d.Yaw}°{(d.Pitch == 0 ? "" : $" and {d.Pitch}° above")}";

    public static string Detail(Place place) => Detail(place.Largest, place.Sides, place.Pieces, place.Materials);
    static string Detail(Sighting s) => Detail(s.Largest, s.Sides, s.Pieces, s.Materials);
    static string Detail(Patch p, int sides, string[] pieces, string[] materials) => p.Direction is { } d
        ? $"{Where(p, pieces, materials)}   up to {Size(p)} from {From(d)}, seen from {sides} of {GapMap.Sides} sides"
        : $"{Where(p, pieces, materials)}, {Size(p)} at {p.X}, {p.Y}";
    /// <summary>One place in a picture. It may show in several patches.</summary>
    public static string Detail(List<Patch> place) => $"{Where(place[0], place[0].Pieces, place[0].Materials)}, {Size(place.Sum(p => p.AreaMm2), place.Sum(p => p.InsideMm2))}{At(place)}";
    /// <summary>The same for the panel in the picture, which has less room.</summary>
    public static string Short(List<Patch> place) => $"{Region(place[0])}, {place.Sum(p => p.AreaMm2):#,0.#} mm²"
        + (place.Sum(p => p.InsideMm2) is >= .05 and var inside ? $" ({inside:#,0.#} inside)" : "") + $"{At(place)}   {string.Join(" ", place[0].Pieces.Take(2))}";
    static string At(List<Patch> place) => (place.Count == 1 ? "" : $" in {place.Count} patches, the largest") + $" at {place[0].X}, {place[0].Y}";
    /// <summary>Openings that the resting model has as well. They may be meant, or a sleeve is too short.</summary>
    public static string AlsoAtRest(View view) => Group(view.BareAtRest, p => p) is not { Count: > 0 } places ? "" :
        $"Also open at rest: {Count(places.Count)}, the largest {Region(places[0][0])}, {Size(places[0][0])} at {places[0][0].X}, {places[0][0].Y}";
    /// <summary>The same from all round. Bare hands and thighs are among them, so name the largest of each part of the body.</summary>
    public static IEnumerable<string> AlsoAtRest(Round round)
    {
        var places = Group(round.BareAtRest, p => p);
        if (places.Count == 0) yield break;
        var regions = places.Select(g => g[0]).DistinctBy(Region).ToList();
        yield return $"Also open at rest: {Count(places.Count)}, the largest " + string.Join(", ", regions.Take(5).Select(p => $"{Region(p)} {Size(p)} from {From(p.Direction!)}"))
            + (regions.Count > 5 ? $", and {regions.Count - 5} more parts of the body" : "");
        yield return "   " + Aim(regions[0], round.Camera);
    }
    public static string[] NotJudged(IEnumerable<(string, string)> apart) =>
        [.. apart.Select(a => $"{Sight.Said([a.Item1])} and {Sight.Said([a.Item2])} are made for different people, so openings between them are not judged")];
    public static string NotChecked(Round round) =>
        $"Open work and adjoining edges not checked: {string.Join(", ", round.OpenWork.Keys.Order().Select(m => Named(m, round.Meshes)))}";

    public static void Write(string folder, List<Shot> shots, Action<string> report)
    {
        var subjects = shots.GroupBy(s => s.Subject).Select(group => new
        {
            Subject = group.Key,
            Open = group.Any(s => s.Before) ? new[] { false, true }.Select(b => OpenIn([.. group], b)).ToArray() : [],
            Moments = group.GroupBy(s => s.Moment).Select(g => new { Moment = g.Key, Result = Combine(g, group), OpenWork = OpenMeshes(g, group.Any(s => s.Before)) }).ToArray(),
            Overall = Combine(group)
        }).ToArray();
        bool compare = shots.Any(s => s.Before);
        foreach (var subject in subjects)
        {
            if (!compare && subject.Moments.Length == 1) continue;
            var summary = subject.Overall;
            var places = summary.Places;
            string title = subject.Subject.Length == 0 ? "Gaps" : $"{subject.Subject}, Gaps";
            string changes = compare ? "   " + string.Join(", ", new[] { "New", "Gone", "Both", "Not compared", "Glimpse" }.Select(c => (Name: c.ToLowerInvariant(), Count: places.Count(p => p.Change == c)))
                .Where(c => c.Count > 0).Select(c => $"{c.Count} {c.Name}")) : "";
            Console.WriteLine($"{title}   {Count(places.Length)} to look at across {subject.Moments.Length} moment{(subject.Moments.Length == 1 ? "" : "s")}{changes}");
            if (summary.Incomplete.Length > 0) report($"Warning: {title}   Not measured in full. See gaps.json.");
            int typed = 0;
            foreach (var entry in places)
            {
                var place = entry.After ?? entry.Before!;
                string[] notes = [entry is { Before: { } was, After: not null } ? $"before {Size(was.Largest)}" : entry.Change == "Glimpse" ? $"only in {Build(entry.After == null)}" : "", entry.Reason];
                string note = string.Join(", ", notes.Where(n => n != "")) is { Length: > 0 } said ? $"   ({said})" : "";
                string where = place.Largest.Direction == null ? place.Picture : place.Moment;
                Console.WriteLine($"   {entry.Change}   {where}   {Detail(place)}{note}");
                if (typed++ < 3 && place.CameraArguments != null) Console.WriteLine($"      {place.CameraArguments}");
            }
            foreach (var rest in summary.OpenAtRest.Where(r => !r.Glimpse))
                Console.WriteLine($"   Open at rest too, only in {Build(rest.OnlyIn == "before")}   {(rest.Place.Largest.Direction == null ? rest.Place.Picture : rest.Place.Moment)}   {Detail(rest.Place)}");
            if (summary.OpenAtRest.Where(r => r.Glimpse).ToList() is { Count: > 0 } glimpses && glimpses[0].Place.Largest is var brief)
                Console.WriteLine($"   Open at rest too, in one build and from one side only: {Count(glimpses.Count)}, the first {Region(brief)}, {Size(brief)} from {From(brief.Direction!)} in {glimpses[0].Place.Moment} of {Build(glimpses[0].OnlyIn == "before")}");
            foreach (var aside in summary.BesideOpenWork)
                Console.WriteLine($"   Not counted: {Count(aside.Places.Length)} beside {aside.Mesh}{(aside.Material == "" ? "" : $" ({aside.Material})")}, which is open work in {aside.OpenIn}{(aside.Version == "" ? "" : $" of {Build(aside.Version == "before")}")}, the largest {Region(aside.Places[0].Largest)}, {Size(aside.Places[0].Largest)} in {aside.Places[0].Moment}");
            foreach (var apart in summary.BetweenModels)
            {
                var largest = apart.Places[0];
                Console.WriteLine($"   Not compared: {Count(apart.Places.Length)} between models for different people ({Listed(apart.Models)}), only in {Build(apart.OnlyIn == "before")}, the largest {Region(largest.Largest)}, {Size(largest.Largest)} in {largest.Moment}");
                if (largest.CameraArguments is { } aim) Console.WriteLine($"      {aim}");
            }
            // A net is open work in both. A hole beside it is in no list either.
            string[] nets = compare ? [.. subject.Open.SelectMany(o => o.Both).Select(m => Named(m.Mesh, m.Material)).Distinct().Order()]
                : [.. subject.Moments.SelectMany(m => m.OpenWork).Select(m => Named(m.Mesh, m.Material)).Distinct().Order()];
            if (nets.Length > 0) Console.WriteLine($"   Not {(compare ? "compared" : "checked")}: edges at {Listed(nets)}, which {(nets.Length == 1 ? "is" : "are")} open work{(compare ? " in both builds" : "")}."
                + string.Concat(subject.Open.Select(o => o.Both.Where(m => m.Largest != null).MaxBy(m => m.Largest!.Largest.AreaMm2)).OfType<OpenMesh>().Select(m => $" Largest opening there that only {Build(m.Version == "before")} shows: {Region(m.Largest!.Largest)}, {Size(m.Largest.Largest)} in {m.Largest.Moment}.")));
            foreach (var mesh in subject.Open.SelectMany(o => o.Alone))
            {
                bool before = mesh.Version == "before";
                report($"Warning: {title}   {Named(mesh.Mesh, mesh.Material)} is open work only in {Build(before)}, with {mesh.Openings} openings in one view. Edges at it were not compared."
                    + (mesh.Largest is not { } largest ? "" : $" The largest opening that {Build(!before)} covers: {Region(largest.Largest)}, {Size(largest.Largest)} in {largest.Moment}{(largest.Largest.Direction is { } d ? $" from {From(d)}" : "")}."));
                if (mesh.Largest?.CameraArguments is { } aim) Console.WriteLine($"      {aim}");
            }
        }
        string path = Path.Combine(folder, "gaps.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            Method = "Places within 30 mm of the largest patch on the resting skin, or that show the same skin, across views and moments. Both sizes of a place are from the moment with its largest opening in either version. Changes refer to places to inspect. New and Gone: from there and the next sides, the other version covers more than half of that skin in the same moment. Each patch is judged by itself, and an opening is followed from side to side. OpenWorkInBoth: meshes whose edges were compared in neither version, with the largest opening that only this version shows.",
            Subjects = subjects.Select(s => new { s.Subject, s.Moments, s.Overall, OpenWorkInOneVersion = s.Open.SelectMany(o => o.Alone), OpenWorkInBoth = s.Open.SelectMany(o => o.Both) }),
            Pictures = shots.Select(s => new { s.Picture, s.Pixels, s.Unseen, s.NotMeasured, s.AllRoundNotMeasured, SeeThroughHiddenOrUnmatched = s.Absent ?? [] })
        }, Options));
        Console.WriteLine(path);
    }
}
