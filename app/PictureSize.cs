using System.IO;

namespace AetherFrame;

/// <summary>The engine gave a picture of another size than asked for.</summary>
internal sealed class ResizedException(string message) : IOException(message);

/// <summary>
/// Every view and measurement counts on the size that was asked for. When a monitor updates itself or restarts, Windows resizes
/// even the engine's hidden window. The engine ignores that. This check catches whatever else may change a picture's size.
/// </summary>
internal static class PictureSize
{
    /// <summary>The width and height in the header of a bitmap. The engine writes its rows from the top, so its heights are negative.</summary>
    public static (int Width, int Height) Of(string bitmap)
    {
        using var reader = new BinaryReader(File.OpenRead(bitmap));
        reader.BaseStream.Position = 18;
        return (reader.ReadInt32(), Math.Abs(reader.ReadInt32()));
    }

    /// <summary>Checks what the engine saved for a command that takes a picture. Other commands save none.</summary>
    public static void Check(string line, int width, int height)
    {
        if (line.StartsWith("with-bones ", StringComparison.Ordinal)) line = line["with-bones ".Length..];
        if (line.Split(' ', 2) is not ["picture" or "trace" or "sections" or "inspect" or "surfaces" or "every", var file]) return;
        var size = Of(file);
        if (size != (width, height))
            throw new ResizedException($"Requested {width} × {height}, but the engine returned {size.Width} × {size.Height}.");
    }

    /// <summary>Does a job again after its pictures changed size, twice at most.</summary>
    public static void Retry(Action job, Action<ResizedException> again)
    {
        for (int left = 2; ; left--)
            try { job(); return; }
            catch (ResizedException e) when (left > 0) { again(e); }
    }
}
