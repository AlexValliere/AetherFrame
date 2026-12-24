using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>A frozen picture that marks what is wrong with the surfaces themselves: the back of cloth, or cloth that comes through cloth.</summary>
internal sealed class SurfaceOverlay
{
    public BitmapSource Original { get; }
    public BitmapSource Image { get; }
    public int Width => Original.PixelWidth;
    public int Height => Original.PixelHeight;
    /// <summary>One of the two.</summary>
    public BackMap? Backs { get; }
    public ClothMap? Cloth { get; }
    public string Mode => Backs != null ? "Backs" : "Cloth";

    readonly DrawnParts parts;
    readonly string[] leftOut, absent, unseen;
    int Found => Backs?.Layers.Count ?? Cloth!.Layers.Count;
    int Loose => Backs?.Loose ?? Cloth!.Loose;
    List<(int X, int Y, int Pixels)> Places => Backs?.Places ?? Cloth!.Places;
    public int Pixels => Backs?.Layers.Sum(l => l.Pixels) ?? Cloth!.Layers.Sum(l => l.Pixels);
    public float? PeakMm => Cloth == null ? null : Cloth.Layers.Select(l => l.Deepest.Millimetres).DefaultIfEmpty().Max();
    /// <summary>Why nothing is known, where nothing was found and that says nothing.</summary>
    string Unknown { get; }
    public bool Unmeasured => Unknown != "";
    /// <summary>None of the clothes is in this picture.</summary>
    public bool Unseen { get; }

    internal static readonly (BackMap.Fault Fault, uint Colour, string Name)[] Legend =
    [
        (BackMap.Fault.Back, 0xFF3DB8, "the back is seen"), (BackMap.Fault.Through, 0xFF9A1F, "seen through"), (BackMap.Fault.Lit, 0x2FD6FF, "lit from the wrong side")
    ];

    /// <param name="path">The picture. Its surfaces are beside it, taken with the engine's "surfaces".</param>
    /// <param name="pieces">The slots of the clothes that are checked, as in sho. The report then says when they aren't in the picture.</param>
    /// <param name="leftOut">The pieces that the engine couldn't show.</param>
    public SurfaceOverlay(string path, Display display, MeshVisibility mesh, string[]? pieces = null, string[]? leftOut = null)
    {
        Original = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        Original.Freeze();
        var drawn = FitMap.Read(path + ".fit");
        parts = new DrawnParts(drawn, mesh.Sources);
        int[] at;
        if (display == Display.Backs) at = (Backs = new(Width, Height, drawn, parts, mesh.Races)).At;
        else at = (Cloth = new(Width, Height, drawn, parts, mesh.Races)).At;

        this.leftOut = leftOut ?? [];
        // The skin of a slot's model says nothing about its clothes.
        var seen = at.Where(p => p >= 0).Distinct().Where(p => parts.Parts[p].Garment).Select(p => parts.Parts[p].Slot).ToHashSet();
        var worn = parts.Parts.Where(p => p.Garment).Select(p => p.Slot).ToHashSet();
        absent = [.. (pieces ?? []).Where(s => !worn.Contains(s))];
        unseen = [.. (pieces ?? []).Where(s => worn.Contains(s) && !seen.Contains(s))];
        Unseen = pieces is { Length: > 0 } && unseen.Length + absent.Length == pieces.Length;
        Unknown = Found > 0 ? "" : this.leftOut.Length > 0 ? "parts are missing" : Unseen ? Missing :
            Cloth != null && !drawn.Any(p => p.Kind == FitMap.Surface.Garment) ? "no clothes are worn" : "";
        Image = Paint();
    }

    string Missing => string.Join("; ", new[] { unseen.Length > 0 ? Sight.Said(unseen) + " not in this picture" : "",
        absent.Length > 0 ? Sight.Said(absent) + " see-through, hidden or only skin, so not checked" : "" }.Where(t => t != ""));

    static string Count(int n, string unit) => $"{n:N0} {unit}{(n == 1 ? "" : "s")}";
    string Measured => Unmeasured ? $"Not measured: {Unknown}"
        : Backs != null ? Found == 0 ? "Every surface shows its front in this view" : string.Join("   ·   ", Legend.Select(l => (l.Name, Pixels: Backs.Layers.Where(f => f.Fault == l.Fault).Sum(f => f.Pixels)))
            .Where(l => l.Pixels > 0).Select(l => $"{l.Name} {l.Pixels:N0} px"))
        : Found == 0 ? Cloth!.Apart.Length > 0 ? "No cloth comes through the cloth that it was compared with" : "No layer comes through the one that covers it at rest, in this view" : $"{Count(Pixels, "pixel")} in {Count(Places.Count, "place")}   ·   peak {PeakMm:F2} mm";
    public string Summary => Measured + (leftOut.Length > 0 && !Unmeasured ? "   ·   parts are missing" : "");

    /// <summary>The meshes with a fault, the largest first.</summary>
    public string[] Where => [.. Backs?.Layers.Select(Said) ?? Cloth!.Layers.Select(Said)];
    /// <summary>What this says nothing about.</summary>
    public string[] Not => [.. !Unmeasured && Missing != "" ? new[] { Missing } : [],
        .. (Cloth?.Apart ?? []).Select(a => $"{Sight.Said([a.Item1])} and {Sight.Said([a.Item2])} are made for different people, so not compared"),
        .. (Backs?.Both ?? []).Select(b => $"{b.Mesh} has a front and a back in the same place and shows both, so it may flicker"),
        .. Loose > 0 ? new[] { $"{Count(Loose, "loose pixel")} not counted" } : []];
    static string Of(double share) => $"{(share > .995 ? "all" : share < .01 ? "under 1%" : share.ToString("0%", CultureInfo.InvariantCulture))} of it";
    static string Said(BackMap.Layer l) => $"{(l.Pieces.Length == 1 ? l.Pieces[0].Part.Name : l.Pieces[0].Part.LayerName)}   {Legend.First(f => f.Fault == l.Fault).Name}   {l.Pixels:N0} px, " +
        (l.Pieces.Length == 1 ? Of(l.Pieces[0].Share) : $"{Of(l.Share)}, most on {l.Pieces[0].Part.Id}, {Of(l.Pieces[0].Share)}");
    static string Said(ClothMap.Layer l) => $"{l.Deepest.Inner.LayerName} through {(l.Itself ? "itself" : l.Deepest.Outer.LayerName)}   {l.Pixels:N0} px in {Count(l.Places, "place")}   " +
        $"{l.Deepest.Millimetres:F2} mm, {l.Deepest.Inner.Id} through {l.Deepest.Outer.Id}";

    /// <summary>For the pointer in the window.</summary>
    public string At(int i)
    {
        int part = Backs?.At[i] ?? Cloth!.At[i];
        if (part < 0) return Backs != null ? "Point at cloth or skin" : "Point at cloth";
        string name = parts.Parts[part].Name;
        return Backs != null ? $"{name}    ·    {(Backs.Faults[i] == BackMap.Fault.None ? "its front" : Legend.First(l => l.Fault == Backs.Faults[i]).Name)}"
            : Cloth!.Under[i] >= 0 ? $"{name} comes {Cloth.Depth[i]:F2} mm through {parts.Parts[Cloth.Under[i]].Name}" : name;
    }

    BitmapSource Paint()
    {
        int w = Width, h = Height;
        var pixels = new uint[w * h];
        new FormatConvertedBitmap(Original, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 4 * w, 0);
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = Backs != null && Backs.Faults[i] != BackMap.Fault.None ? Legend.First(l => l.Fault == Backs.Faults[i]).Colour
                : Cloth?.Depth[i] > 0 ? FitOverlay.Colour(Cloth.Depth[i], FitOverlay.Depths) : FitOverlay.Dim(pixels[i]);
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(image, new Rect(0, 0, w, h));
            var face = new Typeface("Segoe UI Semibold");
            void Label(string text, double x, double y, double size, double room)
            {
                FormattedText Written(double size) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1);
                var written = Written(size);
                d.DrawText(written.Width > room ? Written(size * room / written.Width) : written, new Point(x, y));
            }
            // A few pixels are easy to miss.
            foreach (var place in Places.Where(p => p.Pixels < 2000).Take(8))
            {
                double radius = Math.Clamp(10 + Math.Sqrt(place.Pixels) * .74, 15, 45);
                d.DrawEllipse(null, new Pen(Brushes.White, 1.6), new Point(place.X, place.Y), radius, radius);
            }
            const int Most = 7;
            string[] all = Where, where = [.. all.Length > Most ? all.Take(Most - 1).Append($"and {all.Length - Most + 1} more, in the JSON file") : all, .. Not];
            double room = where.Length * 20, left = 20, top = h - 135 - room;
            bool Behind(double x) => Enumerable.Range(0, w * h).Any(i => i / w > top && Math.Abs(i % w - x - 242) < 242 && (Backs != null ? Backs.Faults[i] != BackMap.Fault.None : Cloth!.Depth[i] > 0));
            if (w > 1000 && Behind(left) && !Behind(w - 504)) left = w - 504;
            d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null, new Rect(left, top, 484, 115 + room), 10, 10);
            Label(Backs != null ? "BACKS OF SURFACES" : "CLOTH THROUGH CLOTH     /     mm", left + 18, top + 10, 16, 448);
            var stops = Backs != null ? Legend.Select(l => (l.Name, l.Colour)).ToArray() : FitOverlay.Depths.Select(s => (Name: $"{s.At:g}", Colour: s.Rgb)).ToArray();
            double x = left + 28;
            foreach (var (name, c) in stops)
            {
                d.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), null, new Point(x, top + 53), 9, 9);
                Label(name, x + 16, top + (Backs != null ? 43 : 40), Backs != null ? 14 : 18, 170);
                x += Backs != null ? name.Length * 7.2 + 40 : 92;
            }
            Label(Measured, left + 18, top + 76, 19, 448);
            for (int i = 0; i < where.Length; i++) Label(where[i], left + 18, top + 103 + i * 20, 16, 448);
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>The picture, and all numbers beside it in a JSON file.</summary>
    public void Save(string path)
    {
        using (var output = File.Create(path))
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(Image) } }.Save(output);
        var report = new
        {
            Width, Height, Mode,
            Method = Backs != null
                ? "The nearest solid surface at each pixel. Its front is told from the order of its corners, as the game does. Back: its back is seen. Through: its back is nearest, and the game leaves it out. Lit: all three normals point away from its front."
                : "From each visible pixel of cloth along its inward normal to other cloth that faces the same way. Counted where the resting model has that other cloth outside. The depth is how far the inner piece stands out over it.",
            Limits = Backs != null
                ? "Opaque triangles before texture cutouts. A single sheet of cloth shows its back where it hangs open, which can be right."
                : "Opaque triangles before texture cutouts. Not counted: a fold through its own piece, pieces that lie wrongly at rest too, pieces without an order at rest, such as a hand on a skirt, and models made for different people.",
            MinimumExclusive = Cloth == null ? (float?)null : FitMap.Tolerance, MaximumInclusive = Cloth == null ? (float?)null : ClothMap.Limit,
            Pixels = Unmeasured ? (int?)null : Pixels, PeakMm = Unmeasured ? null : PeakMm, NotMeasured = Unknown,
            LoosePixels = Loose,
            Backs = Backs?.Layers.Select(l => new
            {
                Fault = l.Fault.ToString(), Mesh = l.Pieces[0].Part.Layer, l.Pieces[0].Part.Material, l.Pixels, ShareOfMesh = l.Share,
                Pieces = l.Pieces.Select(f => new { f.Part.Id, f.Pixels, ShareOfPiece = f.Share, f.X, f.Y })
            }),
            FrontAndBackInOnePlace = Backs?.Both.Select(b => new { b.Mesh, b.Pixels }),
            Crossings = Cloth?.Layers.Select(l => new
            {
                Inner = l.Deepest.Inner.Layer, InnerMaterial = l.Deepest.Inner.Material, Outer = l.Deepest.Outer.Layer, OuterMaterial = l.Deepest.Outer.Material, l.Pixels, l.Places, l.Deepest.Millimetres,
                Pairs = l.Pairs.Select(c => new { Inner = c.Inner.Id, Outer = c.Outer.Id, c.Pixels, c.Millimetres, c.X, c.Y })
            }),
            LeftOut = leftOut, NotInPicture = unseen, SeeThroughOrHidden = absent, NotCompared = Cloth?.Apart.Select(a => new[] { a.Item1, a.Item2 })
        };
        File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(report, Options));
    }
}
