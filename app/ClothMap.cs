using System.Collections.Concurrent;
using System.Numerics;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>Where one piece of the clothes comes through another that should cover it, such as a strap through the band over it.
/// Which one should cover the other is read from the resting model, so nobody has to name the pieces. A hand on a skirt, or two
/// sleeves that meet, have no order there and aren't counted.</summary>
internal sealed class ClothMap
{
    /// <param name="Inner">The piece that is seen, though it lies under the other one at rest.</param>
    /// <param name="Outer">The piece that it comes through.</param>
    /// <param name="X">The deepest pixel.</param>
    public sealed record Crossing(DrawnParts.Part Inner, DrawnParts.Part Outer, int Pixels, float Millimetres, int X, int Y,
        DrawnParts.Location[] Where, DrawnParts.Location[] OuterWhere);
    /// <summary>All of one mesh that comes through another, or through itself, as the cords of a net do in the crook of an arm.</summary>
    /// <param name="Pairs">Of single pieces, the most pixels first.</param>
    /// <param name="Places">Separate patches of pixels.</param>
    public sealed record Layer(Crossing[] Pairs, int Places, bool Own)
    {
        public Crossing Deepest { get; } = Pairs.MaxBy(p => p.Millimetres)!;
        public bool Itself => Deepest.Inner.Layer == Deepest.Outer.Layer;
        public int Pixels => Pairs.Sum(p => p.Pixels);
        public DrawnParts.Location[] Where { get; } = DrawnParts.MergePlaces(Pairs.SelectMany(p => p.Where));
        public DrawnParts.Location[] OuterWhere { get; } = DrawnParts.MergePlaces(Pairs.SelectMany(p => p.OuterWhere));
    }

    /// <summary>How far the inner piece stands out over the outer one at each pixel, in mm. 0 where the order is right.</summary>
    public float[] Depth { get; }
    /// <summary>The piece that is seen, and the one it comes through, or -1.</summary>
    public int[] At { get; }
    public int[] Under { get; }
    /// <summary>Distinct marked pixels. A pixel can contribute to both totals.</summary>
    public int Pixels { get; }
    public sealed record Total(int Pixels, int Places, float PeakMm);
    public Total OtherCloth { get; }
    public Total OneCloth { get; }
    /// <summary>Other cloth first, then crossings within one cloth. The most pixels first in each.</summary>
    public List<Layer> Layers { get; } = [];
    /// <summary>The largest patches, in the same order.</summary>
    public List<(int X, int Y, int Pixels)> Places { get; } = [];
    /// <summary>Loose pixels where cloth comes through, that aren't in the others.</summary>
    public int Loose { get; }
    /// <summary>Slots whose clothes lie over each other here, and weren't compared.</summary>
    public (string, string)[] Apart { get; }
    /// <summary>How far under the cloth another piece is looked for, and how far over it at rest.</summary>
    public const float Limit = FitMap.Limit, RestLimit = 30;
    /// <summary>Layers lie along each other, so their normals are within 60°. Without this, the side of a cord reaches cloth beside it.</summary>
    const float Agree = .5f;

    readonly record struct Sample(float Depth, int Triangle);
    readonly int[] layer;
    readonly HashSet<int> own = [];
    int Two(int inner, int outer) => layer[inner] * layer.Length + layer[outer];
    public bool OwnAt(int i) => Under[i] >= 0 && own.Contains(Two(At[i], Under[i]));

    /// <param name="race">For which people a slot's model is made. Models for different ones have no common resting pose, so they are not compared.</param>
    /// <param name="oneCloth">Which meshes belong together. By default only pieces of the same mesh do.</param>
    public ClothMap(int width, int height, Piece[] pieces, DrawnParts parts, IReadOnlyDictionary<string, int>? race = null,
        Func<DrawnParts.Part, DrawnParts.Part, bool>? oneCloth = null)
    {
        var seen = Surfaces(width, height, pieces);
        At = new int[seen.Length];
        Array.Fill(At, -1);
        var deepest = new Sample[seen.Length];
        var other = new Sample[seen.Length];
        layer = parts.Layers;
        // Matching material names is expensive. The answer is the same for every piece of a mesh.
        var grouped = new ConcurrentDictionary<int, bool>();
        bool Same(int inner, int outer)
        {
            if (oneCloth == null) return layer[inner] == layer[outer];
            int key = Two(inner, outer);
            if (!grouped.TryGetValue(key, out bool same))
                grouped[key] = same = oneCloth(parts.Parts[inner], parts.Parts[outer]);
            return same;
        }

        var first = new int[pieces.Length];
        var drawOf = new List<int>();
        List<SurfaceIndex.Triangle> now = [], rest = [];
        for (int d = 0; d < pieces.Length; d++)
        {
            first[d] = now.Count;
            if (pieces[d] is not { Kind: Surface.Garment, Bind: { } p, Vertices: var v }) continue;
            for (int i = 0; i < v.Length; i += 3)
            {
                int part = parts.At(d, i / 3);
                drawOf.Add(d);
                var (a, b, c) = (v[i], v[i + 1], v[i + 2]);
                // The resting model has no normals here. A triangle faces the same way as in the pose, seen from its corners' order.
                var way = Vector3.Cross(b.Place - a.Place, c.Place - a.Place);
                var flat = 1e6f * Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]);
                if (Vector3.Dot(way, a.Normal + b.Normal + c.Normal) < 0) flat = -flat;
                if (flat.LengthSquared() > 0) flat = Vector3.Normalize(flat);
                // A hidden part has no size. It keeps its place in the list, and the index leaves it out.
                now.Add(part < 0 ? default : new(a.Place, b.Place, c.Place, a.Normal, b.Normal, c.Normal, part, now.Count));
                rest.Add(part < 0 ? default : new(1000 * p[i], 1000 * p[i + 1], 1000 * p[i + 2], flat, flat, flat, part, rest.Count));
            }
        }
        var posed = new SurfaceIndex([.. now]);
        var resting = new SurfaceIndex([.. rest]);
        var apart = new ConcurrentDictionary<(string, string), bool>();

        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 4 }, () => new List<SurfaceIndex.Found>(), (y, _, below) =>
        {
            for (int i = y * width; i < (y + 1) * width; i++)
            {
                ref readonly var pixel = ref seen[i];
                if (pixel.InverseW <= 0 || pieces[pixel.Draw].Kind != Surface.Garment || parts.At(pixel.Draw, pixel.Triangle) is not (>= 0 and var inner)) continue;
                At[i] = inner;
                var self = first[pixel.Draw] + pixel.Triangle;
                var share = pixel.Weights / pixel.InverseW;
                var t = now[self];
                var place = Point(t, share);
                var normal = share.X * t.NA + share.Y * t.NB + share.Z * t.NC;
                // Whichever side is seen, out is towards the camera, which is at the origin.
                var facing = Vector3.Cross(t.B - t.A, t.C - t.A);
                if (Vector3.Dot(facing, place) > 0) facing = -facing;
                bool back = Vector3.Dot(normal, facing) < 0;
                normal = Vector3.Normalize(back ? -normal : normal);
                if (!(Vector3.Dot(place, normal) < 0)) continue;
                posed.Hits(place, -normal, normal, Limit, inner, below, Agree);
                if (below.Count == 0) continue;

                var r = rest[self];
                var home = Point(r, share);
                var up = back ? -r.NA : r.NA;
                foreach (var under in below)
                {
                    if (under.Distance <= Tolerance) continue;
                    if (!parts.Together(inner, under.Piece, race))
                    {
                        string one = parts.Parts[inner].Slot, two = parts.Parts[under.Piece].Slot;
                        apart.TryAdd(string.CompareOrdinal(one, two) < 0 ? (one, two) : (two, one), true);
                        continue;
                    }
                    if (under.Distance <= other[i].Depth) continue;
                    bool same = Same(inner, under.Piece);
                    if (same && under.Distance <= deepest[i].Depth) continue;
                    var there = under.Hit.Barycentric;
                    var target = Point(rest[under.Hit.Triangle], there);
                    // Either of the two may be a net with holes, so look from both.
                    float over = Math.Min(Reach(resting, home, up, up, under.Piece, RestLimit), Reach(resting, target, -up, up, inner, RestLimit));
                    if (!(over > Tolerance && over <= RestLimit)) continue;
                    if (Math.Min(Reach(resting, home, -up, up, under.Piece, over), Reach(resting, target, up, up, inner, over)) <= over) continue;
                    // In the pose it may lie on both sides, as laces do. Then the nearer one counts, as at rest.
                    var hit = Point(now[under.Hit.Triangle], there);
                    if (Math.Min(Reach(posed, place, normal, normal, under.Piece, under.Distance), Reach(posed, hit, -normal, normal, inner, under.Distance)) <= under.Distance) continue;
                    var sample = new Sample(under.Distance, under.Hit.Triangle);
                    if (sample.Depth > deepest[i].Depth) deepest[i] = sample;
                    if (!same) other[i] = sample;
                }
            }
            return below;
        }, _ => { });

        Apart = [.. apart.Keys.Order()];

        // Preserve the original winners within one cloth. Count a crossing through other cloth
        // independently, even where a deeper crossing within one cloth covers part of its patch.
        int candidates = 0;
        for (int i = 0; i < deepest.Length; i++)
        {
            if (deepest[i].Depth == 0) continue;
            candidates++;
            if (deepest[i] == other[i]) deepest[i] = default;
        }

        var key = new int[seen.Length];
        void Measure(Sample[] samples, bool same)
        {
            int Outer(int i) => now[samples[i].Triangle].Piece;
            int Deepest(IEnumerable<int> pixels) => pixels.MaxBy(i => samples[i].Depth);
            DrawnParts.Place? OuterPlace(int i)
            {
                int triangle = samples[i].Triangle, draw = drawOf[triangle];
                return parts.PlaceAt(draw, triangle - first[draw]);
            }
            Crossing Pair(IGrouping<(int Inner, int Outer), int> pixels)
            {
                int peak = Deepest(pixels);
                return new(parts.Parts[pixels.Key.Inner], parts.Parts[pixels.Key.Outer], pixels.Count(), samples[peak].Depth, peak % width, peak / width,
                    DrawnParts.CountPlaces(pixels.Select(i => parts.PlaceAt(seen[i].Draw, seen[i].Triangle))),
                    DrawnParts.CountPlaces(pixels.Select(OuterPlace)));
            }
            Layer ByMesh(IGrouping<int, List<int>> group)
            {
                if (same) own.Add(group.Key);
                var pairs = group.SelectMany(p => p).GroupBy(i => (At[i], Outer(i))).Select(Pair)
                    .OrderByDescending(c => c.Pixels).ThenBy(c => c.Inner.Id, StringComparer.Ordinal).ThenBy(c => c.Outer.Id, StringComparer.Ordinal);
                return new([.. pairs], group.Count(), same);
            }
            // Patches are still keyed by the two meshes. Grouping meshes must never join patches.
            for (int i = 0; i < key.Length; i++) key[i] = samples[i].Depth == 0 ? -1 : Two(At[i], Outer(i));
            List<List<int>> patches = [];
            foreach (var (patch, solid) in Patches.Of(width, key))
            {
                if (solid) patches.Add(patch);
                else foreach (int i in patch) samples[i] = default;
            }
            Layers.AddRange(patches.GroupBy(p => key[p[0]]).Select(ByMesh)
                .OrderByDescending(l => l.Pixels).ThenBy(l => l.Deepest.Inner.Id, StringComparer.Ordinal));
            Places.AddRange(patches.OrderByDescending(p => p.Count)
                .Select(p => (Peak: Deepest(p), p.Count)).Select(p => (p.Peak % width, p.Peak / width, p.Count)));
        }
        Measure(other, false);
        Measure(deepest, true);

        // At overlaps the colour and the pointer both describe the crossing through other cloth.
        Depth = new float[seen.Length];
        Under = new int[seen.Length];
        for (int i = 0; i < Depth.Length; i++)
        {
            var sample = other[i].Depth > 0 ? other[i] : deepest[i];
            Depth[i] = sample.Depth;
            Under[i] = sample.Depth > 0 ? now[sample.Triangle].Piece : -1;
            if (sample.Depth > 0) Pixels++;
        }
        Loose = candidates - Pixels;
        Total Sum(IEnumerable<Layer> layers) => new(layers.Sum(l => l.Pixels), layers.Sum(l => l.Places),
            layers.Select(l => l.Deepest.Millimetres).DefaultIfEmpty().Max());
        OtherCloth = Sum(Layers.Where(l => !l.Own));
        OneCloth = Sum(Layers.Where(l => l.Own));
    }

    static Vector3 Point(in SurfaceIndex.Triangle t, Vector3 share) => share.X * t.A + share.Y * t.B + share.Z * t.C;

    /// <summary>How far away a piece is along a ray, or infinity.</summary>
    static float Reach(SurfaceIndex index, Vector3 from, Vector3 along, Vector3 facing, int piece, float limit) =>
        index.Hit(from, along, facing, limit, out float distance, out _, out _, only: piece, agree: Agree) ? distance : float.PositiveInfinity;
}
