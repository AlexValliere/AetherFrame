using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace AetherFrame;

/// <summary>Two triangle samples from one measured ray. Every position here is in mm.</summary>
internal sealed record ContactSource(int X, int Y, string Mode, ContactSource.Side Visible, ContactSource.Side Target)
{
    internal sealed record Side(string Surface, int Draw, int Triangle, Vector3 Barycentric,
        Vector3 PositionMm, Vector3 Normal, float NormalDistanceMm, Vector3[] PosedCornersMm,
        Vector3? RestMm, Vector3[]? RestCornersMm, string Match, SourceLookup.Face? Source);

    static Side Sample(FitMap map, SourceLookup? index, FitMap.Hit hit, float distance)
    {
        var piece = map.Pieces[hit.Draw];
        int i = hit.Triangle * 3;
        Vector3[] posed = [piece.Vertices[i].Place, piece.Vertices[i+1].Place, piece.Vertices[i+2].Place];
        Vector3[]? corners = null;
        Vector3? point = null;
        SourceLookup.Face? face = null;
        string match = "No original positions";
        if (piece.Bind is { } p)
        {
            var a = p[i]; var b = p[i+1]; var c = p[i+2];
            var w = hit.Barycentric;
            corners = [a * 1000, b * 1000, c * 1000];
            point = (a * w.X + b * w.Y + c * w.Z) * 1000;
            // Face draws are outside the equipment table, even when they coincide with a neck edge.
            if (piece.Kind == FitMap.Surface.Face) match = "Face draw outside equipment";
            else
            {
                face = index?.Lookup(a, b, c);
                match = face != null ? "Exact" : index?.IsAmbiguous(a, b, c) == true ?
                    "Ambiguous equipment triangle" : "No equipment match";
            }
        }
        return new(piece.Kind.ToString(), hit.Draw, hit.Triangle, hit.Barycentric,
            hit.Position, hit.Normal, distance, posed, point, corners, match, face);
    }

    public static ContactSource? At(FitMap map, SourceLookup? index, int pixel)
    {
        if (map.ContactAt(pixel) is not { } pair) return null;
        return new(pixel % map.Width, pixel / map.Width, map.Clearance == null ? "Clipping" : "Clearance",
            Sample(map, index, pair.Visible, pair.VisibleMm), Sample(map, index, pair.Target, pair.TargetMm));
    }

    public static int Peak(FitMap map)
    {
        if (map.Spots.FirstOrDefault() is { } spot) return spot.Y * map.Width + spot.X;
        if (map.Clearance == null) return -1;
        int best = -1;
        for (int i = 0; i < map.Target.Length; i++)
            if (map.Target[i] >= 0 && (best < 0 || map.Depth[i] > map.Depth[best])) best = i;
        return best;
    }

    public static bool AllSpots(string[] args) =>
        args is [var word] && word.Equals("all-spots", StringComparison.OrdinalIgnoreCase);

    public static int Pixel(string[] args, int width, int height)
    {
        if (args is [var word] && word.Equals("peak", StringComparison.OrdinalIgnoreCase)) return -1;
        if (args is [var col, var row] && int.TryParse(col, out int x) && int.TryParse(row, out int y) &&
            (uint)x < width && (uint)y < height) return y * width + x;
        throw new ArgumentException($"Use --source peak, --source X Y within 0–{width-1}, 0–{height-1}, or --source all-spots for Clipping.");
    }

    const string Units = "Millimetres. Posed coordinates are camera relative. Rest is native model space. Pixel origin is top left. Indices start at zero. Packed weights use 255 per unit.";
    const string Method = "Visible ray length and its projection onto the interpolated target normal. Only unique matches carry equipment IDs.";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };

    public static void Save(string file, FitMap map, SourceLookup? index, int pixel)
    {
        int i = pixel < 0 ? Peak(map) : pixel;
        var report = new
        {
            map.Width, map.Height, Request = pixel < 0 ? "peak" : $"{pixel % map.Width} {pixel / map.Width}",
            Units, Method = Method + " Null contact means unmeasured.",
            MissingSlots = index?.MissingSlots, Contact = At(map, index, i)
        };
        File.WriteAllText(file, JsonSerializer.Serialize(report, Json));
    }

    /// <summary>Trace the peak of each connected overlap on the very map used to draw it.
    /// Neither the annotation limit on the image nor grouping by body part applies here.</summary>
    public static void SaveSpots(string file, FitMap map, SourceLookup? index, string[] leftOut, Sight sight)
    {
        if (map.Clearance != null || map.Regions != null)
            throw new ArgumentException("--source all-spots requires a Clipping map.");
        var report = new
        {
            map.Width, map.Height, Request = "all-spots", Units,
            Method = Method + " One peak per eight-connected overlap. Null Pixels means unmeasured. Zero means no overlap found in this view.",
            MissingSlots = index?.MissingSlots, LeftOut = leftOut, sight.Unseen, sight.Unknown,
            Pixels = sight.Unknown == "" ? map.Spots.Sum(s => s.Pixels) : (int?)null,
            Contact = At(map, index, Peak(map)),
            Spots = map.Spots.Select(s => new { Spot = s, Contact = At(map, index, s.Y * map.Width + s.X) })
        };
        // A noisy view can have thousands of single-pixel spots. Stream their corner tables.
        using var output = File.Create(file);
        JsonSerializer.Serialize(output, report, Json);
    }

    public string Describe()
    {
        static string V(Vector3 p) => $"{p.X:F3}  {p.Y:F3}  {p.Z:F3}";
        var text = new StringBuilder();
        text.AppendLine($"Pixel {X}, {Y}    ·    {Mode}");
        text.AppendLine($"Ray length   {Visible.NormalDistanceMm:F3} mm");
        text.AppendLine($"On target normal   {Target.NormalDistanceMm:F3} mm");
        void DescribeSide(Side side, string label)
        {
            text.AppendLine().AppendLine($"{label}   /   {side.Surface}");
            text.AppendLine($"Draw {side.Draw}   ·   Triangle {side.Triangle}");
            if (side.RestMm is { } p) text.AppendLine("Rest mm   " + V(p));
            text.AppendLine("Posed mm   " + V(side.PositionMm));
            text.AppendLine("Barycentric   " + V(side.Barycentric));
            if (side.Source is not { } src) text.AppendLine(side.Match);
            else
            {
                text.AppendLine($"{src.PartId}   ·   LOD {src.Lod}   ·   Mesh {src.Mesh}   ·   Face {src.Triangle}");
                text.AppendLine(src.Material);
                if (src.Region.Length > 0) text.AppendLine(src.Region);
            }
        }
        void DescribeCorners(Side side, string label)
        {
            if (side.RestCornersMm is not { } corners) return;
            text.AppendLine().AppendLine(label + " corners and bone weights");
            for (int i = 0; i < 3; ++i)
            {
                var corner = side.Source?.Corners[i];
                text.AppendLine().AppendLine($"{(char)('A'+i)}   {V(corners[i])} mm");
                if (corner != null)
                    text.AppendLine($"Vertex {corner.Vertex}   " + string.Join("   ", corner.Weights.Select(w => $"{w.Bone} {w.Packed}/255")));
            }
        }
        DescribeSide(Visible, "Visible");
        DescribeSide(Target, "Target");
        DescribeCorners(Visible, "Visible");
        DescribeCorners(Target, "Target");
        return text.ToString();
    }
}
