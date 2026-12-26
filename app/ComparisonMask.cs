using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>Visible surfaces from the same frame as the picture, before texture alpha tests.</summary>
internal static class ComparisonMask
{
    const byte Excluded = 0, Background = 128, Subject = 255;

    static byte[] Project(FitMap.Piece[] pieces, int width, int height, bool sides = true)
    {
        // Match the corresponding saved AFI1–4 mask even if this frame came from AFI5.
        var seen = FitMap.Surfaces(width, height, pieces, sides ? null : (_, _, _) => FitMap.Sides.Front | FitMap.Sides.Back);
        var mask = new byte[seen.Length];
        for (int i = 0; i < seen.Length; i++)
            mask[i] = seen[i].InverseW == 0 ? Background :
                pieces[seen[i].Draw].Kind == FitMap.Surface.Other ? Excluded : Subject;
        return mask;
    }

    public static void Save(string picture, string fit, int width, int height, FitMap.Piece[]? captured = null, bool sides = true)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, Project(captured ?? FitMap.Read(fit), width, height, sides), width);
        var png = new PngBitmapEncoder { Frames = [BitmapFrame.Create(image)] };
        using var file = File.Create(Path.ChangeExtension(picture, ".mask.png"));
        png.Save(file);
    }

    public static byte[]? Read(string picture, int width, int height)
    {
        // An inspection and its unpainted original share the same geometry.
        string? main = PictureComparison.Inspection(picture);
        string path = Path.ChangeExtension(picture, ".mask.png");
        if (!File.Exists(path) && main != null) path = Path.ChangeExtension(main, ".mask.png");
        if (!File.Exists(path))
        {
            string fit = Path.ChangeExtension(picture, ".fit");
            if (!File.Exists(fit) && main != null) fit = Path.ChangeExtension(main, ".fit");
            return File.Exists(fit) ? Project(FitMap.Read(fit), width, height) : null;
        }

        using var file = File.OpenRead(path);
        var image = PictureComparison.ReadPng(file);
        if (image.PixelWidth != width || image.PixelHeight != height)
            throw new InvalidDataException($"Mask {path} is {image.PixelWidth} × {image.PixelHeight}. Expected {width} × {height}.");
        if (image.Format != PixelFormats.Gray8)
            throw new InvalidDataException($"Mask {path} must be an 8-bit grayscale PNG.");
        var mask = new byte[checked(width * height)];
        image.CopyPixels(mask, width, 0);
        if (mask.AsSpan().ContainsAnyExcept(Excluded, Background, Subject))
            throw new InvalidDataException($"Mask {path} must use only 0, 128 and 255.");
        return mask;
    }

    public static bool OnHer(byte[] mask, int pixel) => mask[pixel] == Subject;
    public static bool Empty(byte[] mask) => !mask.AsSpan().ContainsAnyExcept(Background);

    // Keep a changed silhouette, but never count hair or tail on either side.
    public static bool Include(byte[]? earlier, byte[]? current, int pixel)
    {
        // A background pixel can be clothing on the side without a mask.
        if (earlier == null) return current == null || current[pixel] != Excluded;
        if (current == null) return earlier[pixel] != Excluded;
        byte a = earlier[pixel], b = current[pixel];
        return a != Excluded && b != Excluded && (a == Subject || b == Subject);
    }
}
