using System.Numerics;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>
/// The skin that came through the clothes in one recorded pose, however far. It walks over the skin from her trunk outwards. Where an edge of the
/// skin passes a triangle of the clothes it can't go on, and what it reaches no more lies outside by way of the cloth itself. A leg in a slit, a foot
/// under a hem and a hand on a skirt are reached, so none of them counts. A thigh that comes through a skirt as far down as the hem is reached too,
/// from below. It counts because the skirt is right behind it there (see <see cref="AtEdges"/>).
/// Skin that barely comes through a tight piece can be smaller than a triangle, or lie round the end of a strap that sinks in. For that it also
/// looks, as Clipping does, for cloth right behind the skin, but only for cloth that lay on that skin at rest.
/// </summary>
internal sealed class ThroughMap
{
    /// <summary>How far from the skin a piece may lie at rest to count as tight, and how deep it may sink in.
    /// With more, a foot counts that steps out of a slit whose edge cuts into it a little.</summary>
    const float TightMm = 8, SunkMm = 20;
    /// <summary>The same where nobody can say how the piece lay at rest, because the models are made for different people.</summary>
    const float BarelyMm = 3;
    /// <summary>The body is in parts, whose ends overlap or stop short of each other by up to this much.</summary>
    const float SeamMm = 10;
    /// <summary>How far an edge of the cloth cuts into the skin before that counts: the edge of a slit into a leg on its way out, and a cuff into a wrist.</summary>
    const float StripMm = 15;
    /// <summary>How deep cloth is looked for behind skin that passed it near an edge. No thigh is thicker.</summary>
    const float DeepMm = 200;
    /// <summary>How far behind a leg that has come through altogether the cloth is looked for, and how far on from where it passes.</summary>
    const float FarMm = 500, NearMm = 60;
    /// <summary>What was bare at rest counts this far from where the clothes lay: the sole of a foot, but not all of a shin below a short skirt.</summary>
    const float BareMm = 60;
    /// <summary>Less skin than this can hang on nothing without a word.</summary>
    const float AloneCm2 = 10;
    public const float PixelMm = 2;

    /// <param name="BeyondCm2">The share of it that is more than 20 mm from all cloth. Clipping doesn't look that far.</param>
    /// <param name="AtEdgeCm2">The share of it that hangs together with free skin round an edge of the cloth, as below a hem.</param>
    public sealed record Place(string Region, string Garment, double SeenCm2, double BeyondCm2, double AtEdgeCm2, double FurthestMm)
    {
        /// <summary>A hand that rests on a skirt goes through it because of the pose. Not one that comes through its glove.</summary>
        internal bool Hand { get; init; }
    }
    /// <param name="SeenCm2">Skin through cloth that is seen from the side that shows most of it. Hands are the last to decide on the side.</param>
    /// <param name="WithoutHandsCm2">What is left of it when hands don't count.</param>
    /// <param name="OutsideCm2">All skin outside the clothes, seen or not, as measured on the body. One can't get to it without passing them.</param>
    /// <param name="AtEdgeCm2">The same for skin that one gets to round an edge of the clothes.</param>
    /// <param name="AtRestCm2">Skin that lies outside on the resting model already. It is in none of the other numbers.</param>
    public sealed record Result(double SeenCm2, double WithoutHandsCm2, double BeyondCm2, double FurthestMm, double OutsideCm2, double AtEdgeCm2, double AtRestCm2,
        GapMap.Direction? From, Place[] Places, string NotMeasured = "");
    public readonly record struct Spot(bool Through, float Millimetres, int Skin, int Cloth, bool AtEdge);

    /// <summary>What the resting model shows is the same in all poses of one outfit.</summary>
    public sealed class Resting
    {
        internal HashSet<(string Slot, Corner At)>? Outside;
        internal HashSet<(string Slot, Corner At)> Over = [], Close = [];
        internal HashSet<(Corner, Corner)> Astray = [];     // lines over missing skin that leave the clothes there
        internal double Cm2;
    }
    /// <summary>A place on the resting skin, a twentieth of a millimetre wide. Models for different people have no common one.</summary>
    internal readonly record struct Corner(int Race, int X, int Y, int Z);

    readonly record struct Face(int Draw, int Index, int A, int B, int C, int Part);
    readonly Piece[] pieces;
    readonly DrawnParts parts;
    readonly SkinSections sections;
    readonly IReadOnlyDictionary<string, int>? races;
    readonly bool[] worn;
    public string[] Worn { get; }
    /// <inheritdoc cref="DrawnParts.Lacks"/>
    public string Lacks(DrawnParts.Cloth cloth) => parts.Lacks(cloth);

    // The skin, with the double points at its seams made one.
    readonly List<Corner> corners = [];
    readonly List<Vector3> rest = [], place = [], normal = [], restNormal = [];
    readonly List<int> partOf = [];
    readonly List<Face> faces = [];
    readonly int[][] faceAt;
    (int A, int B)[] edges = [];
    float[] width = [];         // of the skin that each edge stands for, across it
    float[] share = [];         // of the resting skin that each point stands for, in mm²
    int[] around = [], first = [];      // the edges of each point, one point after the other
    int lines;                  // the first edge that is a line over missing skin
    float[] closeness = [];     // to her trunk, from 1 down to almost nothing at the far end of what hangs together

    // The clothes.
    readonly List<(int Draw, int Index, int Part)> cloth = [];
    readonly SurfaceIndex posed;

    // By point and by face of the skin: the piece that it came through, or -1, and how far any cloth is from it.
    readonly int[] through, faceThrough;
    readonly float[] apart, faceApart;
    readonly bool[] atEdge, faceAtEdge;     // one gets there round an edge
    readonly bool[] faceBare;               // no cloth of that slot lay over it at rest
    readonly double outside, outsideAtEdge, atRest;
    /// <summary>The parts of the body that nothing connects with her trunk, because the skin between them was cut away. If they are outside the clothes
    /// altogether, nobody can tell.</summary>
    public string[] Alone { get; private set; } = [];

    /// <param name="slots">The slots of the clothes that count.</param>
    /// <param name="races">For which people a slot's model is made.</param>
    public ThroughMap(Piece[] pieces, DrawnParts parts, SkinSections sections, IReadOnlySet<string> slots,
        IReadOnlyDictionary<string, int>? races = null, Resting? resting = null)
    {
        (this.pieces, this.parts, this.sections, this.races) = (pieces, parts, sections, races);
        worn = [.. parts.Parts.Select(p => p.Garment && slots.Contains(p.Slot))];
        Worn = [.. parts.Parts.Where((_, i) => worn[i]).Select(p => p.Slot).Distinct().Order()];
        faceAt = [.. pieces.Select(_ => Array.Empty<int>())];
        GatherSkin();
        Connect();

        var skin = new NearestPoint([.. rest]);
        List<SurfaceIndex.Triangle> now = [], before = [];
        List<Vector3> outward = [], outwardAtRest = [];
        for (int d = 0; d < pieces.Length; d++)
        {
            if (pieces[d] is not { Kind: Surface.Garment, Bind: { } p, Vertices: var v }) continue;
            for (int i = 0; i < v.Length; i += 3)
            {
                int part = parts.At(d, i / 3);
                if (part < 0 || !worn[part]) continue;
                Vector3 a = 1000 * p[i], b = 1000 * p[i + 1], c = 1000 * p[i + 2];
                now.Add(new(v[i].Place, v[i + 1].Place, v[i + 2].Place, v[i].Normal, v[i + 1].Normal, v[i + 2].Normal, cloth.Count, i / 3));
                before.Add(new(a, b, c, default, default, default, cloth.Count, i / 3));
                cloth.Add((d, i / 3, part));
                outwardAtRest.Add(Vector3.Cross(b - a, c - a));
                outward.Add(Vector3.Cross(v[i + 1].Place - v[i].Place, v[i + 2].Place - v[i].Place));
            }
        }
        // A sheet can be drawn from both sides, and a lining faces her. Outward is away from the skin that is closest at rest.
        var turned = new bool[cloth.Count];
        if (rest.Count > 0) Parallel.For(0, turned.Length, Workers, i =>
        {
            var t = before[i];
            var middle = (t.A + t.B + t.C) / 3;
            int nearest = skin.Of(middle);
            if (nearest < 0) return;    // a broken corner is nowhere
            turned[i] = Vector3.Dot(outwardAtRest[i], middle - rest[nearest] + 5 * restNormal[nearest]) < 0;
        });
        // Where a piece lies inside her at rest, the closest skin is in front of it. The rest of the piece knows better, unless it has an inner and an
        // outer side of its own.
        var turnedBy = new Dictionary<int, (float Turned, float All)>();
        for (int i = 0; i < turned.Length; i++)
        {
            var (some, all) = turnedBy.GetValueOrDefault(cloth[i].Part);
            float area = outwardAtRest[i].Length();
            turnedBy[cloth[i].Part] = (some + (turned[i] ? area : 0), all + area);
        }
        for (int i = 0; i < turned.Length; i++)
            if (turnedBy[cloth[i].Part] is var (some, all) && (some < .2f * all || some > .8f * all)) turned[i] = some > .8f * all;
        for (int i = 0; i < turned.Length; i++)
            if (turned[i]) (outward[i], outwardAtRest[i]) = (-outward[i], -outwardAtRest[i]);
        posed = new([.. now]);

        through = new int[rest.Count];
        apart = new float[rest.Count];
        faceThrough = new int[faces.Count];
        faceApart = new float[faces.Count];
        atEdge = new bool[rest.Count];
        faceAtEdge = new bool[faces.Count];
        faceBare = new bool[faces.Count];
        Array.Fill(through, -1);
        Array.Fill(faceThrough, -1);
        if (cloth.Count == 0 || faces.Count == 0) return;

        resting ??= new();
        if (resting.Outside == null)
        {
            // Models for different people have no common resting pose, so nothing is known of how one lies on the other.
            var still = new SurfaceIndex([.. before]);
            bool Common((int A, int B) edge, int k) => parts.Together(partOf[edge.A], cloth[k].Part, races);
            Under(still, outwardAtRest, resting);
            // At rest all is in its place. A line that leaves the clothes there leads astray.
            resting.Astray = [.. Passing(still, rest, lines, Common).GroupBy(p => (p.Edge, parts.Parts[cloth[p.Cloth].Part].Slot))
                .Where(g => g.Sum(p => Math.Sign(Vector3.Dot(rest[edges[p.Edge].B] - rest[edges[p.Edge].A], outwardAtRest[p.Cloth]))) != 0)
                .Select(g => (corners[edges[g.Key.Edge].A], corners[edges[g.Key.Edge].B]))];
            Keep(resting.Astray);
            var lay = Outside(still, rest, restNormal, outwardAtRest, resting, Common);
            resting.Outside = [.. lay.SelectMany(s => Enumerable.Range(0, rest.Count).Where(i => s.Value.Part[i] >= 0).Select(i => (s.Key, corners[i])))];
            resting.Cm2 = Area(rest, i => lay.Values.Any(s => s.Part[i] >= 0));
        }
        else Keep(resting.Astray);
        atRest = resting.Cm2;
        foreach (var (slot, found) in Outside(posed, place, normal, outward, resting, null))
            for (int i = 0; i < through.Length; i++)
                if (found.Part[i] >= 0 && (through[i] < 0 || atEdge[i] && !found.AtEdge[i]) && !resting.Outside.Contains((slot, corners[i]))) (through[i], atEdge[i]) = (found.Part[i], found.AtEdge[i]);
        outside = Area(place, i => through[i] >= 0 && !atEdge[i]);
        outsideAtEdge = Area(place, i => through[i] >= 0) - outside;

        Parallel.For(0, faceThrough.Length, Workers, i =>
        {
            var (_, _, a, b, c, part) = faces[i];
            Vector3 Middle(List<Vector3> of) => (of[a] + of[b] + of[c]) / 3;
            var middle = Middle(place);
            int[] cut = [.. new[] { through[a], through[b], through[c] }.Where(k => k >= 0)];
            faceThrough[i] = cut.Length > 1 ? cut[0] : Behind(middle, Unit(Middle(normal)), Middle(rest), Unit(Middle(restNormal)), part);
            faceAtEdge[i] = cut.Length > 1 && (atEdge[a] || atEdge[b] || atEdge[c]);
            if (faceThrough[i] < 0) return;
            faceApart[i] = posed.Distance(middle);
            string slot = parts.Parts[faceThrough[i]].Slot;
            faceBare[i] = !new[] { a, b, c }.Any(k => resting.Over.Contains((slot, corners[k])));
        });
        // The faces have taken what the walk found, so this can't change them.
        Parallel.For(0, through.Length, Workers, i =>
        {
            if (through[i] < 0) through[i] = Behind(place[i], normal[i], rest[i], restNormal[i], partOf[i]);
            if (through[i] >= 0) apart[i] = posed.Distance(place[i]);
        });
    }

    // Lines are the last of the edges.
    void Keep(HashSet<(Corner, Corner)> astray)
    {
        int[] good = [.. Enumerable.Range(0, edges.Length).Where(e => e < lines || !astray.Contains((corners[edges[e].A], corners[edges[e].B])) && !astray.Contains((corners[edges[e].B], corners[edges[e].A])))];
        (edges, width) = ([.. good.Select(e => edges[e])], [.. good.Select(e => width[e])]);
        Order();
    }

    static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = 4 };

    void GatherSkin()
    {
        var known = new Dictionary<Corner, int>();
        for (int d = 0; d < pieces.Length; d++)
        {
            if (pieces[d] is not { Kind: Surface.Body, Bind: { } p, Vertices: var v }) continue;
            faceAt[d] = new int[p.Length / 3];
            for (int i = 0; i < p.Length; i += 3)
            {
                faceAt[d][i / 3] = -1;
                int part = parts.At(d, i / 3);
                if (part < 0) continue;
                int race = races?.GetValueOrDefault(parts.Parts[part].Slot) ?? 0;
                var flat = GapMap.RestNormal(pieces[d], i) * Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]).Length();
                int Point(int k)
                {
                    var at = 20000 * p[k];
                    var corner = new Corner(race, (int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
                    if (!known.TryGetValue(corner, out int n))
                    {
                        known[corner] = n = corners.Count;
                        corners.Add(corner);
                        rest.Add(1000 * p[k]);
                        place.Add(v[k].Place);
                        normal.Add(default);
                        restNormal.Add(default);
                        partOf.Add(part);
                    }
                    normal[n] += v[k].Normal;
                    restNormal[n] += flat;
                    return n;
                }
                int a = Point(i), b = Point(i + 1), c = Point(i + 2);
                if (a == b || b == c || c == a) continue;
                faceAt[d][i / 3] = faces.Count;
                faces.Add(new(d, i / 3, a, b, c, part));
            }
        }
        for (int i = 0; i < rest.Count; i++)
        {
            normal[i] = Unit(normal[i]);
            restNormal[i] = Unit(restNormal[i]);
        }
    }

    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 0 ? Vector3.Normalize(v) : default;

    static int Root(int[] parent, int i)
    {
        while (i != parent[i]) i = parent[i] = parent[parent[i]];
        return i;
    }

    void Connect()
    {
        var sides = new Dictionary<(int, int), int>();
        foreach (var (_, _, a, b, c, _) in faces)
            foreach (var (one, two) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = one < two ? (one, two) : (two, one);
                sides[key] = sides.GetValueOrDefault(key) + 1;
            }
        int[] parent = [.. Enumerable.Range(0, rest.Count)];
        foreach (var (a, b) in sides.Keys) parent[Root(parent, a)] = Root(parent, b);

        // Hands and feet are models of their own. From the end of each part, step over to the next one: at rest where both have a common resting
        // pose, because nothing touches there that doesn't belong together.
        int[] ends = [.. sides.Where(s => s.Value == 1).SelectMany(s => new[] { s.Key.Item1, s.Key.Item2 }).Distinct().Order()];
        List<(int, int)> steps = [];
        int[] own = [.. Enumerable.Range(0, rest.Count).Select(i => Root(parent, i))];
        foreach (var (points, common) in new[] { (rest, true), (place, false) })
        {
            if (!common && corners.Select(c => c.Race).Distinct().Count() < 2) break;
            var all = new NearestPoint([.. points]);
            foreach (int i in ends)
                if (all.Of(points[i], SeamMm, k => own[k] != own[i] && corners[k].Race == corners[i].Race == common) is >= 0 and var next)
                    steps.Add((i, next));
        }
        foreach (var (a, b) in steps) parent[Root(parent, a)] = Root(parent, b);
        lines = sides.Count + steps.Count;
        edges = [.. sides.Keys, .. steps, .. Lines(parent, ends, [.. sides.Where(s => s.Value == 1).Select(s => s.Key)])];
        width = new float[edges.Length];
        share = new float[rest.Count];
        var number = edges.Take(sides.Count).Select((e, i) => (e, i)).ToDictionary(e => e.e, e => e.i);
        var border = new float[rest.Count];
        foreach (var (_, _, a, b, c, _) in faces)
        {
            float area = Vector3.Cross(rest[b] - rest[a], rest[c] - rest[a]).Length() / 2;
            foreach (int i in new[] { a, b, c }) share[i] += area / 3;
            foreach (var (one, two) in new[] { (a, b), (b, c), (c, a) })
            {
                int e = number[one < two ? (one, two) : (two, one)];
                float length = MathF.Max(.01f, Vector3.Distance(rest[one], rest[two]));
                width[e] += 2 * area / (3 * length);
                if (sides[edges[e]] == 1) { border[one] += length / 2; border[two] += length / 2; }
            }
        }
        for (int e = sides.Count; e < edges.Length; e++) width[e] = border[edges[e].A];
    }

    // Skin that no one sees under the clothes is often cut away, so that a leg or a shin is on its own. Straight lines from where it ends to the next
    // skin stand in for what is missing. Without them nothing could tell a foot that has come through a skirt altogether from one that belongs there.
    List<(int, int)> Lines(int[] parent, int[] ends, (int A, int B)[] rims)
    {
        List<(int, int)> found = [];
        int[] rim = [.. Enumerable.Range(0, rest.Count)];
        foreach (var (a, b) in rims) rim[Root(rim, a)] = Root(rim, b);
        var along = ends.ToLookup(i => Root(rim, i));
        var all = new NearestPoint([.. ends.Select(i => rest[i])]);
        while (true)
        {
            // From each piece to the closest other one, the smallest gap first
            var gaps = ends.AsParallel().WithDegreeOfParallelism(Workers.MaxDegreeOfParallelism)
                .Select(i => (From: i, To: all.Of(rest[i], counts: k => corners[ends[k]].Race == corners[i].Race && Find(ends[k]) != Find(i)))).Where(g => g.To >= 0)
                .Select(g => (g.From, To: ends[g.To])).GroupBy(g => Find(g.From)).Select(g => g.MinBy(l => (Vector3.Distance(rest[l.From], rest[l.To]), l.From)))
                .OrderBy(l => (Vector3.Distance(rest[l.From], rest[l.To]), l.From)).ToArray();
            if (gaps.Length == 0) return found;
            foreach (var (from, to) in gaps)
            {
                if (Find(from) == Find(to)) continue;
                int[] there = [.. along[Root(rim, to)]];
                found.AddRange(along[Root(rim, from)].Select(i => (i, there.MinBy(k => (Vector3.DistanceSquared(rest[i], rest[k]), k)))));
                parent[Root(parent, from)] = Root(parent, to);
            }
        }
        // As Root, but for many at a time
        int Find(int i) { while (i != parent[i]) i = parent[i]; return i; }
    }

    /// <summary>What hangs together by these edges.</summary>
    void Order()
    {
        first = new int[rest.Count + 1];
        foreach (var (a, b) in edges) { first[a + 1]++; first[b + 1]++; }
        for (int i = 0; i < rest.Count; i++) first[i + 1] += first[i];
        around = new int[2 * edges.Length];
        int[] filled = first[..^1], parent = [.. Enumerable.Range(0, rest.Count)];
        for (int e = 0; e < edges.Length; e++) { around[filled[edges[e].A]++] = e; around[filled[edges[e].B]++] = e; }
        foreach (var (a, b) in edges) parent[Root(parent, a)] = Root(parent, b);
        int[] component = [.. Enumerable.Range(0, rest.Count).Select(i => Root(parent, i))];

        // What is near her trunk is where it belongs. Without a trunk, at two thirds of the height.
        var trunk = new List<Vector3>();
        var size = new Dictionary<int, (int Trunk, double Cm2, HashSet<string> Regions)>();
        for (int i = 0; i < faces.Count; i++)
        {
            var f = faces[i];
            string region = RegionOf(i);
            if (region == "torso") trunk.Add(rest[f.A]);
            var (torso, cm2, regions) = size.GetValueOrDefault(component[f.A], (0, 0, []));
            regions.Add(region.Replace('-', ' '));
            size[component[f.A]] = (torso + (region == "torso" ? 1 : 0), cm2 + Vector3.Cross(rest[f.B] - rest[f.A], rest[f.C] - rest[f.A]).Length() / 200, regions);
        }
        Alone = [.. size.Values.OrderByDescending(s => s.Trunk).ThenByDescending(s => s.Cm2).Skip(1).Where(s => s.Cm2 >= AloneCm2).SelectMany(s => s.Regions).Distinct().Order()];
        var centre = trunk.Count > 0 ? trunk.Aggregate(Vector3.Add) / trunk.Count : new(0, rest.Count > 0 ? rest.Max(p => p.Y) * 2 / 3 : 0, 0);
        var far = new Dictionary<int, float>();
        for (int i = 0; i < rest.Count; i++) far[component[i]] = MathF.Max(far.GetValueOrDefault(component[i]), Vector3.Distance(rest[i], centre));
        closeness = [.. rest.Select((p, i) => MathF.Max(.02f, 1 - Vector3.Distance(p, centre) / MathF.Max(1, far[component[i]])))];
    }

    double Area(List<Vector3> points, Func<int, bool> counts) => faces.Where(f => counts(f.A) && counts(f.B) && counts(f.C))
        .Sum(f => (double)Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]).Length()) / 200;

    /// <summary>Which skin the clothes of each slot lie over on the resting model, however loosely, and what is close to that.</summary>
    void Under(SurfaceIndex still, List<Vector3> outward, Resting resting)
    {
        const float far = 1000, inside = 5;     // a tight piece can lie a little under the skin at rest already
        HashSet<(string, Corner)> under = [];
        Parallel.For(0, rest.Count, Workers, () => (Found: new List<(string, Corner)>(), Hits: new List<SurfaceIndex.Pass>(), Next: new Dictionary<string, (float, bool)>()), (i, _, local) =>
        {
            var level = Unit(restNormal[i] with { Y = 0 });
            foreach (var way in new[] { restNormal[i], level })
            {
                if (way == default) continue;
                Vector3 from = rest[i] - inside * way;
                still.Passed(from, from + far * way, local.Hits);
                local.Next.Clear();
                foreach (var (k, distance) in local.Hits)
                {
                    int part = cloth[k].Part;
                    if (!parts.Together(partOf[i], part, races)) continue;
                    string slot = parts.Parts[part].Slot;
                    if (!local.Next.TryGetValue(slot, out var next) || distance < next.Item1) local.Next[slot] = (distance, Vector3.Dot(outward[k], way) > 0);
                }
                foreach (var (slot, (_, over)) in local.Next) if (over) local.Found.Add((slot, corners[i]));
            }
            return local;
        }, local => { lock (under) under.UnionWith(local.Found); });
        resting.Over = [.. under];
        // Models for different people have no common resting pose. There any skin can lie under the clothes.
        foreach (var group in cloth.Select(k => k.Part).Distinct().GroupBy(k => parts.Parts[k].Slot))
            for (int i = 0; i < rest.Count; i++)
                if (!group.Any(k => parts.Together(partOf[i], k, races))) under.Add((group.Key, corners[i]));
        HashSet<(string, Corner)> close = [.. under];
        var all = new NearestPoint([.. rest]);
        foreach (string slot in under.Select(u => u.Item1).Distinct().ToArray())
        {
            bool[] over = [.. corners.Select(c => under.Contains((slot, c)))];
            for (int i = 0; i < rest.Count; i++)
                if (!over[i] && all.Of(rest[i], BareMm, k => over[k] && corners[k].Race == corners[i].Race) >= 0) close.Add((slot, corners[i]));
        }
        resting.Close = close;
    }

    /// <summary>Which edges pass which cloth, from a number on.</summary>
    List<(int Edge, int Cloth)> Passing(SurfaceIndex index, List<Vector3> points, int from, Func<(int A, int B), int, bool>? counts)
    {
        var passed = new List<(int Edge, int Cloth)>();
        Parallel.For(from, edges.Length, Workers, () => (Found: new List<(int, int)>(), Hits: new List<SurfaceIndex.Pass>()), (e, _, local) =>
        {
            index.Passed(points[edges[e].A], points[edges[e].B], local.Hits);
            foreach (var (k, _) in local.Hits)
                if (counts == null || counts(edges[e], k)) local.Found.Add((e, k));
            return local;
        }, local => { lock (passed) passed.AddRange(local.Found); });
        passed.Sort();
        return passed;
    }

    /// <summary>For the clothes of each slot, the piece that each point of the skin lies outside of, or -1, and whether one gets there round an edge.</summary>
    Dictionary<string, (int[] Part, bool[] AtEdge)> Outside(SurfaceIndex index, List<Vector3> points, List<Vector3> facing, List<Vector3> outward, Resting resting, Func<(int A, int B), int, bool>? counts)
    {
        var result = new Dictionary<string, (int[] Part, bool[] AtEdge)>();
        foreach (var slot in Passing(index, points, 0, counts).GroupBy(p => parts.Parts[cloth[p.Cloth].Part].Slot))
        {
            // How often each edge passes the cloth outwards more than inwards, and which way that cloth faces
            var walls = new Dictionary<int, (int Out, int Part)>();
            var fronts = new Dictionary<int, Vector3>();
            foreach (var (e, k) in slot)
            {
                var (a, b) = edges[e];
                float way = Vector3.Dot(points[b] - points[a], outward[k]);
                walls[e] = (walls.GetValueOrDefault(e).Out + Math.Sign(way), cloth[k].Part);
                fronts[e] = fronts.GetValueOrDefault(e) + Unit(outward[k]);
            }
            // Which way the closest cloth behind a point of the skin faces, if it faces as the cloth did that the skin passed. Nothing without any.
            Vector3 Behind(int i, Vector3 front, float deep)
            {
                List<SurfaceIndex.Pass> hits = [];
                index.Passed(points[i], points[i] - deep * front, hits);
                int k = hits.Where(h => parts.Parts[cloth[h.Piece].Part].Slot == slot.Key && Vector3.Dot(outward[h.Piece], front) > 0)
                    .OrderBy(h => h.Way).ThenBy(h => h.Piece).Select(h => h.Piece).FirstOrDefault(-1);
                return k < 0 ? default : Unit(outward[k]);
            }
            var (region, part) = Beyond(walls, fronts, (i, front) => Behind(i, front, FarMm));
            var atEdge = AtEdges(walls, fronts, facing, (i, front) => Vector3.Dot(facing[i], front) <= 0 || Behind(i, facing[i], DeepMm) == default ? default : Behind(i, front, DeepMm), region, part);
            if (resting.Outside != null)
                for (int i = 0; i < corners.Count; i++) if (!resting.Close.Contains((slot.Key, corners[i]))) part[i] = -1;
            result[slot.Key] = (part, atEdge);
        }
        return result;
    }

    // Skin that hangs together without passing a wall is one region. Each wall leads a step outwards or inwards, and what lies further out than most of
    // the skin is outside. So a belt that sinks in all round doesn't put her legs outside, because one gets in again below it.
    // Where a cuff sinks in all round, or a hem that rides up, one gets to the hand or the leg by passing it. But the cloth ends there. Behind skin that
    // came through, it goes on.
    (int[] Region, int[] Part) Beyond(Dictionary<int, (int Out, int Part)> walls, Dictionary<int, Vector3> fronts, Func<int, Vector3, Vector3> behind)
    {
        int[] parent = [.. Enumerable.Range(0, rest.Count)];
        for (int e = 0; e < edges.Length; e++)
            if (!walls.ContainsKey(e)) parent[Root(parent, edges[e].A)] = Root(parent, edges[e].B);
        int[] region = [.. Enumerable.Range(0, rest.Count).Select(i => Root(parent, i))];

        var between = new Dictionary<(int From, int To), (int Edges, int Out, Dictionary<int, int> Parts)>();
        foreach (var (e, (way, part)) in walls)
        {
            int a = region[edges[e].A], b = region[edges[e].B];
            if (a == b) continue;
            foreach (var (from, to, sign) in new[] { (a, b, 1), (b, a, -1) })
            {
                var (count, sum, by) = between.GetValueOrDefault((from, to), (0, 0, []));
                by[part] = by.GetValueOrDefault(part) + 1;
                between[(from, to)] = (count + 1, sum + sign * way, by);
            }
        }
        var next = between.GroupBy(b => b.Key.From).ToDictionary(g => g.Key, g => g.Select(b => (b.Key.To, b.Value)).ToArray());

        var weight = new Dictionary<int, double>();
        foreach (var f in faces)
        {
            double area = Vector3.Cross(rest[f.B] - rest[f.A], rest[f.C] - rest[f.A]).Length();
            foreach (int i in new[] { f.A, f.B, f.C }) weight[region[i]] = weight.GetValueOrDefault(region[i]) + area * closeness[i];
        }

        // Go the way that most edges show first. Few of them can mislead, such as those at a fold.
        var level = new Dictionary<int, (int Level, int Part)>();
        var result = new int[rest.Count];
        Array.Fill(result, -1);
        var queue = new PriorityQueue<(int Region, int Level, int Part), (int, int)>();
        foreach (int start in next.Keys.Order())
        {
            if (level.ContainsKey(start)) continue;
            List<int> together = [];
            queue.Enqueue((start, 0, -1), default);
            while (queue.TryDequeue(out var at, out _))
            {
                if (!level.TryAdd(at.Region, (at.Level, at.Part))) continue;
                together.Add(at.Region);
                foreach (var (to, wall) in next[at.Region])
                    if (!level.ContainsKey(to))
                        queue.Enqueue((to, at.Level + Math.Sign(wall.Out), wall.Parts.MaxBy(p => (p.Value, -p.Key)).Key), (-wall.Edges, to));
            }
            int home = together.GroupBy(r => level[r].Level).MaxBy(g => g.Sum(r => weight.GetValueOrDefault(r)))!.Key;
            // The first region has come through nothing on the way. If it lies outside, its neighbour further in tells through what.
            foreach (int r in together)
            {
                var (height, part) = level[r];
                if (height > home && part < 0) part = next[r].OrderByDescending(n => n.Value.Edges).First().Value.Parts.MaxBy(p => (p.Value, -p.Key)).Key;
                level[r] = (height - home, part);
            }
        }
        var rings = new Dictionary<int, List<(int At, Vector3 Front)>>();
        foreach (int e in walls.Keys.Order())
        {
            var (a, b) = edges[e];
            if (!level.TryGetValue(region[a], out var from) || !level.TryGetValue(region[b], out var to) || from.Level == to.Level) continue;
            int outer = from.Level > to.Level ? a : b;
            if (level[region[outer]].Level <= 0) continue;
            if (!rings.TryGetValue(region[outer], out var ring)) rings[region[outer]] = ring = [];
            ring.Add((outer, Unit(fronts[e])));
        }
        var counts = new HashSet<int>();
        foreach (var (piece, ring) in rings)
        {
            // From where the skin passed the cloth on. Each point looks the way that the cloth faces there.
            var seen = new HashSet<int>();
            List<(int At, int From, Vector3 Front)> near = [.. ring.Where(r => seen.Add(r.At)).Select(r => (r.At, r.At, r.Front))];
            float all = 0, over = 0;
            for (int n = 0; n < near.Count; n++)
            {
                var (at, start, front) = near[n];
                all += share[at];
                if (behind(at, front) != default) over += share[at];
                foreach (int e in around.AsSpan(first[at], first[at + 1] - first[at]))
                {
                    int to = edges[e].A == at ? edges[e].B : edges[e].A;
                    if (region[to] == piece && Vector3.Distance(rest[to], rest[start]) < NearMm && seen.Add(to)) near.Add((to, start, front));
                }
            }
            if (2 * over > all) counts.Add(piece);
        }
        for (int i = 0; i < result.Length; i++) if (counts.Contains(region[i])) result[i] = level[region[i]].Part;
        return (region, result);
    }

    // Skin that passes the cloth and can still be reached round an edge of it, as below a hem. From where it passes, it counts as far as the cloth lies
    // behind it, both straight into the body and the way that the cloth faces: that is so for a thigh that comes through a skirt down to the hem, and
    // not for a sole behind a hem that sinks into the heel. The edge of a slit cuts a little into a leg on its way out, so it takes some depth.
    bool[] AtEdges(Dictionary<int, (int Out, int Part)> walls, Dictionary<int, Vector3> fronts, List<Vector3> facing, Func<int, Vector3, Vector3> behind, int[] region, int[] result)
    {
        var atEdge = new bool[rest.Count];
        var passed = walls.Where(w => w.Value.Out != 0 && region[edges[w.Key].A] == region[edges[w.Key].B]).OrderBy(w => w.Key)
            .ToLookup(w => w.Value.Out > 0 ? edges[w.Key].B : edges[w.Key].A, w => w.Key);
        var seen = new HashSet<int>();
        foreach (var start in passed)
        {
            var front = Unit(start.Aggregate(Vector3.Zero, (sum, e) => sum + fronts[e]));
            if (seen.Contains(start.Key) || behind(start.Key, front) == default) continue;
            seen.Add(start.Key);
            List<(int At, Vector3 Front)> patch = [(start.Key, front)];
            for (int n = 0; n < patch.Count; n++)
            {
                var (at, way) = patch[n];
                foreach (int e in around.AsSpan(first[at], first[at + 1] - first[at]))
                {
                    int to = edges[e].A == at ? edges[e].B : edges[e].A;
                    if (walls.ContainsKey(e) || seen.Contains(to)) continue;
                    var next = behind(to, way);
                    if (next == default) continue;
                    seen.Add(to);
                    patch.Add((to, next));
                }
            }
            int[] by = [.. patch.SelectMany(p => passed[p.At])];
            // As wide as the cloth behind it, not as the skin that curves round it
            if (patch.Sum(p => share[p.At] * Vector3.Dot(facing[p.At], p.Front)) < StripMm * by.Sum(e => width[e])) continue;
            int part = by.GroupBy(e => walls[e].Part).MaxBy(g => (g.Count(), -g.Key))!.Key;
            foreach (var (i, _) in patch) if (result[i] < 0) (result[i], atEdge[i]) = (part, true);
        }
        return atEdge;
    }

    /// <summary>The piece right behind the skin if it lay on it at rest, or -1.</summary>
    int Behind(Vector3 at, Vector3 facing, Vector3 atRest, Vector3 facingAtRest, int part)
    {
        if (facing == default || !posed.Hit(at, -facing, facing, SunkMm, out float distance, out int k, out var hit) || distance <= FitMap.Tolerance) return -1;
        var (draw, index, over) = cloth[k];
        if (!parts.Together(part, over, races)) return distance <= BarelyMm ? over : -1;
        var p = pieces[draw].Bind!;
        var b = hit.Barycentric;
        var way = 1000 * (b.X * p[3 * index] + b.Y * p[3 * index + 1] + b.Z * p[3 * index + 2]) - atRest;
        return way.LengthSquared() <= TightMm * TightMm && Vector3.Dot(way, facingAtRest) > -FitMap.Tolerance ? over : -1;
    }

    /// <summary>What a pixel shows, if it shows skin.</summary>
    public Spot At(in Pixel pixel)
    {
        if (pixel.InverseW <= 0 || faceAt[pixel.Draw].Length == 0 || faceAt[pixel.Draw][pixel.Triangle] is not (>= 0 and var i)) return default;
        // Close to a corner its own reading counts, and in between that of the middle.
        var (_, _, a, b, c, _) = faces[i];
        var w = pixel.Weights / pixel.InverseW;
        int corner = w.X > .6f ? a : w.Y > .6f ? b : w.Z > .6f ? c : -1;
        var (part, mm, edge) = corner < 0 ? (faceThrough[i], faceApart[i], faceAtEdge[i]) : (through[corner], apart[corner], atEdge[corner]);
        return part < 0 || mm <= FitMap.Tolerance ? default : new(true, mm, i, part, edge);
    }

    public string RegionOf(int skin)
    {
        var (draw, index, _, _, _, _) = faces[skin];
        var p = pieces[draw].Bind!;
        return sections.Lookup(p[3 * index], p[3 * index + 1], p[3 * index + 2]);
    }

    public Result Scan(CameraPose camera)
    {
        Result Unknown(string why) => new(0, 0, 0, 0, 0, 0, 0, null, [], why);
        if (cloth.Count == 0) return Unknown("no matching opaque clothes");
        if (faces.Count == 0) return Unknown("no body skin recorded");
        var round = new AllRound(pieces, camera, PixelMm);
        if (round.TooLarge) return Unknown("model too large for the views");
        var nothing = new Result(0, 0, 0, 0, outside, outsideAtEdge, atRest, null, []);
        if (!through.Any(p => p >= 0) && !faceThrough.Any(p => p >= 0)) return nothing;
        var views = new Place[AllRound.Sides][];
        const double cm2 = PixelMm * PixelMm / 100;
        Parallel.For(0, views.Length, new ParallelOptions { MaxDegreeOfParallelism = round.Workers }, round.Buffer, (side, _, seen) =>
        {
            round.See(AllRound.Side(side), seen);
            var found = new Dictionary<(int Skin, int Cloth), (int All, int Beyond, int AtEdge, float Furthest)>();
            foreach (ref readonly var pixel in seen.AsSpan())
            {
                var spot = At(pixel);
                if (!spot.Through) continue;
                var (all, beyond, edge, furthest) = found.GetValueOrDefault((spot.Skin, spot.Cloth));
                found[(spot.Skin, spot.Cloth)] = (all + 1, beyond + (spot.Millimetres > FitMap.Limit ? 1 : 0), edge + (spot.AtEdge ? 1 : 0), MathF.Max(furthest, spot.Millimetres));
            }
            views[side] = [.. found.GroupBy(v => (Region: RegionOf(v.Key.Skin), Garment: parts.Parts[v.Key.Cloth].Name))
                .Select(g => new Place(g.Key.Region, g.Key.Garment, g.Sum(v => v.Value.All) * cm2, g.Sum(v => v.Value.Beyond) * cm2, g.Sum(v => v.Value.AtEdge) * cm2, g.Max(v => v.Value.Furthest))
                    { Hand = g.Key.Region.EndsWith("hand", StringComparison.Ordinal) && 2 * g.Where(v => faceBare[v.Key.Skin]).Sum(v => v.Value.All) > g.Sum(v => v.Value.All) })
                .OrderByDescending(p => p.SeenCm2).ThenBy(p => p.Region, StringComparer.Ordinal).ThenBy(p => p.Garment, StringComparer.Ordinal)];
            return seen;
        }, _ => { });
        static double Sum(IEnumerable<Place> places) => places.Sum(p => p.SeenCm2);
        int most = Enumerable.Range(0, views.Length).MaxBy(i => (Sum(views[i].Where(p => !p.Hand)), Sum(views[i]), -i));
        if (views[most] is not { Length: > 0 } places) return nothing;
        return new(Sum(places), Sum(places.Where(p => !p.Hand)), places.Sum(p => p.BeyondCm2), places.Max(p => p.FurthestMm), outside, outsideAtEdge, atRest, AllRound.Side(most), places);
    }
}
