using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Excel;

namespace AetherFrame;

/// <summary>
/// A small picture of each place, to choose it by. For the game's own places these are the paintings that the installed game shows
/// while it loads them, read from there each time and never kept. The Salon, the Lake, the Winter Garden, the Eclipse, the Sun Court, Neon Rain and the Golden Gallery have a photo. The rest are drawn.
/// </summary>
static class ScenePictures
{
    const int Width = 320, Height = 200;
    static readonly Dictionary<string, ImageSource> Known = [];
    /// <summary>The game's files once more: these are read in the background, while the studio reads others.</summary>
    static readonly Lazy<GameData> Game = new(() => new(GameFiles.Folder));

    /// <summary>Gives each place its picture, one after the other, as they are ready.</summary>
    public static async Task Show(IEnumerable<Scene> places, Action<Scene, ImageSource> give)
    {
        foreach (var place in places)
        {
            if (!Known.TryGetValue(place.Name, out var picture))
            {
                try { picture = Own(place.Name) ?? await Task.Run(() => Painting(place)); }
                catch (Exception) { }       // a game version that keeps them elsewhere: the place has its name
                Known[place.Name] = picture ??= Drawn("#3A3A3A", "#2C2C2C");
            }
            give(place, picture);
        }
    }

    static ImageSource? Own(string name) => name switch
    {
        "Lake" or "Salon" or "Winter Garden" or "Eclipse" or "Sun Court" or "Neon Rain" or "Golden Gallery" => Photo(name.ToLowerInvariant().Replace(' ', '-')),
        "Studio" => Drawn("#8C8C8C", "#6E6E6E", Hexagons),
        "Stripes" => Drawn("#F2F2F2", "#F2F2F2", d => { for (int x = 0; x < Width; x += 40) d.DrawRectangle(Brushes.Black, null, new(x, 0, 20, Height)); }),
        "Meadow" => Land("#8EC5EA", "#DCEFF8", "#6E9B45", "#4C7A33"),
        "Forest" => Land("#5E8A6A", "#A9C8A0", "#33553A", "#1E3A28"),
        "Savanna" => Land("#E9B872", "#F8E3B4", "#B98B45", "#8A6330"),
        "Indoors" => Drawn("#8A6A4C", "#4A3524"),
        "Starlight" => Drawn("#0E1636", "#3A4A86", d =>
        {
            var some = new Random(7);
            for (int i = 0; i < 90; i++) d.DrawEllipse(Brushes.White, null, new(some.Next(Width), some.Next(Height)), some.NextDouble() * 1.3 + .4, some.NextDouble() * 1.3 + .4);
        }),
        _ => null,
    };

    static BitmapImage Photo(string name)
    {
        var photo = new BitmapImage(new Uri($"pack://application:,,,/AetherFrame;component/places/{name}.jpg"));
        photo.Freeze();
        return photo;
    }

    static Color Of(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static ImageSource Drawn(string above, string below, Action<DrawingContext>? more = null)
    {
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(new(0, 0, Width, Height)) };
        using (var d = group.Open())
        {
            d.DrawRectangle(new LinearGradientBrush(Of(above), Of(below), 90), null, new(0, 0, Width, Height));
            more?.Invoke(d);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>A sky over two hills.</summary>
    static ImageSource Land(string sky, string haze, string far, string near) => Drawn(sky, haze, d =>
    {
        d.DrawEllipse(new SolidColorBrush(Of(far)), null, new(90, 250), 260, 130);
        d.DrawEllipse(new SolidColorBrush(Of(near)), null, new(270, 270), 260, 120);
    });

    /// <summary>The Studio's floor, going back to its horizon.</summary>
    static void Hexagons(DrawingContext d)
    {
        var line = new Pen(new SolidColorBrush(Of("#4F4F4F")), 1.2);
        Point At(double x, double z) => new(Width / 2 + x * 260 / z, 88 + 190 / z);
        for (int row = 0; row < 14; row++)
            for (int column = -14; column <= 14; column++)
            {
                double x = column * 1.5, z = 1.5 + row * .866 + (column % 2 == 0 ? 0 : .433);
                d.DrawLine(line, At(x - .25, z), At(x + .25, z));
                d.DrawLine(line, At(x + .25, z), At(x + .5, z + .433));
                d.DrawLine(line, At(x + .5, z + .433), At(x + .25, z + .866));
            }
    }

    /// <summary>The game's painting of a place: a wide part of its middle, without the dark edges.</summary>
    static BitmapSource? Painting(Scene place)
    {
        string level = place.Place.Split(' ')[^1];
        foreach (var territory in Game.Value.Excel.GetSheet<RawRow>(Language.None, "TerritoryType"))
        {
            if (territory.ReadStringColumn(1).ExtractText() != level) continue;
            // a dungeon has a picture of its own, for the list of duties
            if (territory.ReadUInt16Column(10) is > 0 and var duty && Game.Value.Excel.GetSheet<RawRow>(GameFiles.Names, "ContentFinderCondition").TryGetRow(duty, out var entry) && entry.ReadUInt32Column(50) is > 0 and var banner)
                return Part(Game.Value.GetFile<TexFile>($"ui/icon/{banner / 1000 * 1000:d6}/{banner:d6}_hr1.tex"), 0, 1);
            if (!Game.Value.Excel.GetSheet<RawRow>(Language.None, "LoadingImage").TryGetRow(territory.ReadUInt8Column(7), out var loading)) continue;
            return Part(Game.Value.GetFile<TexFile>($"ui/loadingimage/{loading.ReadStringColumn(0).ExtractText()}.tex"), .1, .82);
        }
        return null;
    }

    static BitmapSource? Part(TexFile? texture, double top, double bottom)
    {
        if (texture == null) return null;
        int w = texture.Header.Width, h = texture.Header.Height;
        double high = (bottom - top) * h, wide = Math.Min(w, high * Width / Height);
        double left = (w - wide) / 2, up = top * h;
        byte[] from = texture.ImageData, to = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                // the mean of all the dots that become this one
                int x0 = (int)(left + x * wide / Width), x1 = Math.Max(x0 + 1, (int)(left + (x + 1) * wide / Width)), y0 = (int)(up + y * high / Height), y1 = Math.Max(y0 + 1, (int)(up + (y + 1) * high / Height));
                int b = 0, g = 0, r = 0, n = 0;
                for (int v = y0; v < Math.Min(y1, h); v++)
                    for (int u = x0; u < Math.Min(x1, w); u++, n++)
                    {
                        int i = 4 * (v * w + u);
                        (b, g, r) = (b + from[i], g + from[i + 1], r + from[i + 2]);
                    }
                int at = 4 * (y * Width + x);
                n = Math.Max(1, n);
                (to[at], to[at + 1], to[at + 2], to[at + 3]) = ((byte)(b / n), (byte)(g / n), (byte)(r / n), 255);
            }
        var picture = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, to, Width * 4);
        picture.Freeze();
        return picture;
    }
}
