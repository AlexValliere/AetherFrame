using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>One frame with the middle line of each strap drawn over it: white as at rest, red where the pose changes its bend.</summary>
internal sealed record BendShot(string Picture, string Original, string Motion, MotionSample Time, BendCheck[] Straps)
{
    public string Summary => string.Join(Environment.NewLine + "      ", Straps.Select(s => s.Summary));

    public static BendShot Capture(string bmp, MeshVisibility mesh, MeshParts.Part[] parts, string folder, string name, string motion, MotionSample time,
        FitMap.Piece[]? captured = null)
    {
        var image = BitmapFrame.Create(new Uri(bmp), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        int width = image.PixelWidth, height = image.PixelHeight;
        var pieces = captured ?? FitMap.Read(bmp + ".fit");
        var shot = new BendShot(name + ".png", name + ", original.png", motion, time,
            [.. parts.Select(p => BendCheck.Measure(pieces, mesh.Sources!, p, width, height))]);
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
            foreach (var strap in shot.Straps) Draw(strap, d);
            var text = new FormattedText(shot.Summary.Replace("      ", ""), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 17, Brushes.White, 1);
            d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null, new Rect(20, height - text.Height - 40, text.Width + 32, text.Height + 20), 9, 9);
            d.DrawText(text, new Point(36, height - text.Height - 30));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        Save(shot.Picture, bitmap);
        return shot;
    }

    static void Draw(BendCheck strap, DrawingContext d)
    {
        var s = strap.Stations;
        for (int k = 1; k < s.Length; k++)
        {
            if (s[k - 1].Pixel is not { } p || s[k].Pixel is not { } q) continue;
            byte pale = (byte)(255 * (1 - Math.Clamp(s[k].ChangeDegrees / 12, 0, 1)));
            d.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(255, pale, pale)), 2), new Point(p.X + .5, p.Y + .5), new Point(q.X + .5, q.Y + .5));
        }
        if (strap.Worst.Pixel is { } at)
            d.DrawEllipse(null, new Pen(Brushes.Gold, 2), new Point(at.X + .5, at.Y + .5), 14, 14);
    }

    public static void Report(string folder, List<BendShot> shots)
    {
        var report = new
        {
            Method = $"The middle line of each island, cut every {BendCheck.Step} mm of its length at rest. A bend is the angle between the {BendCheck.Over} mm before a station and the {BendCheck.Over} mm after it, X within the width of the strap and Y out of its face. The change is the distance between the bend at rest and in the pose.",
            Limits = $"Worst leaves out the {BendCheck.Ends} widths at either end, where a glued strap hinges: see AtEnds. Hidden stretches count too. The first and last {BendCheck.Over} mm have no value. A pose may also straighten an arch: look at the picture.",
            Units = "Millimetres and degrees. Rest in native model space, posed relative to the camera, pixels from upper left.",
            Worst = shots.SelectMany(s => s.Straps.Select(b => new { s.Picture, b.Id, b.Worst.ChangeDegrees, b.Worst.AlongMm, b.Worst.RestDegrees, b.Worst.PosedDegrees, AtEndsDegrees = b.AtEnds.ChangeDegrees })).OrderByDescending(b => b.ChangeDegrees),
            Shots = shots
        };
        File.WriteAllText(Path.Combine(folder, "bend.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }
}
