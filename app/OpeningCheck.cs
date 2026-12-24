using System.IO;
using System.Numerics;
using Triangle = AetherFrame.LayerDistance.Triangle;

namespace AetherFrame;

/// <summary>Closed, free edges in a single captured garment draw. Measurements include arcs
/// behind the wearer or outside the image. No assumption about the garment axis or a pose.</summary>
internal sealed record OpeningCheck(int Draw, int BodyTriangles, int FaceTriangles, string[] Problems, OpeningCheck.Loop[] Loops)
{
    public sealed record Skin(string Surface, int Draw, int Triangle, Vector3 Barycentric, Vector3 RestMm, Vector3 PosedMm);
    public sealed record Sample(int Edge, bool Midpoint, double AlongMm, int Triangle, Vector3 RestMm,
        Vector3 PosedMm, Skin? Target, double? SignedMm, double? NormalMm, string? Unmeasured)
    {
        /// <summary>Behind the skin, by the triangles around the nearest point. SignedMm goes by the normals that the skin is lit with. Those bend
        /// round fingertips and stop where the skin was cut away, so what is beside it can look like inside.</summary>
        internal bool Behind { get; init; }
        /// <summary>Cloth that lies on the skin isn't inside it. The same limit as in Clipping. Null if nobody knows.</summary>
        public bool? Inside => Gap is { } gap ? gap < -FitMap.Tolerance : null;
        /// <summary>The distance, below 0 behind the skin. What has no skin near it is far away. Null if nobody knows.</summary>
        internal double? Gap => Unmeasured == TooFar ? double.PositiveInfinity : SignedMm is { } mm ? Behind ? -Math.Abs(mm) : Math.Abs(mm) : null;
    }
    const string TooFar = "No skin within the measurement limit";
    public sealed record Loop(int Index, int Vertices, double RestLengthMm, double PosedLengthMm,
        Vector3 RestCentreMm, Sample[] Samples, int Measured, int Inward,
        double? MinimumMm, double? MedianMm, double? MaximumMm)
    {
        public int Unmeasured => Samples.Length - Measured;
        /// <summary>Below 0, it is behind the skin.</summary>
        public double? ClosestMm => Samples.Where(s => s.SignedMm.HasValue).Min(s => s.Gap);
        /// <summary>How much of the edge is inside the skin. Each sample stands for the way to the middle of its neighbours, at rest.</summary>
        public double InsideMm => Reach().Where(s => s.Sample.Inside == true).Sum(s => s.Mm);

        /// <summary>Each sample, and the length of edge that it stands for.</summary>
        internal IEnumerable<(Sample Sample, double Mm)> Reach()
        {
            for (int i = 0, n = Samples.Length; i < n; i++)
            {
                double from = Samples[(i + n - 1) % n].AlongMm - (i == 0 ? RestLengthMm : 0), to = Samples[(i + 1) % n].AlongMm + (i == n - 1 ? RestLengthMm : 0);
                yield return (Samples[i], (to - from) / 2);
            }
        }
        public string Summary => FormattableString.Invariant(
            $"Loop {Index}   {Vertices} edges   centre {RestCentreMm.X:F1} {RestCentreMm.Y:F1} {RestCentreMm.Z:F1} mm   {RestLengthMm:F1} mm around at rest   ") +
            (Measured == 0 ? "Not measured" : FormattableString.Invariant(
                $"{MinimumMm:F2} / {MedianMm:F2} / {MaximumMm:F2} mm min / median / max   {Inward} inward   {Measured}/{Samples.Length} measured")) +
            (InsideMm == 0 && ClosestMm == MinimumMm ? "" : FormattableString.Invariant($"   closest {ClosestMm:F2} mm, {InsideMm:F1} mm of the edge inside"));
    }
    public string Method => "Rest coordinates and arc lengths in native model mm, Y up. Posed mm are camera relative. " +
        "Every boundary vertex and edge midpoint, including hidden arcs. Distance to the nearest submitted Body or Face triangle, " +
        "negative behind its interpolated normal. NormalMm is the projection onto that normal. A nearest point can be on a cut edge " +
        "or a different limb. The sign of SignedMm and the statistics can be wrong beside skin that ends, off a fingertip or in a fold. " +
        "Inside goes by the triangles around the nearest point instead, from 0.05 mm deep. ClosestMm (below 0 behind the skin) and InsideMm (length of edge at rest) go by it. " +
        "Where skin presses into skin, InsideMm is a lower limit. " +
        "This does not measure visibility or prove penetration. Statistics use measured samples only. Indices start at zero.";
    public float LimitMm => FitMap.ClearanceLimit;
    /// <summary>Open edges that make no ring, because they branch or come apart.</summary>
    internal int Skipped { get; private init; }
    public string Summary => $"Draw {Draw}   {Loops.Length} loop(s)   Body {BodyTriangles} triangles   Face {FaceTriangles} triangles" +
        (Loops.Any(l => l.Measured > 0) ? "" : "   Not measured") +
        (Problems.Length == 0 ? "" : "   " + string.Join(" ", Problems));

    public static OpeningCheck Measure(FitMap.Piece[] pieces, int draw, int? loop = null)
    {
        if ((uint)draw >= (uint)pieces.Length || pieces[draw].Kind != FitMap.Surface.Garment)
            throw new ArgumentException($"Draw {draw} is not a garment draw.");
        var sheet = pieces[draw];
        if (sheet.Bind == null) throw new InvalidDataException("Opening checks need an AFI3 capture with garment bind positions.");
        List<string> problems = [];
        var rings = Boundaries(sheet, problems, out int skipped);
        if (loop is int k && (uint)k >= (uint)rings.Length)
            throw new ArgumentException($"No loop {k} on draw {draw}. Found {rings.Length} closed loops.");

        List<Triangle> triangles = [];
        int body = 0, face = 0;
        for (int d = 0; d < pieces.Length; d++)
        {
            var piece = pieces[d];
            if (piece.Kind is not (FitMap.Surface.Body or FitMap.Surface.Face)) continue;
            if (piece.Bind == null) throw new InvalidDataException("Opening checks need AFI3 skin bind positions.");
            var v = piece.Vertices;
            for (int i = 0; i < v.Length; i += 3)
            {
                Triangle t = new(v[i].Place, v[i + 1].Place, v[i + 2].Place, d, i/3);
                if (!LayerDistance.Usable(t)) continue; // includes triangles collapsed to hide a part
                triangles.Add(t);
                if (piece.Kind == FitMap.Surface.Body) body++;
                else face++;
            }
        }
        if (body == 0) problems.Add("No usable Body triangles.");
        if (face == 0) problems.Add("No usable Face triangles. Neck coverage may be incomplete.");
        var skin = triangles.Count > 0 ? new LayerDistance.PointIndex(triangles.ToArray()) : null;
        var shell = new Shell(pieces, triangles);
        List<Loop> results = [];
        for (int i = 0; i < rings.Length; i++)
            if (!loop.HasValue || i == loop)
                results.Add(Profile(i, rings[i], pieces, skin, shell));
        if (results.Any(l => l.Unmeasured != 0)) problems.Add("Some samples could not be measured.");
        return new(draw, body, face, problems.ToArray(), results.ToArray()) { Skipped = skipped };
    }

    /// <summary>Which side of the skin a place is on. Between two triangles, or on a corner, all that meet there have a say.</summary>
    sealed class Shell
    {
        readonly FitMap.Piece[] pieces;
        readonly Dictionary<int, float> facing = [];
        readonly Dictionary<(Vector3, Vector3), (Vector3 Normal, int Count)> edges = [];
        readonly Dictionary<Vector3, Vector3> corners = [];
        readonly HashSet<Vector3> ends = [];

        public Shell(FitMap.Piece[] pieces, List<Triangle> triangles)
        {
            this.pieces = pieces;
            foreach (var draw in triangles.GroupBy(t => t.Draw))
            {
                var v = pieces[draw.Key].Vertices;
                float sum = draw.Sum(t => Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), v[3 * t.Face].Normal + v[3 * t.Face + 1].Normal + v[3 * t.Face + 2].Normal));
                facing[draw.Key] = sum < 0 ? -1 : 1;
            }
            HashSet<(Vector3, Vector3, Vector3)> seen = [];
            foreach (var t in triangles)
            {
                // Matching places at rest close the seams of a draw. Between draws, such as at the neck, they can be up to 0.03 mm apart and stay ends.
                var rest = pieces[t.Draw].Bind!;
                int i = 3 * t.Face;
                Vector3[] at = [rest[i], rest[i + 1], rest[i + 2]], posed = [t.A, t.B, t.C];
                Vector3[] order = [.. at.OrderBy(p => (p.X, p.Y, p.Z))];
                if (order[0] == order[1] || order[1] == order[2] || !seen.Add((order[0], order[1], order[2]))) continue;       // skin can be there twice
                var normal = Normal(t);
                for (int c = 0; c < 3; c++)
                {
                    int next = (c + 1) % 3, last = (c + 2) % 3;
                    var edge = Key(at[c], at[next]);
                    var (sum, count) = edges.GetValueOrDefault(edge);
                    edges[edge] = (sum + normal, count + 1);
                    float cos = Vector3.Dot(Vector3.Normalize(posed[next] - posed[c]), Vector3.Normalize(posed[last] - posed[c]));
                    corners[at[c]] = corners.GetValueOrDefault(at[c]) + normal * MathF.Acos(Math.Clamp(cos, -1, 1));
                }
            }
            foreach (var ((a, b), (_, count)) in edges)
                if (count == 1) { ends.Add(a); ends.Add(b); }
        }

        static (Vector3, Vector3) Key(Vector3 a, Vector3 b) => (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
        Vector3 Normal(Triangle t)
        {
            var normal = Vector3.Cross(t.B - t.A, t.C - t.A);
            return normal.Length() is > 0 and var size ? normal * facing[t.Draw] / size : default;       // a sliver has no say
        }

        /// <param name="way">From the nearest point of the skin, on this triangle, to the place.</param>
        public bool Behind(Triangle t, Vector3 weights, Vector3 way)
        {
            const float On = 1e-4f;
            var rest = pieces[t.Draw].Bind!;
            Vector3[] on = [.. Enumerable.Range(0, 3).Where(c => weights[c] > On).Select(c => rest[3 * t.Face + c])];
            var (normal, end) = on.Length switch
            {
                1 => (corners.GetValueOrDefault(on[0]), ends.Contains(on[0])),
                2 => edges.GetValueOrDefault(Key(on[0], on[1])) is var (sum, count) ? (sum, count == 1) : default,
                _ => (Normal(t), false)
            };
            float depth = -Vector3.Dot(way, normal);
            // Where the skin ends, only what is straight behind it has skin over it.
            return depth > 0 && (!end || depth >= .9f * way.Length() * normal.Length());
        }
    }

    readonly record struct Corner(Vector3 Rest, Vector3 Posed);
    sealed record Ring(Corner[] Points, int[] Faces, Vector3 Centre);

    static Ring[] Boundaries(FitMap.Piece sheet, List<string> problems, out int rejected)
    {
        // Weld matching bind positions, not posed ones. This closes UV splits
        // without joining unrelated places that happen to touch in a pose.
        var ids = new Dictionary<Vector3, int>();
        var edges = new Dictionary<(int A, int B), (int Count, int Triangle)>();
        List<Corner> points = [];
        HashSet<int> split = [];
        var bind = sheet.Bind!;
        int Vertex(int i)
        {
            var rest = bind[i];
            var posed = sheet.Vertices[i].Place;
            if (!float.IsFinite(rest.LengthSquared()) || !float.IsFinite(posed.LengthSquared()))
                throw new InvalidDataException("Non-finite garment position in opening check.");
            if (!ids.TryGetValue(rest, out int id))
            {
                ids[rest] = id = points.Count;
                points.Add(new(rest * 1000, posed));
            }
            else if (Vector3.Distance(points[id].Posed, posed) > .01f) split.Add(id);
            return id;
        }
        static (int, int) Key(int a, int b) => a < b ? (a,b) : (b,a);
        void Edge(int a, int b, int triangle)
        {
            var key = Key(a, b);
            edges[key] = (edges.GetValueOrDefault(key).Count + 1, triangle);
        }
        for (int i = 0; i < bind.Length; i += 3)
        {
            if (bind[i] == bind[i+1] || bind[i] == bind[i+2] || bind[i+1] == bind[i+2]) continue;
            int a = Vertex(i), b = Vertex(i+1), c = Vertex(i+2);
            Edge(a, b, i/3);
            Edge(b, c, i/3);
            Edge(c, a, i/3);
        }

        Dictionary<int, List<int>> neighbours = [];
        void Link(int a, int b)
        {
            if (!neighbours.TryGetValue(a, out var adjacent)) neighbours[a] = adjacent = [];
            adjacent.Add(b);
        }
        foreach (var ((a,b), (count,_)) in edges)
        {
            if (count > 2) { split.Add(a); split.Add(b); }
            if (count != 1) continue;
            Link(a,b);
            Link(b,a);
        }
        if (split.Count > 0)
            problems.Add($"{split.Count} welds have a non-manifold edge or differing posed positions over 0.01 mm.");

        // Start at the most forward bind corner, then head towards larger X.
        // Neither the first edge nor its direction depends on submission order.
        (float, float, float) Start(int i) => (-points[i].Rest.Z, points[i].Rest.X, points[i].Rest.Y);
        HashSet<int> seen = [];
        List<Ring> rings = [];
        rejected = 0;
        foreach (int seed in neighbours.Keys)
        {
            if (!seen.Add(seed)) continue;
            List<int> component = [seed];
            for (int i = 0; i < component.Count; i++)
                foreach (int adjacent in neighbours[component[i]])
                    if (seen.Add(adjacent)) component.Add(adjacent);
            if (component.Any(i => neighbours[i].Count != 2 || split.Contains(i)))
            {
                rejected++;
                continue;
            }
            int here = component.MinBy(Start);
            int next = neighbours[here].MaxBy(i => (points[i].Rest.X, Start(i)));
            var corners = new Corner[component.Count];
            var faces = new int[corners.Length];
            for (int i = 0; i < corners.Length; i++)
            {
                corners[i] = points[here];
                faces[i] = edges[Key(here, next)].Triangle;
                var adjacent = neighbours[next];
                (here, next) = (next, adjacent[0] == here ? adjacent[1] : adjacent[0]);
            }
            // Average uses double accumulators. Oppositely traversed symmetric
            // loops should have the same height and sort by X.
            Vector3 centre = new(corners.Average(c => c.Rest.X), corners.Average(c => c.Rest.Y), corners.Average(c => c.Rest.Z));
            rings.Add(new(corners, faces, centre));
        }
        if (rejected > 0) problems.Add($"Skipped {rejected} branched or split boundaries.");
        if (rings.Count == 0) problems.Add("No closed openings in the selected garment draw.");
        return [.. rings.OrderByDescending(r => r.Centre.Y).ThenBy(r => r.Centre.X).ThenBy(r => r.Centre.Z)
            .ThenBy(r => r.Points[0].Rest.X).ThenBy(r => r.Points[0].Rest.Y).ThenBy(r => r.Points[0].Rest.Z)];
    }

    static Loop Profile(int index, Ring ring, FitMap.Piece[] pieces, LayerDistance.PointIndex? skin, Shell shell)
    {
        int count = ring.Points.Length;
        var samples = new Sample[2 * count];
        double length = 0, posedLength = 0;
        for (int i = 0; i < count; i++)
        {
            var a = ring.Points[i];
            var b = ring.Points[(i+1) % count];
            double step = Vector3.Distance(a.Rest, b.Rest);
            samples[2*i] = At(i, false, length, a.Rest, a.Posed);
            samples[2*i+1] = At(i, true, length + step/2, (a.Rest + b.Rest)/2, (a.Posed + b.Posed)/2);
            length += step;
            posedLength += Vector3.Distance(a.Posed, b.Posed);
        }
        double[] values = [.. samples.Where(s => s.SignedMm.HasValue).Select(s => s.SignedMm!.Value).Order()];
        int n = values.Length;
        return new(index, count, length, posedLength, ring.Centre, samples, n, values.Count(v => v < 0),
            n == 0 ? null : values[0], n == 0 ? null : (values[(n-1)/2] + values[n/2])/2, n == 0 ? null : values[^1]);

        Sample At(int edge, bool midpoint, double along, Vector3 still, Vector3 posed)
        {
            Sample Missing(string reason) => new(edge, midpoint, along, ring.Faces[edge], still, posed, null, null, null, reason);
            if (skin == null) return Missing("No skin target");
            if (!skin.Closest(posed, FitMap.ClearanceLimit, out var t, out var weights, out var point, out double distance))
                return Missing(TooFar);
            var target = pieces[t.Draw];
            var v = target.Vertices;
            int i = t.Face * 3;
            var normal = v[i].Normal * weights.X + v[i+1].Normal * weights.Y + v[i+2].Normal * weights.Z;
            var bind = target.Bind!;
            var rest = (bind[i] * weights.X + bind[i+1] * weights.Y + bind[i+2] * weights.Z) * 1000;
            if (!float.IsFinite(rest.LengthSquared()) || !float.IsFinite(normal.LengthSquared()) || normal.LengthSquared() <= 1e-12f)
                return Missing("Invalid skin position or normal");
            double depth = Vector3.Dot(posed - point, Vector3.Normalize(normal));
            return new(edge, midpoint, along, ring.Faces[edge], still, posed,
                new(target.Kind.ToString(), t.Draw, t.Face, weights, rest, point),
                Math.CopySign(distance, depth), depth, null)
                { Behind = shell.Behind(t, weights, posed - point) };
        }
    }
}

internal static partial class LayerDistance
{
    /// <summary>Reuse the layer check's bounding boxes, projection and edge
    /// tests for a batch of points against one posed triangle surface.</summary>
    internal sealed class PointIndex(Triangle[] triangles)
    {
        readonly Tree tree = new(triangles, nameof(triangles));

        public bool Closest(Vector3 point, float limit, out Triangle target, out Vector3 weights,
            out Vector3 position, out double distance)
        {
            V p = new(point);
            Box here = new(point, point);
            double limit2 = (double)limit * limit;
            Pair best = new() { Squared = double.PositiveInfinity };
            Triangle hit = default;
            Visit(0);
            distance = Math.Sqrt(best.Squared);
            target = hit;
            position = best.Q.Point;
            weights = best.Squared <= limit2 ? new Face(hit).Weights(best.Q) : default;
            return best.Squared <= limit2;

            void Visit(int node)
            {
                ref readonly var branch = ref tree.Nodes[node];
                if (Gap2(here, branch.Box) > Math.Min(limit2, best.Squared)) return;
                int child = branch.Child;
                if (child != 0)
                {
                    int near = Gap2(here, tree.Nodes[child].Box) <= Gap2(here, tree.Nodes[child+1].Box) ? 0 : 1;
                    Visit(child + near);
                    Visit(child + 1 - near);
                    return;
                }
                for (int i = branch.Start; i < branch.Start + branch.Count; i++)
                {
                    ref readonly var t = ref tree.Faces[i];
                    var face = new Face(t);
                    Pair candidate = new() { Squared = double.PositiveInfinity };
                    Corner(p, face, (p - face.A).Dot(face.Normal), false, ref candidate);
                    if (candidate.Squared > best.Squared || candidate.Squared > limit2) continue;
                    // Resolve a shared edge in original capture order, even after BVH partitioning.
                    if (candidate.Squared == best.Squared && (t.Draw, t.Face).CompareTo((hit.Draw, hit.Face)) >= 0) continue;
                    hit = t;
                    best = candidate;
                }
            }
        }
    }
}
