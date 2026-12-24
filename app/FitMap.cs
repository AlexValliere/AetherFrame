using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Triangle = AetherFrame.SurfaceIndex.Triangle;

namespace AetherFrame;

/// <summary>One rendered pose. Keep projection and millimetres separate throughout.</summary>
internal sealed class FitMap
{
    public enum Surface { Other, Body, Face, Garment }
    // See engine/inspection.cpp. Each group is one character draw, before texture alpha tests.
    public readonly record struct Vertex(Vector4 Clip, Vector3 Place, Vector3 Normal);
    public record Piece(Surface Kind, Vertex[] Vertices)
    {
        public Vector3[]? Bind { get; init; }
        /// <summary>The sides that the game shows. Older captures don't say, and count as if it showed both.</summary>
        public Sides Shown { get; init; } = Sides.Front | Sides.Back;
    }
    /// <summary>A material can hide the backs of its triangles. CounterClockwise says which way round the front is.</summary>
    [Flags]
    public enum Sides : byte { Front = 1, Back = 2, CounterClockwise = 4 }
    /// <summary>As many corners as engine/inspection.cpp keeps.</summary>
    public const int MaxVertices = 6000000;
    // Keep interpolation weights instead of a second copy of positions and normals per pixel.
    public readonly record struct Pixel(Vector3 Weights, float InverseW, int Draw, int Triangle);
    public readonly record struct Hit(int Draw, int Triangle, Vector3 Barycentric, Vector3 Position, Vector3 Normal);
    public sealed record Contact(Hit Visible, Hit Target, float VisibleMm, float TargetMm);
    public sealed record Spot(int X, int Y, int Skin, int Clothing, float Millimetres, int Pixels)
    {
        /// <summary>The part of the body and the garment island at the deepest pixel, once Name has run.</summary>
        public string? Region { get; init; }
        public string? Garment { get; init; }
    }
    /// <summary>All measured pixels on one part of the body: the deepest overlap, or the widest gap.</summary>
    public sealed record Share(string Region, int Pixels, float Millimetres, int X, int Y, string? Garment)
    {
        /// <summary>A hand that rests on a skirt overlaps it by design of the pose. The fit of the garment shows elsewhere.</summary>
        public bool Hand => Region.EndsWith("hand", StringComparison.Ordinal);
    }
    public sealed record Gaps(int Pixels, int Unmeasured, int Above10Mm, float MeanMm, float MaximumMm);
    public const float ClearanceLimit = 100;
    public const float Limit = 20;
    public const float Tolerance = .05f;
    public int Width { get; }
    public int Height { get; }
    public Piece[] Pieces { get; }
    public Gaps? Clearance { get; }
    public string?[]? Regions { get; }
    public Dictionary<string, int> RegionPixels { get; } = [];
    public Dictionary<string, int> RegionTriangles { get; } = [];
    public float[] Depth { get; }
    public int[] Target { get; }
    readonly SurfaceIndex.Intersection[] intersections = [];
    public Pixel[] Visible { get; }
    public List<Spot> Spots { get; } = [];
    public List<Share> Shares { get; } = [];
    /// <summary>How much of what is worn in a slot is seen here, and which share of its triangles is within the picture, hidden or not.</summary>
    public sealed record Presence(int Pixels, double Within);
    /// <summary>By slot, once Find has run. A slot that isn't here wasn't drawn as solid cloth, so nothing is known about it.</summary>
    public SortedDictionary<string, Presence> Worn { get; } = [];
    /// <summary>What is left of the overlap when hands don't count, if there is a hand among it.</summary>
    public (int Pixels, float Millimetres)? WithoutHands => Clearance != null || !Shares.Any(s => s.Hand) ? null :
        (Shares.Where(s => !s.Hand).Sum(s => s.Pixels), Shares.FirstOrDefault(s => !s.Hand)?.Millimetres ?? 0);

    public static Piece[] Read(string file)
    {
        using var input = File.OpenRead(file);
        using var reader = new BinaryReader(input);
        var magic = reader.ReadBytes(4).AsSpan();
        bool sides = magic.SequenceEqual("AFI4"u8);
        bool bodyOnly = magic.SequenceEqual("AFI2"u8), allSources = sides || magic.SequenceEqual("AFI3"u8);
        if (!bodyOnly && !allSources && !magic.SequenceEqual("AFI1"u8))
            throw new InvalidDataException("Unknown inspection format.");
        int count = reader.ReadInt32();
        if (count is <= 0 or > 16384) throw new InvalidDataException("Invalid inspection draw count.");
        Piece[] pieces = new Piece[count];
        int remaining = MaxVertices;
        for (int i = 0; i < count; ++i)
        {
            var kind = (Surface)reader.ReadInt32();
            int n = reader.ReadInt32();
            if (!Enum.IsDefined(kind) || n <= 0 || n > remaining || n % 3 != 0)
                throw new InvalidDataException("Invalid inspection draw.");
            pieces[i] = new(kind, new Vertex[n]);
            remaining -= n;
        }
        foreach (var piece in pieces)
        {
            var v = piece.Vertices;
            input.ReadExactly(MemoryMarshal.AsBytes(v.AsSpan()));
            for (int i = 0; i < v.Length; i++)
                v[i] = v[i] with { Place = v[i].Place * 1000 };
        }
        // AFI2 stores only Body. AFI3 adds garment and face corners in draw order.
        // Both trailers use native metres for exact source model lookup.
        if (bodyOnly || allSources)
            for (int i = 0; i < count; ++i)
                if (bodyOnly ? pieces[i].Kind == Surface.Body : pieces[i].Kind != Surface.Other)
                {
                    var positions = new Vector3[pieces[i].Vertices.Length];
                    input.ReadExactly(MemoryMarshal.AsBytes(positions.AsSpan()));
                    pieces[i] = pieces[i] with { Bind = positions };
                }
        if (sides)
            for (int i = 0; i < count; ++i)
                pieces[i] = pieces[i] with { Shown = reader.ReadByte() is > 0 and < 8 and var shown ? (Sides)shown : throw new InvalidDataException("Invalid inspection sides.") };
        if (input.Position != input.Length) throw new InvalidDataException("Incorrect inspection length.");
        return pieces;
    }

    /// <param name="incomplete">Clothes are known to be missing, perhaps all of them.</param>
    public FitMap(int width, int height, Piece[] pieces, bool clearance = false, SkinSections? sections = null, bool incomplete = false)
    {
        Width = width;
        Height = height;
        Pieces = pieces;
        Visible = new Pixel[checked(width * height)];
        Depth = new float[Visible.Length];
        Target = new int[Visible.Length];
        Array.Fill(Target, -1);
        if (sections != null) Regions = new string?[Visible.Length];
        var opposite = new List<Triangle>();
        for (int k = 0; k < pieces.Length; k++)
        {
            var (kind, v) = pieces[k];
            for (int i = 0; i < v.Length; i += 3)
            {
                var a = v[i]; var b = v[i + 1]; var c = v[i + 2];
                string? region = null;
                if (sections != null)
                {
                    if (kind == Surface.Body)
                        region = pieces[k].Bind is { } p ? sections.Lookup(p[i], p[i+1], p[i+2]) : "unknown";
                    if (kind == Surface.Face) region = "face";
                    if (region != null) RegionTriangles[region] = RegionTriangles.GetValueOrDefault(region) + 1;
                }
                Raster(a, b, c, k, i / 3, width, height, Visible, Regions, region);
                if (sections != null) continue;
                if (clearance ? IsSkin(kind) : kind == Surface.Garment)
                    opposite.Add(new(a.Place, b.Place, c.Place, a.Normal, b.Normal, c.Normal, k, i / 3));
            }
        }
        if (Regions != null)
        {
            foreach (var region in Regions)
                if (region != null) RegionPixels[region] = RegionPixels.GetValueOrDefault(region) + 1;
            return;
        }
        if (!incomplete && !pieces.Any(p => p.Kind == Surface.Garment) || (!clearance && !pieces.Any(p => IsSkin(p.Kind))))
            throw new InvalidDataException("Inspection needs skin and clothing in the character draws.");

        static bool IsSkin(Surface kind) => kind is Surface.Body or Surface.Face;
        var index = new SurfaceIndex(opposite.ToArray());
        intersections = new SurfaceIndex.Intersection[Visible.Length];
        float limit = clearance ? ClearanceLimit : Limit;
        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
        {
            for (int i = y * width; i < (y + 1) * width; ++i)
            {
                ref readonly var pixel = ref Visible[i];
                if (pixel.InverseW <= 0) continue;
                var kind = pieces[pixel.Draw].Kind;
                if (clearance ? kind != Surface.Garment : !IsSkin(kind)) continue;
                var origin = Sample(pixel.Draw, pixel.Triangle, pixel.Weights, pixel.InverseW);
                var n = origin.Normal;
                if (Vector3.Dot(origin.Position, n) >= 0) continue;
                if (index.Hit(origin.Position, -n, n, limit, out float distance, out int target, out var hit) &&
                    (clearance || distance > Tolerance))
                {
                    Depth[i] = distance;
                    Target[i] = target;
                    intersections[i] = hit;
                }
            }
        });
        if (clearance) Clearance = MeasureGaps();
        else FindSpots();
    }

    readonly Dictionary<(int Draw, int Triangle), string> named = [];

    /// <summary>The part of the body that a pixel's measurement is about, whichever of the two surfaces is in front.</summary>
    public string RegionAt(int i, SkinSections sections)
    {
        var key = Clearance == null ? (Visible[i].Draw, Visible[i].Triangle) : (Draw: Target[i], intersections[i].Triangle);
        if (named.TryGetValue(key, out string? region)) return region;
        var piece = Pieces[key.Draw];
        int j = key.Triangle * 3;
        return named[key] = piece.Kind == Surface.Face ? "face" :
            piece.Bind is { } p ? sections.Lookup(p[j], p[j + 1], p[j + 2]) : "unknown";
    }

    string? GarmentAt(int i, SourceLookup? sources)
    {
        var (draw, triangle) = Clearance == null ? (Target[i], intersections[i].Triangle) : (Visible[i].Draw, Visible[i].Triangle);
        return Pieces[draw].Bind is { } p ? sources?.PartId(p[3 * triangle], p[3 * triangle + 1], p[3 * triangle + 2]) : null;
    }

    /// <summary>Says which part of the body each measurement is on. Every pixel counts once, so hands on a lap can't hide a leg.</summary>
    public void Name(SkinSections sections, SourceLookup? sources)
    {
        var groups = new Dictionary<string, (int Pixels, int Peak)>();
        for (int i = 0; i < Target.Length; i++)
        {
            if (Target[i] < 0) continue;
            string region = RegionAt(i, sections);
            var (count, peak) = groups.GetValueOrDefault(region);
            groups[region] = (count + 1, count == 0 || Depth[i] > Depth[peak] ? i : peak);
        }
        Shares.Clear();
        Shares.AddRange(groups.Select(g => new Share(g.Key, g.Value.Pixels, Depth[g.Value.Peak],
            g.Value.Peak % Width, g.Value.Peak / Width, GarmentAt(g.Value.Peak, sources))).OrderByDescending(s => s.Millimetres));
        for (int k = 0; k < Spots.Count; k++)
        {
            int i = Spots[k].Y * Width + Spots[k].X;
            Spots[k] = Spots[k] with { Region = RegionAt(i, sections), Garment = GarmentAt(i, sources) };
        }
    }

    /// <summary>Finds what is worn in this picture. A shoe that isn't in it has no overlap either.</summary>
    public void Find(SourceLookup sources)
    {
        var slots = new string?[Pieces.Length];         // each draw is of one model
        var found = new Dictionary<string, (int Pixels, int Within, int All)>();
        for (int d = 0; d < Pieces.Length; d++)
        {
            if (Pieces[d] is not { Kind: Surface.Garment, Bind: { } p, Vertices: var v }) continue;
            for (int i = 0; i < p.Length && slots[d] == null; i += 3) slots[d] = sources.SlotOf(p[i], p[i + 1], p[i + 2]);
            if (slots[d] is not { } slot) continue;
            var (pixels, within, all) = found.GetValueOrDefault(slot);
            for (int i = 0; i < v.Length; i += 3)
            {
                if (p[i] == p[i + 1] || p[i + 1] == p[i + 2] || p[i + 2] == p[i]) continue;        // a hidden part
                all++;
                if (Inside(v[i].Clip) || Inside(v[i + 1].Clip) || Inside(v[i + 2].Clip)) within++;
            }
            found[slot] = (pixels, within, all);
        }
        foreach (ref readonly var pixel in Visible.AsSpan())
            if (pixel.InverseW > 0 && slots[pixel.Draw] is { } slot)
                found[slot] = found[slot] with { Pixels = found[slot].Pixels + 1 };
        Worn.Clear();
        foreach (var (slot, (pixels, within, all)) in found)
            if (all > 0) Worn[slot] = new(pixels, Math.Round(within / (double)all, 4));

        static bool Inside(Vector4 clip) => clip.W > 0 && Math.Abs(clip.X) <= clip.W && Math.Abs(clip.Y) <= clip.W;
    }

    public bool GarmentAt(int i) => Visible[i].InverseW > 0 && Pieces[Visible[i].Draw].Kind == Surface.Garment;

    Hit Sample(int draw, int triangle, Vector3 weights, float scale)
    {
        var vertices = Pieces[draw].Vertices;
        int i = 3 * triangle;
        ref readonly var a = ref vertices[i];
        ref readonly var b = ref vertices[i + 1];
        ref readonly var c = ref vertices[i + 2];
        var position = (weights.X * a.Place + weights.Y * b.Place + weights.Z * c.Place) / scale;
        var normal = Vector3.Normalize(weights.X * a.Normal + weights.Y * b.Normal + weights.Z * c.Normal);
        return new(draw, triangle, weights / scale, position, normal);
    }

    /// <summary>Recover both hits from the same raster and ray that produced this pixel.
    /// TargetMm projects the measured segment onto the other surface's interpolated normal.</summary>
    public Contact? ContactAt(int pixelIndex)
    {
        if ((uint)pixelIndex >= (uint)Target.Length || Target[pixelIndex] < 0) return null;
        ref readonly var p = ref Visible[pixelIndex];
        ref readonly var t = ref intersections[pixelIndex];
        var visible = Sample(p.Draw, p.Triangle, p.Weights, p.InverseW);
        var target = Sample(Target[pixelIndex], t.Triangle, t.Barycentric, 1);
        float mm = Depth[pixelIndex];
        return new(visible, target, mm, mm * Math.Clamp(Vector3.Dot(visible.Normal, target.Normal), 0, 1));
    }

    Gaps MeasureGaps()
    {
        int measured = 0, unmatched = 0, loose = 0;
        double sum = 0;
        float maximum = 0;
        for (int i = 0; i < Depth.Length; i++)
        {
            if (!GarmentAt(i)) continue;
            // A valid 0 mm gap is distinct from an absent skin triangle.
            if (Target[i] < 0) { unmatched++; continue; }
            measured++;
            float gap = Depth[i];
            if (gap > 10) loose++;
            maximum = Math.Max(maximum, gap);
            sum += gap;
        }
        return new(measured, unmatched, loose, measured == 0 ? 0 : (float)(sum / measured), maximum);
    }

    // Screen coordinates come straight from the game's vertex shader, including camera jitter.
    // Interpolate camera-relative position and normal with perspective-correct weights.
    internal static void Raster(in Vertex a, in Vertex b, in Vertex c, int draw, int triangle, int width, int height, Pixel[] visible,
        string?[]? regions = null, string? region = null, Sides shown = Sides.Front | Sides.Back)
    {
        Vector2 Project(Vector4 p) => new((1 + p.X / p.W) * width / 2 - .5f, (1 - p.Y / p.W) * height / 2 - .5f);
        if (a.Clip.W <= 0 || b.Clip.W <= 0 || c.Clip.W <= 0) return;
        var p = Project(a.Clip); var q = Project(b.Clip); var r = Project(c.Clip);
        var low = Vector2.Max(Vector2.Zero, Vector2.Min(p, Vector2.Min(q, r)));
        var high = Vector2.Min(new Vector2(width - 1, height - 1), Vector2.Max(p, Vector2.Max(q, r)));
        if (low.X > high.X || low.Y > high.Y) return;
        Vector2 u = q - p, v = r - p;
        float det = u.X * v.Y - u.Y * v.X;
        if (!float.IsFinite(det) || Math.Abs(det) < 1e-8f) return;
        if ((shown & (det > 0 != shown.HasFlag(Sides.CounterClockwise) ? Sides.Front : Sides.Back)) == 0) return;
        for (int y = (int)MathF.Ceiling(low.Y); y <= high.Y; y++)
        for (int x = (int)MathF.Ceiling(low.X); x <= high.X; x++)
        {
            float s = ((x - p.X) * v.Y - (y - p.Y) * v.X) / det;
            float t = ((y - p.Y) * u.X - (x - p.X) * u.Y) / det;
            if (s < 0 || t < 0 || s + t > 1) continue;
            float wa = (1 - s - t) / a.Clip.W, wb = s / b.Clip.W, wc = t / c.Clip.W;
            float scale = wa + wb + wc;
            ref var pixel = ref visible[y * width + x];
            if (scale <= pixel.InverseW) continue;
            if (regions != null) regions[y * width + x] = region;
            pixel = new(new(wa, wb, wc), scale, draw, triangle);
        }
    }

    /// <summary>The surface that the game shows at each pixel.</summary>
    /// <param name="sides">Which sides of a triangle count, from its draw, its number there and the sides that the game shows.</param>
    internal static Pixel[] Surfaces(int width, int height, Piece[] pieces, Func<int, int, Sides, Sides>? sides = null)
    {
        var seen = new Pixel[checked(width * height)];
        for (int k = 0; k < pieces.Length; k++)
        {
            var v = pieces[k].Vertices;
            var shown = pieces[k].Shown;
            for (int i = 0; i < v.Length; i += 3) Raster(v[i], v[i + 1], v[i + 2], k, i / 3, width, height, seen, shown: sides?.Invoke(k, i / 3, shown) ?? shown);
        }
        return seen;
    }

    /// <summary>Whether a triangle that is seen shows its front.</summary>
    internal static bool IsFront(in Vertex a, in Vertex b, in Vertex c, Sides shown)
    {
        static Vector2 Flat(Vector4 p) => new(p.X / p.W, -p.Y / p.W);
        Vector2 p = Flat(a.Clip), u = Flat(b.Clip) - p, v = Flat(c.Clip) - p;
        return u.X * v.Y - u.Y * v.X > 0 != shown.HasFlag(Sides.CounterClockwise);
    }

    // Keep even one-pixel contacts. Their centre can disappear at a different camera angle.
    void FindSpots()
    {
        var seen = new bool[Depth.Length];
        var queue = new Queue<int>();
        for (int i = 0; i < Depth.Length; i++)
        {
            if (Depth[i] == 0 || seen[i]) continue;
            int peak = i, size = 0;
            seen[i] = true;
            queue.Enqueue(i);
            while (queue.TryDequeue(out int j))
            {
                ++size;
                if (Depth[j] > Depth[peak]) peak = j;
                int x = j % Width, y = j / Width;
                for (int row = Math.Max(0, y - 1); row <= Math.Min(y + 1, Height - 1); ++row)
                for (int col = Math.Max(0, x - 1); col <= Math.Min(x + 1, Width - 1); ++col)
                {
                    int next = row * Width + col;
                    if (seen[next] || Depth[next] == 0) continue;
                    seen[next] = true;
                    queue.Enqueue(next);
                }
            }
            Spots.Add(new(peak % Width, peak / Width, Visible[peak].Draw, Target[peak], Depth[peak], size));
        }
        Spots.Sort((a, b) => b.Millimetres.CompareTo(a.Millimetres));
    }
}

/// <summary>What a picture can say about the clothes that are checked. A shoe that isn't in it has no overlap either.</summary>
internal sealed class Sight
{
    static readonly Dictionary<string, string> Names = new()
    {
        ["met"] = "head gear", ["top"] = "top", ["glv"] = "gloves", ["dwn"] = "legwear", ["sho"] = "shoes",
        ["ear"] = "earrings", ["nek"] = "necklace", ["wrs"] = "bracelets", ["rir"] = "right ring", ["ril"] = "left ring"
    };
    /// <summary>What the clothes of a slot are called, such as "shoes".</summary>
    public static string Called(string slot) => Names.GetValueOrDefault(slot, slot);
    /// <summary>With less than this share of a piece within the picture, and less than this share of the picture filled with it, next to
    /// nothing is known about it: the tip of a heel, or a cuff. A close view of a strap fills the picture.</summary>
    const double Least = .1, LeastOfPicture = .03;

    readonly FitMap map;
    readonly bool incomplete;
    readonly string[] known;        // see-through or hidden parts aren't captured, so nothing can be said of them
    readonly bool found;
    /// <summary>The slots of those clothes that nobody sees here.</summary>
    public string[] Unseen { get; }

    /// <param name="incomplete">The engine couldn't show some of the clothes, so they aren't captured either.</param>
    public Sight(FitMap map, string[] pieces, bool incomplete = false)
    {
        (this.map, this.incomplete) = (map, incomplete);
        known = [.. pieces.Where(map.Worn.ContainsKey)];
        found = map.Spots.Count > 0 || map.Clearance is { Pixels: > 0 };
        Unseen = [.. known.Where(s => map.Worn[s].Pixels == 0)];
    }

    /// <summary>None of the clothes is seen, and nothing was measured: "no overlap" would sound as if they fitted. Overlap can be found
    /// without them, on a stocking that is all under the skin or on the rest of the outfit.</summary>
    public bool Nothing => !found && known.Length > 0 && Unseen.Length == known.Length;
    /// <summary>Why nothing is known, if nothing was found and that says nothing. Skin that is found is always reported, and so is a map of the skin's sections.</summary>
    public string Unknown => found || map.Regions != null ? "" :
        string.Join("; ", new[] { incomplete ? "parts are missing" : "", Nothing ? Missing : "" }.Where(t => t != ""));
    public bool Hardly => !found && !Nothing && known.Length > 0 && known.All(Barely);
    bool Barely(string slot) => map.Worn[slot] is var worn &&
        (worn.Pixels == 0 || worn.Within < Least && worn.Pixels < LeastOfPicture * map.Width * map.Height);

    /// <summary>Which clothes aren't seen, and whether something hides them or the camera looks elsewhere.</summary>
    public string Missing
    {
        get
        {
            var behind = Unseen.Where(s => map.Worn[s].Within > 0).ToArray();
            var outside = Unseen.Except(behind).ToArray();
            return string.Join("; ", new[] { outside.Length > 0 ? Said(outside) + " not in this picture" : "", behind.Length > 0 ? Said(behind) + " hidden in this picture" : "" }.Where(t => t != ""));
        }
    }
    public string Little => string.Join(", ", known.Except(Unseen).Select(s => FormattableString.Invariant($"only {map.Worn[s].Within * 100:0.#}% of the {Said([s])}")));
    internal static string Said(string[] slots) => string.Join(", ", slots.Select(s => $"{Names.GetValueOrDefault(s, s)} ({s})"));
}
