using System.Numerics;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>Skin seen between pieces of clothing that covered it at rest. The photograph and
/// the views around the character use the same test and share the resting cloth index.</summary>
internal sealed class GapMap
{
    public const float CoverMm = 15, SamePlaceMm = 30;
    public const int Sides = 36, OpenWorkLimit = 10;
    public sealed record Direction(int Yaw, int Pitch);
    /// <param name="Pieces">The pieces round it, the one with the longest share of its edge first.</param>
    public sealed record Patch(int X, int Y, int Pixels, int CoveredPixels, double AreaMm2, string Region,
        string[] Pieces, Vector3 RestMm, Vector3 PosedMm, Direction? Direction)
    {
        /// <summary>The part of it where the skin turns its hidden back to the camera. The engine leaves that out, so one looks inside there.</summary>
        public double InsideMm2 { get; init; }
        public int InsidePixels { get; init; }
        /// <summary>For each of the pieces.</summary>
        public string[] Materials { get; init; } = [];
        internal string[] Meshes { get; init; } = [];
        internal int[] Marked { get; init; } = [];
        internal int[] Inside { get; init; } = [];
        /// <summary>Which spots of the resting skin it shows, 4 mm wide, and which eighths of each. Without the eighths, all of it.</summary>
        internal int[] Skin { get; init; } = [];
        internal byte[] Eighths { get; init; } = [];
        /// <summary>From where the photograph was taken that shows it.</summary>
        internal Direction? Taken { get; init; }
    }
    public sealed record View(Patch[] Patches, Patch[] BareAtRest, string[] Seen, Dictionary<string, int> OpenWork)
    {
        internal int[] Marked => [.. Patches.SelectMany(p => p.Marked)];
        /// <summary>Openings that aren't judged, because they touch open work or lie between models for different people.
        /// A comparison has to know that something is open there.</summary>
        internal Patch[] Unjudged { get; init; } = [];
        /// <summary>Slots whose models are made for different people, so that their resting models say nothing about an opening between them.</summary>
        public (string, string)[] Apart { get; init; } = [];
        /// <summary>Every spot of the resting skin that this view shows, and from where.</summary>
        internal int[] Skin { get; init; } = [];
        internal byte[] Eighths { get; init; } = [];
        internal Direction? From { get; init; }

        /// <summary>A photograph. What it shows is compared with the sides near it, like the patches of those.</summary>
        public View TakenFrom(CameraPose camera)
        {
            Direction from = new((int)Math.Round((camera.Yaw + 360) % 360), (int)Math.Round(camera.Pitch));
            Patch[] All(Patch[] patches) => [.. patches.Select(p => p with { Taken = from })];
            return this with { From = from, Patches = All(Patches), BareAtRest = All(BareAtRest), Unjudged = All(Unjudged) };
        }

        // A net may have hundreds of openings on one side and just one in the picture.
        public View Exclude(Dictionary<string, int> openWork)
        {
            bool Keep(Patch p) => !Touches(p, openWork);
            return openWork.Count == 0 ? this : this with
            {
                Patches = [.. Patches.Where(Keep)], BareAtRest = [.. BareAtRest.Where(Keep)], OpenWork = openWork,
                Unjudged = [.. Unjudged, .. Patches.Concat(BareAtRest).Where(p => !Keep(p))]
            };
        }
    }
    public static bool Touches(Patch patch, Dictionary<string, int> openWork) => patch.Meshes.Any(openWork.ContainsKey);

    public sealed record Place(Patch Largest, int Sides, string[] Pieces, string CameraArguments)
    {
        internal string[] Materials { get; init; } = [];
        /// <summary>The spots of skin that it shows from all sides together.</summary>
        internal int[] Skin { get; init; } = [];
    }
    public sealed record Round(Place[] Places, Patch[] BareAtRest, Dictionary<string, int> OpenWork)
    {
        internal CameraPose Camera { get; init; } = new(0, 0, 0, 0, 0, 0, false);
        internal Patch[] Patches { get; init; } = [];
        internal Patch[] Unjudged { get; init; } = [];
        internal (string, string)[] Apart { get; init; } = [];
        /// <summary>What each view shows of the resting skin, in order for a binary search.</summary>
        internal (Direction? From, int[] Spots, byte[] Eighths)[] Skin { get; init; } = [];
        /// <summary>The material of each mesh.</summary>
        internal IReadOnlyDictionary<string, string> Meshes { get; init; } = new Dictionary<string, string>();

        /// <summary>The same moment without the meshes that another one showed to be open work.</summary>
        public Round Exclude(Dictionary<string, int> openWork)
        {
            bool Keep(Patch p) => !Touches(p, openWork);
            var patches = Patches.Where(Keep).ToArray();
            return this with
            {
                Patches = patches, Places = GapMap.Places(patches, Camera), BareAtRest = [.. BareAtRest.Where(Keep)], OpenWork = openWork,
                Unjudged = [.. Unjudged, .. Patches.Concat(BareAtRest).Where(p => !Keep(p))]
            };
        }
    }
    public sealed record Survey(CameraPose Camera, View[] Views, string NotMeasured = "")
    {
        internal IReadOnlyDictionary<string, string> Meshes { get; init; } = new Dictionary<string, string>();

        /// <summary>A close-up can identify open work that none of the wider views resolved.</summary>
        public Round Finish(params IEnumerable<View> pictures)
        {
            var all = Views.Concat(pictures).ToList();
            var open = all.SelectMany(v => v.OpenWork).GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.Max(p => p.Value));
            var filtered = Views.Select(v => v.Exclude(open)).ToList();
            Patch[] patches = [.. filtered.SelectMany(v => v.Patches)];
            return new(GapMap.Places(patches, Camera), [.. filtered.SelectMany(v => v.BareAtRest)], open)
            {
                Camera = Camera, Patches = patches, Meshes = Meshes, Apart = [.. filtered.SelectMany(v => v.Apart).Distinct().Order()],
                Unjudged = Once(filtered.Concat(all.Skip(Views.Length).Select(v => v.Exclude(open))).SelectMany(v => v.Unjudged)),
                Skin = [.. all.Select(v => (v.From, v.Skin, v.Eighths))]
            };
        }
    }

    // The holes of a net show in up to 36 views. Keep the largest sighting, and others only where they show more skin beside the same meshes.
    // Those of the pictures come last: their positions are in the axes of other cameras.
    static Patch[] Once(IEnumerable<Patch> patches)
    {
        HashSet<(string, int)> known = [];
        List<Patch> kept = [];
        foreach (var patch in patches.OrderBy(p => p.Direction == null).ThenByDescending(p => p.AreaMm2))
        {
            string meshes = string.Join(' ', patch.Meshes);
            if (patch.Skin.Count(s => known.Add((meshes, s))) > 0) kept.Add(patch with { Marked = [], Inside = [] });
        }
        return [.. kept];
    }

    // The second time, two places with skin in common are one, as in the list at the end.
    static Place[] Places(IEnumerable<Patch> patches, CameraPose camera) => [.. Group(Group(patches, p => p), g => g[0], g => [.. g.SelectMany(p => p.Skin).Distinct()]).Select(places =>
    {
        var g = places.SelectMany(p => p).ToList();
        var around = g.SelectMany(p => p.Pieces.Zip(p.Materials)).DistinctBy(p => p.First).ToArray();
        return new Place(g[0], g.Select(p => p.Direction).Distinct().Count(), [.. around.Select(p => p.First)], Aim(g[0], camera))
            { Materials = [.. around.Select(p => p.Second)], Skin = [.. g.SelectMany(p => p.Skin).Distinct()] };
    })];

    /// <summary>A close-up of a patch. "camera now" gives the equivalent target in the character's axes, even
    /// when the original shot followed the neck or a foot.</summary>
    public static string Aim(Patch patch, CameraPose camera)
    {
        var offset = Vector3.Transform(patch.PosedMm + (float)camera.Distance * Vector3.UnitZ, ToCharacter(camera));
        var (yaw, pitch) = patch.Direction is { } d ? (d.Yaw, d.Pitch) : (Math.Round((camera.Yaw + 360) % 360), Math.Round(camera.Pitch));
        return FormattableString.Invariant($"--camera {yaw} {pitch} 650 {camera.X + offset.X:F1} {camera.Y + offset.Y:F1} {camera.Z + offset.Z:F1}{(camera.Follow ? " follow" : "")}");
    }

    // The hidden sides of her skin come after the recorded draws, as draws of their own.
    readonly Piece[] pieces;
    readonly int first;
    readonly int[] recorded;
    readonly DrawnParts parts;
    readonly SkinSections sections;
    readonly bool[] worn;
    readonly SurfaceIndex cloth;
    // For a part of the skin, the pieces with which it has a common resting pose, or null for all of them.
    readonly bool[]?[] fitting;
    readonly bool compare;
    public string[] Worn { get; }
    /// <inheritdoc cref="DrawnParts.Garments"/>
    public SortedDictionary<string, string> Garments => parts.Garments;

    /// <param name="race">For which people a slot's model is made. Models for different ones have no common resting pose.</param>
    /// <param name="compare">Keep what a comparison with another version needs.</param>
    public GapMap(Piece[] pieces, DrawnParts parts, SkinSections sections, IReadOnlySet<string> wornSlots,
        IReadOnlyDictionary<string, int>? race = null, bool compare = true)
    {
        const FitMap.Sides both = FitMap.Sides.Front | FitMap.Sides.Back;
        first = pieces.Length;
        recorded = [.. Enumerable.Range(0, pieces.Length), .. Enumerable.Range(0, pieces.Length)
            .Where(d => pieces[d] is { Kind: Surface.Body, Bind: not null, Shown: var shown } && (shown & both) != both)];
        this.pieces = [.. recorded.Select((from, d) => d < pieces.Length ? pieces[from] : pieces[from] with { Shown = pieces[from].Shown ^ both })];
        this.compare = compare;
        this.parts = parts;
        this.sections = sections;
        // The game's shorts can have the same shader as a dress. Only equipped slots
        // count, and only on triangles matched to their models by their resting corners.
        worn = [.. parts.Parts.Select(p => p.Garment && wornSlots.Contains(p.Slot))];
        Worn = [.. parts.Parts.Where((_, i) => worn[i]).Select(p => p.Slot).Distinct().Order()];
        List<SurfaceIndex.Triangle> rest = [];
        for (int d = 0; d < pieces.Length; d++)
        {
            if (pieces[d] is not { Kind: Surface.Garment, Bind: { } p }) continue;
            for (int i = 0; i < p.Length; i += 3)
            {
                int part = parts.At(d, i / 3);
                if (part < 0 || !worn[part]) continue;
                var n = RestNormal(pieces[d], i);
                rest.Add(new(1000 * p[i], 1000 * p[i + 1], 1000 * p[i + 2], n, n, n, part));
            }
        }
        cloth = new([.. rest]);
        fitting = [.. parts.Parts.Select((skin, i) => skin.Garment || Enumerable.Range(0, worn.Length).All(j => parts.Together(i, j, race)) ? null
            : Enumerable.Range(0, worn.Length).Select(j => parts.Together(i, j, race)).ToArray())];
    }

    // At rest we only have positions. Use the posed normals to choose the sign of the winding.
    static Vector3 RestNormal(Piece piece, int i)
    {
        var p = piece.Bind!;
        var v = piece.Vertices;
        var flat = 1e6f * Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]);
        var way = Vector3.Cross(v[i + 1].Place - v[i].Place, v[i + 2].Place - v[i].Place);
        if (Vector3.Dot(way, v[i].Normal + v[i + 1].Normal + v[i + 2].Normal) < 0) flat = -flat;
        return flat.LengthSquared() > 0 ? Vector3.Normalize(flat) : default;
    }

    // 4 mm of the resting skin each way, as one number, and which eighth of that it is.
    static void Add(Dictionary<int, byte> skin, Vector3 mm)
    {
        static int Step(float mm) => Math.Clamp((int)MathF.Floor(mm / 4) + 512, 0, 1023);
        static int Half(float mm) => (int)MathF.Floor(mm / 2) & 1;
        int cell = Step(mm.X) << 20 | Step(mm.Y - 2048) << 10 | Step(mm.Z);
        skin[cell] = (byte)(skin.GetValueOrDefault(cell) | 1 << (Half(mm.X) << 2 | Half(mm.Y) << 1 | Half(mm.Z)));
    }

    // In order for a binary search.
    static (int[] Spots, byte[] Eighths) Sorted(Dictionary<int, byte> skin)
    {
        var (spots, eighths) = (skin.Keys.ToArray(), skin.Values.ToArray());
        Array.Sort(spots, eighths);
        return (spots, eighths);
    }

    Vector3 Rest(in Pixel pixel)
    {
        var p = pieces[pixel.Draw].Bind!;
        int k = pixel.Triangle * 3;
        var b = pixel.Weights / pixel.InverseW;
        return 1000 * (b.X * p[k] + b.Y * p[k + 1] + b.Z * p[k + 2]);
    }

    public View Picture(int width, int height, double lens = Lens.Usual) =>
        Measure(width, height, Surfaces(width, height, pieces), null, 2000 * Math.Tan(lens * Math.PI / 360) / height);

    View Measure(int width, int height, Pixel[] seen, Direction? direction, double pixelAtOneMetre = 0)
    {
        var done = new bool[seen.Length];
        var visible = new bool[worn.Length];
        List<Patch> gaps = [], bare = [], unjudged = [];
        List<int> patch = [];
        Dictionary<string, int> holes = [];
        Dictionary<int, int> border = [];
        Dictionary<int, byte> skin = [];
        HashSet<(string, string)> apart = [];
        bool Skin(in Pixel p) => p.InverseW > 0 && pieces[p.Draw] is { Kind: Surface.Body, Bind: not null };
        int Cloth(in Pixel p) => p.InverseW > 0 && pieces[p.Draw].Kind == Surface.Garment ? parts.At(p.Draw, p.Triangle) : -1;

        for (int start = 0; start < seen.Length; start++)
        {
            if (done[start]) continue;
            if (!Skin(seen[start]))
            {
                if (direction == null && Cloth(seen[start]) is >= 0 and var part) visible[part] = worn[part];
                continue;
            }
            patch.Clear();
            border.Clear();
            patch.Add(start);
            done[start] = true;
            bool closed = true;
            double area = 0, inside = 0;
            long sumX = 0, sumY = 0;
            for (int i = 0; i < patch.Count; ++i)
            {
                int at = patch[i], x = at % width, y = at / width;
                sumX += x;
                sumY += y;
                double mm = direction == null ? pixelAtOneMetre / seen[at].InverseW : 1;
                area += mm * mm;
                if (seen[at].Draw >= first) inside += mm * mm;
                for (int row = y - 1; row <= y + 1; ++row)
                for (int col = x - 1; col <= x + 1; ++col)
                {
                    if ((uint)row >= height || (uint)col >= width) { closed = false; continue; }
                    int next = row * width + col;
                    if (done[next]) continue;
                    if (Skin(seen[next]))
                    {
                        done[next] = true;
                        patch.Add(next);
                    }
                    else if (closed)
                    {
                        int part = Cloth(seen[next]);
                        if (part < 0 || !worn[part]) closed = false;
                        else border[part] = border.GetValueOrDefault(part) + 1;
                    }
                }
            }
            if (compare)
                foreach (int i in patch) Add(skin, Rest(seen[i]));
            if (!closed || area < 1) continue;

            int covered = 0, unsure = 0;
            HashSet<(string, string)> strangers = [];
            Dictionary<int, byte> spots = [];
            Vector3 home = default, now = default;
            Dictionary<string, int> regions = [];
            foreach (int i in patch)
            {
                ref readonly var pixel = ref seen[i];
                var piece = pieces[pixel.Draw];
                var p = piece.Bind!;
                var v = piece.Vertices;
                int k = pixel.Triangle * 3;
                var b = pixel.Weights / pixel.InverseW;
                var point = Rest(pixel);
                Add(spots, point);
                home += point;
                now += b.X * v[k].Place + b.Y * v[k + 1].Place + b.Z * v[k + 2].Place;
                string region = sections.Lookup(p[k], p[k + 1], p[k + 2]);
                regions[region] = regions.GetValueOrDefault(region) + 1;
                var n = RestNormal(piece, k);
                int own = parts.At(recorded[pixel.Draw], pixel.Triangle);
                var fits = own < 0 ? null : fitting[own];
                if (cloth.Hit(point, n, n, CoverMm, out _, out _, out _, include: fits)) covered++;
                else if (fits != null && cloth.Hit(point, n, n, CoverMm, out _, out int stranger))
                {
                    unsure++;
                    strangers.Add((parts.Parts[own].Slot, parts.Parts[stranger].Slot));
                }
            }
            int count = patch.Count;
            DrawnParts.Part[] around = [.. border.OrderByDescending(b => b.Value).Select(b => parts.Parts[b.Key])];
            string[] meshes = [.. around.Select(p => p.Layer).Distinct()];
            foreach (string mesh in meshes) holes[mesh] = holes.GetValueOrDefault(mesh) + 1;
            var shown = Sorted(spots);
            var found = new Patch((int)(sumX / count), (int)(sumY / count), count, covered, area,
                regions.MaxBy(r => r.Value).Key, [.. around.Select(p => p.Id)], home / count, now / count, direction)
            {
                Materials = [.. around.Select(p => DrawnParts.MaterialName(p.Material))], Meshes = meshes, Skin = shown.Spots, Eighths = shown.Eighths,
                InsideMm2 = inside, InsidePixels = patch.Count(i => seen[i].Draw >= first),
                Marked = direction == null ? [.. patch] : [], Inside = direction == null ? [.. patch.Where(i => seen[i].Draw >= first)] : []
            };
            if (covered * 2 > count) gaps.Add(found);
            else if ((covered + unsure) * 2 <= count) bare.Add(found);
            else
            {
                unjudged.Add(found);
                apart.UnionWith(strangers);
            }
        }
        var open = holes.Where(h => h.Value > OpenWorkLimit).ToDictionary();
        var all = Sorted(skin);
        return new View([.. gaps.OrderByDescending(g => g.AreaMm2)], [.. bare.OrderByDescending(g => g.AreaMm2)],
            [.. parts.Parts.Where((_, i) => visible[i]).Select(p => p.Slot).Distinct().Order()], open)
            { Unjudged = [.. unjudged], Apart = [.. apart.Order()], Skin = all.Spots, Eighths = all.Eighths, From = direction }.Exclude(open);
    }

    /// <summary>Keep the largest sighting as the centre. Two patches in one direction count as one sighting.
    /// A slit that goes round an arm has its middle elsewhere in each view, so patches that show the same skin are one place too.</summary>
    /// <param name="skin">If an item shows more skin than its patch.</param>
    public static List<List<T>> Group<T>(IEnumerable<T> items, Func<T, Patch> patch, Func<T, int[]>? skin = null)
    {
        List<(List<T> Items, HashSet<int> Skin)> groups = [];
        foreach (var item in items.OrderByDescending(i => patch(i).AreaMm2))
        {
            var at = patch(item);
            var shown = skin?.Invoke(item) ?? at.Skin;
            // It may fit several, such as a small patch between two openings.
            var group = groups.Where(g => Near(patch(g.Items[0]), at) || g.Skin.Overlaps(shown))
                .OrderBy(g => Vector3.DistanceSquared(patch(g.Items[0]).RestMm, at.RestMm)).FirstOrDefault();
            if (group.Items == null) groups.Add(([item], [.. shown]));
            else
            {
                group.Items.Add(item);
                group.Skin.UnionWith(shown);
            }
        }
        return [.. groups.Select(g => g.Items)];
    }

    public static bool Same(Patch a, Patch b) => Near(a, b) || a.Skin.Intersect(b.Skin).Any();
    public static bool Near(Patch a, Patch b) => Vector3.DistanceSquared(a.RestMm, b.RestMm) <= SamePlaceMm * SamePlaceMm;

    const float Rad = MathF.PI / 180;
    static Matrix4x4 ToCharacter(CameraPose camera) =>
        Matrix4x4.CreateRotationX((float)-camera.Pitch * Rad) * Matrix4x4.CreateRotationY((float)camera.Yaw * Rad);

    public Survey Scan(CameraPose camera)
    {
        if (Worn.Length == 0) return new(camera, [], "no matching opaque clothes");
        if (!pieces.Any(p => p is { Kind: Surface.Body, Bind: not null })) return new(camera, [], "no body skin recorded");
        const float far = 20000;
        // Place is in the recorded camera's axes. Restore the character's axes, including
        // the pitch of the original camera, before choosing a fixed grid of --views angles.
        var restore = ToCharacter(camera);
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        var points = new Vector3[pieces.Length][];
        for (int d = 0; d < pieces.Length; ++d)
        {
            var v = pieces[d].Vertices;
            // Screen-only draws (irises) have clips but no positions.
            if (pieces[d].Kind == Surface.Other && v.All(a => a.Place == default)) { points[d] = []; continue; }
            var p = points[d] = new Vector3[v.Length];
            for (int i = 0; i < v.Length; ++i)
            {
                p[i] = Vector3.Transform(v[i].Place, restore);
                if (pieces[d].Kind == Surface.Other) continue;
                low = Vector3.Min(low, p[i]);
                high = Vector3.Max(high, p[i]);
            }
        }
        var mid = (low + high) / 2;
        var size = high - low;
        float across = new Vector2(size.X, size.Z).Length();
        float margin = far / (far - size.Length() / 2);
        // A stray corner can put the bounds metres outside the character. Avoid
        // allocating an unbounded raster or silently changing the 1 mm sampling.
        const int pixelBudget = 16_000_000;
        if (!(margin >= 1 && (across * margin + 6) * (size.Length() * margin + 6) <= pixelBudget))
            return new(camera, [], "model too large for the 1 mm views");
        // Centre on a pixel boundary for every recording, with a little room for perspective.
        int width = 2 * (int)Math.Ceiling(across * margin / 2) + 4;
        int height = 2 * (int)Math.Ceiling(size.Length() * margin / 2) + 4;
        View[] views = new View[Sides];
        int workers = Math.Min(4, pixelBudget / (width * height));
        Parallel.For(0, Sides, new ParallelOptions { MaxDegreeOfParallelism = workers },
            () => new Pixel[checked(width * height)], (side, _, seen) =>
        {
            Array.Clear(seen);
            var direction = new Direction(15 + side % 18 * 20, side < 18 ? 0 : 20);
            var (sy, cy) = MathF.SinCos(direction.Yaw * Rad);
            var (sp, cp) = MathF.SinCos(direction.Pitch * Rad);
            Vector3 back = new(sy * cp, sp, cy * cp), right = new(cy, 0, -sy), up = Vector3.Cross(back, right);
            Vertex Turn(Vector3 p)
            {
                var q = p - mid;
                return new(new(2 * far * Vector3.Dot(q, right) / width, 2 * far * Vector3.Dot(q, up) / height,
                    0, far - Vector3.Dot(q, back)), default, default);
            }
            for (int d = 0; d < points.Length; ++d)
            {
                var p = points[d];
                for (int i = 0; i < p.Length; i += 3)
                    Raster(Turn(p[i]), Turn(p[i + 1]), Turn(p[i + 2]), d, i / 3, width, height, seen, shown: pieces[d].Shown);
            }
            views[side] = Measure(width, height, seen, direction);
            return seen;
        }, _ => { });
        return new(camera, views) { Meshes = parts.Parts.DistinctBy(p => p.Layer).ToDictionary(p => p.Layer, p => DrawnParts.MaterialName(p.Material)) };
    }
}
