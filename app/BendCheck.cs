using System.IO;
using System.Numerics;
using Part = AetherFrame.MeshParts.Part;

namespace AetherFrame;

/// <summary>Where a pose changes the bend of a strap or ribbon most. A strap may curve over a shoulder at rest,
/// but when its bone weights change unevenly along it, a pose puts a jog where it should stay taut.</summary>
internal sealed record BendCheck(string Id, string Label, bool Complete, float LengthMm, float WidthMm, BendCheck.Station Worst, BendCheck.Station AtEnds, BendCheck.Station[] Stations)
{
    public const float Step = 3, Over = 6;      // mm along the strap: between two stations, and to either side of a bend
    public const float Ends = 1.5f;             // widths at either end. A strap hinges where it leaves the garment, which is no jog.

    /// <summary>A bend is the angle between the 6 mm before a place and the 6 mm after it: X within the width of the strap, Y out of its face.</summary>
    internal readonly record struct Station(float AlongMm, Vector3 RestMm, Vector3 PosedMm, Vector2? RestBend, Vector2? PosedBend, Vector2? Pixel)
    {
        public float RestDegrees => RestBend?.Length() ?? 0;
        public float PosedDegrees => PosedBend?.Length() ?? 0;
        /// <summary>A strap that dents as far as it arched before has changed by twice that.</summary>
        public float ChangeDegrees => RestBend is { } a && PosedBend is { } b ? Vector2.Distance(a, b) : 0;
    }
    readonly record struct Point(Vector3 Still, Vector3 Posed, Vector4 Clip, float Weight);
    /// <summary>Across is the way from one edge to the other, by the same two points at rest and in the pose.</summary>
    readonly record struct Line(Vector3 Still, Vector3 Posed, Vector4 Clip, float Width, Vector3 StillAcross, Vector3 PosedAcross);

    public string Summary => $"{Id}   the pose bends it by {Worst.ChangeDegrees:F1}° over {Over:F0} mm, {Worst.AlongMm:F0} of {LengthMm:F0} mm along, and its ends by up to {AtEnds.ChangeDegrees:F1}°" +
        (Worst.Pixel == null ? "   outside the picture" : "") + (Complete ? "" : "   Partial coverage");

    internal static Part[] Select(IReadOnlyList<Part> parts, string[] ids) => ids.Length == 0
        ? throw new ArgumentException("Give --bend one or more strap IDs from --list-meshes.")
        : [.. ids.Select(id => parts.FirstOrDefault(p => p.Region.Length == 0 && p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
            throw new ArgumentException($"No garment island '{id}'. Check --list-meshes for this package and fit."))];

    public static BendCheck Measure(FitMap.Piece[] pieces, SourceLookup index, Part part, int width, int height)
    {
        // Corners that share a place at rest are one, so that a texture seam doesn't cut the strap.
        var ids = new Dictionary<Vector3, int>();
        List<Vector3> rest = [], posed = [];
        List<Vector4> clip = [];
        List<(int A, int B, int C)> faces = [];
        foreach (var piece in pieces)
        {
            if (piece.Kind != FitMap.Surface.Garment || piece.Bind is not { } bind) continue;
            int Corner(int i)
            {
                if (ids.TryGetValue(bind[i], out int id)) return id;
                ids[bind[i]] = id = rest.Count;
                rest.Add(bind[i] * 1000);
                posed.Add(piece.Vertices[i].Place);
                clip.Add(piece.Vertices[i].Clip);
                return id;
            }
            for (int i = 0; i < bind.Length; i += 3)
                if (index.PartId(bind[i], bind[i + 1], bind[i + 2]) == part.Id) faces.Add((Corner(i), Corner(i + 1), Corner(i + 2)));
        }
        if (faces.Count == 0) throw new InvalidDataException($"No uniquely matched triangles for {part.Id}. Check the visible islands, equipment and LOD.");

        Line CutAt(float[] along, float at) => Cut(rest, posed, clip, faces, along, at);
        var along = Along(rest, faces);
        float length = along.Max();
        if (length < 6 * Over) throw new InvalidDataException($"{part.Id} is only {length:F0} mm long. --bend is for straps and ribbons.");
        // The way along the edges leans with the triangles. The middle line it gives doesn't, so each corner takes the nearest place
        // on that line instead, which cuts the strap square. The line is drawn without the ends, where a leaning cut is not whole.
        for (int round = 0; round < 3; round++)
        {
            float wide = CutAt(along, length / 2).Width, end = round == 0 ? wide : wide / 3;
            if (wide * 4 > length) throw new InvalidDataException($"{part.Id} is {length:F0} mm long and {wide:F0} mm wide. --bend is for straps and ribbons.");
            along = On(rest, [.. Enumerable.Range(0, 1 + (int)((length - 2 * end) / Step)).Select(k => CutAt(along, end + k * Step).Still)]);
            length = along.Max();
        }
        int count = (int)(length / Step);
        // the very ends have no cross-section to cut
        Line[] lines = [.. Enumerable.Range(0, count + 1).Select(k => CutAt(along, Math.Clamp(k * Step, .2f, length - .2f)))];
        float usual = lines.Select(l => l.Width).Order().ElementAt(lines.Length / 2);
        const int reach = (int)(Over / Step);
        Vector2? At(int k, Func<Line, Vector3> point, Func<Line, Vector3> across)
        {
            if (k < reach || k + reach > count) return null;
            Vector3 before = Vector3.Normalize(point(lines[k]) - point(lines[k - reach])), after = Vector3.Normalize(point(lines[k + reach]) - point(lines[k]));
            Vector3 way = Vector3.Normalize(before + after), face = Vector3.Normalize(Vector3.Cross(way, across(lines[k]))), side = Vector3.Cross(face, way);
            Vector3 turn = after - before;      // square to the way, as long as twice the sine of half the angle
            float angle = 2 * MathF.Asin(Math.Min(turn.Length() / 2, 1)) * 180 / MathF.PI;
            return turn.Length() < 1e-6f ? Vector2.Zero : Vector2.Normalize(new(Vector3.Dot(turn, side), Vector3.Dot(turn, face))) * angle;
        }
        var stations = lines.Select((l, k) => new Station(k * Step, l.Still, l.Posed, At(k, x => x.Still, x => x.StillAcross), At(k, x => x.Posed, x => x.PosedAcross),
            l.Clip.W > 0 && Math.Abs(l.Clip.X) <= l.Clip.W && Math.Abs(l.Clip.Y) <= l.Clip.W
                ? new((1 + l.Clip.X / l.Clip.W) * width / 2 - .5f, (1 - l.Clip.Y / l.Clip.W) * height / 2 - .5f) : null)).ToArray();
        bool AtEnd(Station s) => Math.Min(s.AlongMm, length - s.AlongMm) < Ends * usual;
        return new(part.Id, part.Label, faces.Count >= part.Triangles, length, usual,
            stations.Where(s => !AtEnd(s)).MaxBy(s => s.ChangeDegrees), stations.Where(AtEnd).MaxBy(s => s.ChangeDegrees), stations);
    }

    /// <summary>For each corner, about how far along the strap it lies: half the difference of its distances to two far corners.</summary>
    static float[] Along(List<Vector3> points, List<(int A, int B, int C)> faces)
    {
        var near = new List<(int To, float Length)>[points.Count];
        for (int i = 0; i < near.Length; i++) near[i] = [];
        foreach (var (a, b, c) in faces)
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
            {
                float length = Vector3.Distance(points[p], points[q]);
                near[p].Add((q, length));
                near[q].Add((p, length));
            }
        float[] From(int start)
        {
            var far = new float[points.Count];
            Array.Fill(far, float.PositiveInfinity);
            var queue = new PriorityQueue<int, float>();
            queue.Enqueue(start, far[start] = 0);
            while (queue.TryDequeue(out int p, out float d))
            {
                if (d > far[p]) continue;
                foreach (var (q, length) in near[p])
                    if (d + length < far[q]) queue.Enqueue(q, far[q] = d + length);
            }
            return far;
        }
        static int Last(float[] far)
        {
            if (far.Any(float.IsInfinity)) throw new InvalidDataException("The strap is in separate pieces.");
            return Array.IndexOf(far, far.Max());
        }
        int one = Last(From(faces[0].A)), other = Last(From(one));
        // Always from the front end, so that two versions of a strap read the same way.
        if (points[one].Z < points[other].Z) (one, other) = (other, one);
        float[] along = [.. From(one).Zip(From(other), (s, e) => (s - e) / 2)];
        float first = along.Min();
        return [.. along.Select(a => a - first)];
    }

    /// <summary>For each corner, where on a line the nearest place is. The line goes on straight past its ends.</summary>
    static float[] On(List<Vector3> points, Vector3[] line)
    {
        var at = new float[points.Count];
        for (int i = 0; i < at.Length; i++)
        {
            float nearest = float.PositiveInfinity, before = 0;
            for (int k = 0; k + 1 < line.Length; k++)
            {
                Vector3 way = line[k + 1] - line[k];
                float length = way.Length(), t = Vector3.Dot(points[i] - line[k], way) / (length * length);
                t = Math.Clamp(t, k == 0 ? float.NegativeInfinity : 0, k + 2 == line.Length ? float.PositiveInfinity : 1);
                float far = Vector3.DistanceSquared(points[i], line[k] + t * way);
                if (far < nearest) (nearest, at[i]) = (far, before + t * length);
                before += length;
            }
        }
        float first = at.Min();
        return [.. at.Select(a => a - first)];
    }

    /// <summary>The middle and the width of the strap where it is cut at a distance along it.</summary>
    static Line Cut(List<Vector3> rest, List<Vector3> posed, List<Vector4> clip,
        List<(int A, int B, int C)> faces, float[] along, float at)
    {
        List<Point> cuts = [];
        foreach (var (a, b, c) in faces)
        {
            var ends = new List<(int P, int Q, float T)>(2);
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
                if (along[p] < at != along[q] < at) ends.Add((p, q, (at - along[p]) / (along[q] - along[p])));
            if (ends.Count != 2) continue;
            var (e, f) = (ends[0], ends[1]);
            Vector3 On(List<Vector3> of, (int P, int Q, float T) x) => Vector3.Lerp(of[x.P], of[x.Q], x.T);
            float weight = Vector3.Distance(On(rest, e), On(rest, f));
            cuts.Add(new(On(rest, e), On(posed, e), Vector4.Lerp(clip[e.P], clip[e.Q], e.T), weight / 2));
            cuts.Add(new(On(rest, f), On(posed, f), Vector4.Lerp(clip[f.P], clip[f.Q], f.T), weight / 2));
        }
        float sum = cuts.Sum(c => c.Weight);
        if (sum <= 0) throw new InvalidDataException("The strap can't be cut across. --bend is for straps and ribbons.");
        Vector3 middle = default, placed = default;
        Vector4 seen = default;
        foreach (var c in cuts) { middle += c.Still * (c.Weight / sum); placed += c.Posed * (c.Weight / sum); seen += c.Clip * (c.Weight / sum); }

        var one = cuts.MaxBy(c => Vector3.DistanceSquared(c.Still, middle));
        var other = cuts.MaxBy(c => Vector3.DistanceSquared(c.Still, one.Still));
        // Which edge is found first is chance. Both ways round, X changes its sign at rest and in the pose alike, and so does Y.
        return new(middle, placed, seen, Vector3.Distance(one.Still, other.Still), other.Still - one.Still, other.Posed - one.Posed);
    }
}
