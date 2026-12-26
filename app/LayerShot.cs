using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>Marked frame and same-capture original, for both studio and pictures.</summary>
internal sealed record LayerShot(string Picture, string Original, string Motion, MotionSample Time, LayerCheck Gap)
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    public static LayerShot Capture(string bmp, MeshVisibility mesh, MeshParts.Part[] parts,
        string folder, string name, string motion, MotionSample time, FitMap.Piece[]? captured = null)
    {
        var image = BitmapFrame.Create(new Uri(bmp), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        int width = image.PixelWidth, height = image.PixelHeight;
        var projection = new LayerProjection(width, height);
        var gap = LayerCheck.Measure(captured ?? FitMap.Read(bmp + ".fit"), mesh.Sources!, parts, width, height, projection);
        var shot = new LayerShot(name + ".png", name + ", original.png", motion, time, gap);
        void Save(string file, BitmapSource source)
        {
            using var output = File.Create(Path.Combine(folder, file));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(source) } }.Save(output);
        }
        Save(shot.Original, image);
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(image, new Rect(0, 0, width, height));
            var outline = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, projection.Colours(), width * 4);
            d.DrawImage(outline, new Rect(0, 0, width, height));
            Draw(gap, d, width, height);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        Save(shot.Picture, bitmap);
        File.WriteAllText(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(shot, Options));
        return shot;
    }

    static void Draw(LayerCheck gap, DrawingContext d, int width, int height)
    {
        var a = gap.First.Pixel; var b = gap.Second.Pixel;
        bool Inside(Vector2? p) => p is { } v && v.X >= 0 && v.X < width && v.Y >= 0 && v.Y < height;
        static Point PointOf(Vector2 p) => new(p.X + .5, p.Y + .5);
        if (Inside(a) && Inside(b)) d.DrawLine(new Pen(Brushes.White, 2), PointOf(a!.Value), PointOf(b!.Value));
        void Mark(Vector2? p, Brush ink, double radius)
        {
            if (!Inside(p)) return;
            var at = PointOf(p!.Value);
            d.DrawEllipse(null, new Pen(Brushes.Black, 5), at, radius, radius);
            d.DrawEllipse(null, new Pen(ink, 3), at, radius, radius);
        }
        Mark(a, Brushes.Turquoise, 10);
        Mark(b, Brushes.Gold, 17);
        double y = (a?.Y > height - 145 || b?.Y > height - 145) ? 96 : height - 113;
        var face = new Typeface("Segoe UI Semibold");
        string headline = $"{gap.DistanceMm:F4} mm     ·     {gap.ContactPairs:N0} contact pairs" +
            (gap.Complete ? "" : "     ·     Partial coverage");
        var first = new FormattedText(headline, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            face, 24, Brushes.White, 1);
        string note = Inside(a) && Inside(b) ? "Nearest points · Hidden surfaces included" : "Nearest point outside this view";
        var second = new FormattedText("A   " + gap.First.Id + "       B   " + gap.Second.Id + "       " + note,
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 16, Brushes.LightGray, 1);
        second.SetForegroundBrush(Brushes.Turquoise, 0, 4 + gap.First.Id.Length);
        second.SetForegroundBrush(Brushes.Gold, 11 + gap.First.Id.Length, 4 + gap.Second.Id.Length);
        d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null,
            new Rect(20, y, Math.Max(first.Width, second.Width) + 32, 77), 9, 9);
        d.DrawText(first, new Point(36, y + 10));
        d.DrawText(second, new Point(36, y + 44));
    }

    public static void Report(string folder, List<LayerShot> shots)
    {
        var report = new
        {
            Method = "Minimum unsigned triangle separation in mm. One pair per touching or intersecting face pair within tolerance. Both sides and occluded triangles count.",
            Limits = "Submitted garment faces with unique original corner matches only. See Complete on each island. Contacts can be intentional. No thickness, texture discard or penetration depth.",
            Units = "Points in camera-relative mm, rest in native mm, pixels from upper left. Zero-based draw, face and frame indices.",
            LayerDistance.ContactToleranceMm,
            Nearest = shots.OrderBy(s => s.Gap.DistanceMm).ThenByDescending(s => s.Gap.ContactPairs).FirstOrDefault()?.Picture,
            Shots = shots
        };
        File.WriteAllText(Path.Combine(folder, "layers.json"), JsonSerializer.Serialize(report, Options));
    }
}
