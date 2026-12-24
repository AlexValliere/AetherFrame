namespace AetherFrame;

/// <summary>Groups of neighbouring pixels that show the same thing, also diagonally.</summary>
internal static class Patches
{
    /// <summary>Solid patches have at least one square of 2 by 2 pixels. The others are dots and lines one pixel thin. They come from the steps
    /// between pixels, along seams and thin cords, and are only counted.</summary>
    /// <param name="key">What each pixel shows, or a negative number for nothing.</param>
    public static List<(List<int> Pixels, bool Solid)> Of(int width, int[] key)
    {
        var done = new bool[key.Length];
        List<(List<int>, bool)> all = [];
        for (int i = 0; i < key.Length; i++)
        {
            if (done[i] || key[i] < 0) continue;
            List<int> patch = [i];
            done[i] = true;
            for (int k = 0; k < patch.Count; k++)
                for (int y = patch[k] / width - 1; y <= patch[k] / width + 1; y++)
                    for (int x = patch[k] % width - 1; x <= patch[k] % width + 1; x++)
                        if (x >= 0 && x < width && y >= 0 && y * width + x is var n && n < key.Length && !done[n] && key[n] == key[i])
                        {
                            done[n] = true;
                            patch.Add(n);
                        }
            bool Same(int n) => n < key.Length && key[n] == key[i];
            all.Add((patch, patch.Exists(p => p % width < width - 1 && Same(p + 1) && Same(p + width) && Same(p + width + 1))));
        }
        return all;
    }
}
