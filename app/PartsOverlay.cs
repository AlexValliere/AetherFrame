using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>Colour the lit frame by visible mesh and character group, before texture discard.</summary>
internal static class PartsOverlay
{
    const string Cards = "Hair, tail and lashes include texture holes.";

    /// <param name="tinted">Takes the colours alone, without the key.</param>
    public static BitmapFrame Paint(BitmapSource image, FitMap.Piece[] pieces, DrawNames names, string file, Action<uint[]>? tinted = null)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        var seen = FitMap.Surfaces(width, height, pieces);
        var pixels = new uint[seen.Length];
        new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 4 * width, 0);
        var legend = PartColours.Paint(pixels, seen, names);
        tinted?.Invoke(pixels);
        // Even a small patch of skin or underwear matters. Show those first, then the
        // largest meshes. The sidecar includes the whole key for crowded views.
        int scale = Math.Max(1, Math.Min(width, height) / 720);
        int rows = Math.Clamp((height / scale / 2 - 74) / 24, 8, 20);
        var key = legend.OrderBy(s => s.Material != null).Take(rows).ToArray();
        int count = key.Length, w = 316 * scale, h = (74 + count * 24) * scale;
        var (x0, y0, under) = PartColours.Corner(seen, width, height, w, h, 18 * scale, legend);
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Width = width, Height = height, Mode = "Parts", PixelReport.Limits, names.Notes,
            Method = "One base colour per outfit mesh or character group, shaded by the original picture. " + Cards,
            Legend = legend.Select(s => new { s.Id, s.Material, s.Pixels, Colour = $"#{s.Colour:X6}" }),
            Key = legend.Length == 0 ? null : new
            {
                X = x0, Y = y0, Width = w, Height = h, CoveredPixels = under.Values.Sum(),
                MostlyHidden = legend.Where(s => 2 * under.GetValueOrDefault(s) > s.Pixels).Select(s => s.Id)
            }
        }, new JsonSerializerOptions { WriteIndented = true }));

        var plainImage = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        string plain = Path.ChangeExtension(file, ".plain.png");
        File.Delete(plain);
        if (under.Count > 0)
        {
            using var output = File.Create(plain);
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(plainImage) } }.Save(output);
        }
        if (legend.Length == 0) return BitmapFrame.Create(plainImage);
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(plainImage, new Rect(0, 0, width, height));
            d.PushTransform(new MatrixTransform(scale, 0, 0, scale, x0, y0));
            d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null, new Rect(0, 0, w / scale, h / scale), 10, 10);
            var face = new Typeface("Segoe UI Semibold");
            void Label(string text, int x, int y, double size = 16)
            {
                var line = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1);
                if (line.Width > 300 - x) line.SetFontSize(size * (300 - x) / line.Width);
                d.DrawText(line, new Point(x, y));
            }
            Label(legend.Length == count ? "PARTS" : $"PARTS     /     {legend.Length - count:N0} more in JSON", 15, 10);
            for (int i = 0; i < count; ++i)
            {
                int y = 37 + i * 24;
                uint c = key[i].Colour;
                var brush = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
                d.DrawEllipse(brush, null, new Point(23, y + 11), 8, 8);
                Label(key[i].Label, 42, y);
            }
            Label(Cards, 15, 44 + count * 24, 14);
            d.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return BitmapFrame.Create(bitmap);
    }
}
