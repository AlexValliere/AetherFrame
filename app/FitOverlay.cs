using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>A frozen picture with a depth value at each visible contact. Used by the studio and pictures.</summary>
internal sealed class FitOverlay
{
    public FitMap Map { get; }
    public BitmapSource Original { get; }
    public BitmapSource Image { get; }
    public string Mode => Map.Regions != null ? "Sections" : Map.Clearance == null ? "Clipping" : "Clearance";
    public string Summary => Measured + (Incomplete ? "   ·   parts are missing" : "");
    bool Incomplete => LeftOut.Length > 0 && !Unmeasured;
    /// <summary>Nothing was found, and nothing is known either: parts are missing, or the clothes aren't in the picture.</summary>
    public bool Unmeasured => sight.Unknown != "";
    string Measured => Unmeasured ? $"Not measured: {sight.Unknown}" : Map.Regions != null ?
        $"{Map.RegionPixels.Values.Sum():N0} skin pixels   ·   {Map.RegionPixels.GetValueOrDefault("unknown"):N0} unmatched" :
        Map.Clearance is { } gaps ?
        gaps.Pixels == 0 ? "No skin match in this view" :
            $"{gaps.Pixels:N0} measured   ·   {gaps.Above10Mm:N0} over 10 mm" :
        Map.Spots.Count == 0 ? "No overlap found in this view" + (sight.Hardly ? $", with {sight.Little} in it" : "") :
        $"{Count(Map.Spots.Count, "region")}   ·   {Count(Map.Spots.Sum(s => s.Pixels), "pixel")}   ·   peak {Map.Spots[0].Millimetres:F2} mm";
    /// <summary>The pieces that the engine couldn't show. Where nothing is found without them, nothing is known.</summary>
    public string[] LeftOut { get; }
    /// <summary>Whether the clothes that this is about are in the picture.</summary>
    readonly Sight sight;
    readonly DrawNames? draws;
    /// <summary>The camera shows nothing, or next to nothing, of the clothes.</summary>
    public bool Unseen => sight.Nothing || sight.Hardly;
    static string Count(int n, string unit) => $"{n:N0} {unit}{(n == 1 ? "" : "s")}";

    /// <summary>Which clothes aren't seen, then where on the body skin comes through, the deepest first. With a hand among them, what is left without hands comes last.</summary>
    public string Where => string.Join("   ·   ", new[] { sight.Nothing ? "" : sight.Missing, Shares }.Where(t => t != ""));
    string Shares => Map.Clearance != null ? "" : string.Join("   ·   ", [.. Map.Shares.Select(s => $"{s.Region.Replace('-', ' ')} {s.Pixels:N0} px {s.Millimetres:F2} mm{(s.Garment == null ? "" : " through " + s.Garment)}"),
        .. Map.WithoutHands is { } rest ? new[] { rest.Pixels == 0 ? "nothing but hands" : $"without hands {rest.Pixels:N0} px {rest.Millimetres:F2} mm" } : []]);

    /// <summary>With the outfit's sources and sections, the report names the part of the body and the garment piece of each measurement.</summary>
    /// <param name="pieces">The slots of the clothes that are checked, as in sho. The report then says when they aren't in the picture.</param>
    /// <param name="leftOut">The pieces that the engine couldn't show.</param>
    public FitOverlay(string path, bool clearance = false, SkinSections? sections = null, (SkinSections Sections, SourceLookup? Sources)? names = null,
        string[]? pieces = null, string[]? leftOut = null, FitMap.Piece[]? captured = null, DrawNames? draws = null, ThroughMap? through = null)
    {
        LeftOut = leftOut ?? [];
        this.draws = draws;
        Original = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        Original.Freeze();
        Map = new FitMap(Original.PixelWidth, Original.PixelHeight, captured ?? FitMap.Read(path + ".fit"), clearance, sections, LeftOut.Length > 0, draws);
        Stops = clearance
            ? [(0, 0x5675FF), (2, 0x14DCF3), (5, 0x34DB93), (10, 0xFFE261), (25, 0xFF7836), (100, 0xF52387)]
            : Depths;
        if (names is { } n)
        {
            Map.Name(n.Sections, n.Sources);
            if (n.Sources != null) Map.Find(n.Sources);
        }
        sight = new(Map, pieces ?? [], LeftOut.Length > 0);
        if (through != null) (further, furtherAt) = FindFurther(Map, through);
        Image = Paint();
    }

    /// <summary>Skin that came through where the ray finds no cloth behind it. Only looked for in --through.</summary>
    internal sealed record Further(int Pixels, float FurthestMm, Dictionary<string, int> Regions);
    readonly Further? further;
    readonly bool[] furtherAt = [];
    const uint FurtherColour = 0x3F6BFF;
    /// <summary>What to say of it, if there is any.</summary>
    public string BeyondRay => further is not { Pixels: > 0 } f ? "" : $"no cloth straight behind {f.Pixels:N0} px more, up to {f.FurthestMm:F0} mm out: " +
        string.Join(", ", f.Regions.OrderByDescending(r => r.Value).Select(r => $"{r.Key.Replace('-', ' ')} {r.Value:N0}"));

    static (Further, bool[]) FindFurther(FitMap map, ThroughMap through)
    {
        var at = new bool[map.Visible.Length];
        var faces = new Dictionary<int, int>();
        float furthest = 0;
        for (int i = 0; i < at.Length; i++)
        {
            if (map.Target[i] >= 0 || through.At(map.Visible[i]) is not { Through: true } spot) continue;
            at[i] = true;
            faces[spot.Skin] = faces.GetValueOrDefault(spot.Skin) + 1;
            furthest = MathF.Max(furthest, spot.Millimetres);
        }
        return (new(faces.Values.Sum(), furthest, faces.GroupBy(f => through.RegionOf(f.Key)).ToDictionary(g => g.Key, g => g.Sum(f => f.Value))), at);
    }

    readonly (float At, uint Rgb)[] Stops;
    /// <summary>For something that comes through something else, up to FitMap.Limit.</summary>
    internal static readonly (float At, uint Rgb)[] Depths = [(.05f, 0xFFE992), (1, 0xFFAA22), (3, 0xFF4926), (6, 0xFF1375), (20, 0xD56BFF)];

    /// <summary>The picture behind the colours: grey and dark.</summary>
    internal static uint Dim(uint p) => ((3 * ((p >> 16) & 255) + 6 * ((p >> 8) & 255) + (p & 255)) / 15 + 15) * 0x010101;

    internal static uint Colour(float mm, (float At, uint Rgb)[] stops)
    {
        for (int i = 1; i < stops.Length; i++)
        {
            var (low, a) = stops[i - 1];
            var (high, b) = stops[i];
            if (mm > high) continue;
            float t = (mm - low) / (high - low);
            uint Channel(int shift) => (uint)(((a >> shift) & 255) * (1 - t) + ((b >> shift) & 255) * t) << shift;
            return Channel(16) | Channel(8) | Channel(0);
        }
        return stops[^1].Rgb;
    }

    BitmapSource Paint()
    {
        int w = Map.Width, h = Map.Height;
        var pixels = new uint[w * h];
        new FormatConvertedBitmap(Original, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 4 * w, 0);
        for (int i = 0; i < pixels.Length; ++i)
        {
            uint grey = Dim(pixels[i]);
            if (Map.Regions?[i] is { } region) pixels[i] = SkinSections.Colour(region);
            else if (Map.Target[i] >= 0) pixels[i] = Colour(Map.Depth[i], Stops);
            else if (further != null && furtherAt[i]) pixels[i] = FurtherColour;
            else if (Map.Contacts?.ColourAt(i) is > 0 and var colour) pixels[i] = colour;
            else if (Map.Clearance != null && Map.GarmentAt(i))
                pixels[i] = ((i / w + i % w) % 12 < 3) ? 0x646A79u : 0x353943u;
            else pixels[i] = grey;
        }
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        DrawingVisual visual = new();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(image, new Rect(0, 0, w, h));
            var face = new Typeface("Segoe UI Semibold");
            var ink = new SolidColorBrush(Color.FromArgb(235, 16, 23, 33));
            void Label(string text, double x, double y, double size, double room = double.PositiveInfinity)
            {
                FormattedText Written(double size) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1);
                var written = Written(size);
                d.DrawText(written.Width > room ? Written(size * room / written.Width) : written, new Point(x, y));       // smaller, to stay in its box
            }
            foreach (var s in Map.Spots.Take(8))
            {
                double radius = Math.Clamp(10 + Math.Sqrt(s.Pixels) * .74, 15, 60);
                d.DrawEllipse(null, new Pen(Brushes.White, 1.6), new Point(s.X, s.Y), radius, radius);
            }
            if (Map.Spots.FirstOrDefault() is { } peak)
            {
                double x = peak.X < w - 184 ? peak.X + 66 : peak.X - 172;
                double y = Math.Clamp(peak.Y - 17, 0, h - 36);
                d.DrawRoundedRectangle(ink, null, new Rect(x, y, 106, 34), 6, 6);
                Label($"{peak.Millimetres:F2} mm", x + 10, y + 3, 19);
            }
            if (Map.Regions != null)
            {
                double x = 16, y = Math.Max(12, h / 2.0 - 157);
                d.DrawRoundedRectangle(ink, null, new Rect(x, y, 167, 315), 10, 10);
                Label("SKIN SECTIONS", x + 17, y + 11, 16);
                foreach (var (_, name, c) in SkinSections.Legend)
                {
                    y += 30;
                    var brush = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
                    d.DrawEllipse(brush, null, new Point(x + 25, y + 25), 8, 8);
                    Label(name, x + 43, y + 12, 17);
                }
            }
            else
            {
                string[] where = [.. Where.Length == 0 ? [] : Where.Split("   ·   "), .. Incomplete ? new[] { "parts are missing" } : []];
                (uint Colour, string Text)[] contacts = [.. BeyondRay == "" ? [] : new[] { (FurtherColour, BeyondRay) }, .. Map.Contacts?.Brief.Take(6) ?? []];
                double room = (where.Length + contacts.Length) * 20, left = 20, top = h - 135 - room;
                if (Map.Spots.Any(s => s.Y > top - 48 && s.X < 500)) left = w - 504;
                d.DrawRoundedRectangle(ink, null, new Rect(left, top, 484, 115 + room), 10, 10);
                for (int i = 0; i < where.Length; i++) Label(where[i], left + 18, top + 103 + i * 20, 16, 448);
                for (int i = 0; i < contacts.Length; i++)
                {
                    var (c, text) = contacts[i];
                    double y = top + 103 + (where.Length + i) * 20;
                    if (c != 0)
                        d.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), null, new Point(left + 25, y + 11), 7, 7);
                    Label(text, left + (c == 0 ? 18 : 40), y, 16, 426);
                }
                Label(Map.Clearance == null ? "SKIN OVERLAP     /     mm" : "CLEARANCE    /    mm       Hatched = unmeasured", left + 18, top + 10, 16);
                double spacing = 460.0 / Stops.Length;
                for (int i = 0; i < Stops.Length; ++i)
                {
                    var (mm, c) = Stops[i];
                    var colour = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
                    d.DrawEllipse(colour, null, new Point(left + 28 + i * spacing, top + 53), 9, 9);
                    Label($"{mm:g}", left + 44 + i * spacing, top + 40, 18);
                }
                Label(Measured, left + 18, top + 76, 19, 448);
            }
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    public void SaveSpots(string path, SourceLookup? sources) =>
        ContactSource.SaveSpots(path, Map, sources, LeftOut, sight);

    public void Save(string path)
    {
        using (var output = File.Create(path))
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(Image) } }.Save(output);
        if (Map.Regions != null)
        {
            var sections = new
            {
                Map.Width, Map.Height, Mode,
                Method = "Exact original triangle positions matched to equipment skin. Region uses the strongest combined skeletal weights of all three corners. Face uses the engine's face draws.",
                Limits = "Opaque triangles before texture discard. Ambiguous, unsupported and missing matches remain unknown. Counts reflect this pose and camera.", LeftOut,
                Colours = SkinSections.Legend.ToDictionary(i => i.Key, i => $"#{i.Colour:X6}"),
                Map.RegionTriangles, Map.RegionPixels
            };
            File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(sections, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        bool clearance = Map.Clearance != null;
        var report = new
        {
            Map.Width, Map.Height, Mode,
            Method = clearance
                ? "Measure from visible clothing along its inward normal to similarly facing skin. Mean and maximum are in mm over matched pixels only. Zero matched pixels means no measurement."
                : "At the closest character surface per pixel, measure from skin along its inward normal to similarly facing clothing. Units are mm. Origin is upper left.",
            Limits = "Submitted opaque character geometry before texture discard. No scenery occlusion. Missing surfaces are unmeasured. Verify in Real.", LeftOut,
            MinimumExclusive = clearance ? (float?)null : FitMap.Tolerance, MaximumInclusive = clearance ? FitMap.ClearanceLimit : FitMap.Limit,
            Pieces = Map.Pieces.Select((p, i) => draws == null ?
                (object)new { Draw = i, Surface = p.Kind.ToString(), Triangles = p.Vertices.Length / 3 } :
                new { Draw = i, Surface = p.Kind.ToString(), Triangles = p.Vertices.Length / 3, draws[i].Name, draws[i].Model, draws[i].Material }),
            Pixels = Unmeasured ? (int?)null : Map.Clearance?.Pixels ?? Map.Spots.Sum(s => s.Pixels), Regions = Map.Shares,
            WithoutHands = Map.WithoutHands is { } rest ? new { rest.Pixels, rest.Millimetres } : null, Map.Spots, Clearance = Unmeasured ? null : Map.Clearance,
            Map.Worn, sight.Unseen, NotMeasured = sight.Unknown
        };
        var options = new JsonSerializerOptions { WriteIndented = true };
        if (draws == null)
        {
            File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(report, options));
            return;
        }
        var json = JsonSerializer.SerializeToNode(report)!.AsObject();
        if (further != null) json["Further"] = JsonSerializer.SerializeToNode(further);
        json["Notes"] = JsonSerializer.SerializeToNode(draws.Notes);
        if (Map.Contacts is { } contacts)
        {
            json["Tail"] = JsonSerializer.SerializeToNode(contacts.Tail);
            json["Hair"] = JsonSerializer.SerializeToNode(contacts.Hair);
            json["Underwear"] = JsonSerializer.SerializeToNode(contacts.Underwear);
            json["ContactMethod"] = "Tail and hair use the same inward ray against worn clothing only. Hair may rest on cloth. Underwear details are a subset of the skin total.";
        }
        File.WriteAllText(Path.ChangeExtension(path, ".json"), json.ToJsonString(options));
    }
}
