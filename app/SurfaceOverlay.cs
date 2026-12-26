using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>A frozen picture that marks what is wrong with the surfaces themselves: the back of cloth, or cloth that comes through cloth.</summary>
internal sealed class SurfaceOverlay : IChecked
{
    public BitmapSource Original { get; }
    public BitmapSource Image { get; }
    public int Width => Original.PixelWidth;
    public int Height => Original.PixelHeight;
    /// <summary>One of the two.</summary>
    public BackMap? Backs { get; }
    public ClothMap? Cloth { get; }
    public string Mode => Backs != null ? "Backs" : "Cloth";
    public string Title => Backs != null ? "Backs of surfaces" : "Cloth through cloth";
    public string Hint => Backs != null
        ? "Point at a surface for its name. A single sheet of cloth shows its back where it hangs open, and that can be right."
        : "Point at a coloured pixel for the two pieces. Pale colours show crossings within one mesh.";

    readonly DrawnParts parts;
    readonly HashSet<string> equipped;
    readonly string[] leftOut, absent, unseen, oneClothGroups;
    int Found => Backs?.Layers.Count ?? Cloth!.Layers.Count;
    int Loose => Backs?.Loose ?? Cloth!.Loose;
    List<(int X, int Y, int Pixels)> Places => Backs?.Places ?? Cloth!.Places;
    public int Pixels => Backs?.Layers.Sum(l => l.Pixels) ?? Cloth!.Pixels;
    public float? PeakMm => Cloth == null ? null : Cloth.Layers.Select(l => l.Deepest.Millimetres).DefaultIfEmpty().Max();
    public ClothMap.Total? OtherCloth => Unmeasured || leftOut.Length > 0 ? null : Cloth?.OtherCloth;
    public ClothMap.Total? OneCloth => Unmeasured ? null : Cloth?.OneCloth;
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
    public SurfaceOverlay(string path, Display display, MeshVisibility mesh, string[]? pieces = null, string[]? leftOut = null,
        FitMap.Piece[]? captured = null, ClothGroups? groups = null)
    {
        Original = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        Original.Freeze();
        // Keep the AFI4 inputs to Cloth and Backs even when --what requested extra bind data.
        var drawn = captured == null ? FitMap.Read(path + ".fit") :
            captured.Select(p => p.Kind == FitMap.Surface.Other ? p with { Bind = null } : p).ToArray();
        parts = new DrawnParts(drawn, mesh.Sources);
        equipped = [.. mesh.Equipped];
        oneClothGroups = groups?.Words ?? [];
        int[] at;
        if (display == Display.Backs) at = (Backs = new(Width, Height, drawn, parts, mesh.Races)).At;
        else at = (Cloth = new(Width, Height, drawn, parts, mesh.Races, groups == null ? null : groups.Same)).At;

        this.leftOut = leftOut ?? [];
        // The skin of a slot's model says nothing about its clothes.
        var seen = at.Where(p => p >= 0).Distinct().Where(p => parts.Parts[p].Garment).Select(p => parts.Parts[p].Slot).ToHashSet();
        // What something comes through can lie wholly under it, where no pixel shows it, and it was still checked.
        if (Cloth != null) seen.UnionWith(Cloth.Layers.Select(l => l.Deepest.Outer.Slot));
        var worn = parts.Parts.Where(p => p.Garment).Select(p => p.Slot).ToHashSet();
        // A camera that misses her has no draws at all, which says nothing about what she wears.
        bool nobody = drawn.Length == 0;
        absent = [.. (pieces ?? []).Where(s => !nobody && !worn.Contains(s))];
        unseen = [.. (pieces ?? []).Where(s => nobody || worn.Contains(s) && !seen.Contains(s))];
        Unseen = pieces is { Length: > 0 } && unseen.Length + absent.Length == pieces.Length;
        Unknown = Found > 0 ? "" : this.leftOut.Length > 0 ? "parts are missing" : nobody ? "no character in this picture" : Unseen ? Missing :
            Cloth != null && !drawn.Any(p => p.Kind == FitMap.Surface.Garment) ? "no clothes are worn" : "";
        Image = Paint();
    }

    string Missing => string.Join("; ", new[] { unseen.Length > 0 ? Sight.Said(unseen) + " not in this picture" : "",
        absent.Length > 0 ? Sight.Said(absent) + " see-through, hidden or only skin, so not checked" : "" }.Where(t => t != ""));

    public ClothReport.Shot ForComparison(string name, bool before) =>
        new(name, before, new(OtherCloth?.Pixels, OneCloth?.Pixels),
            leftOut.Length > 0 ? "parts are missing" : Unseen && !Unmeasured ? Missing : Unknown, Cloth!.Layers)
        {
            SeeThroughOrHidden = absent, NotInPicture = unseen, Apart = Cloth.Apart, Equipped = equipped, Garments = parts.Garments
        };

    static string Count(int n, string unit) => $"{n:N0} {unit}{(n == 1 ? "" : "s")}";
    static string Total(ClothMap.Total total, bool own, bool legend = false)
    {
        string what = own ? "within one cloth" : "through other cloth";
        if (total.Pixels == 0) return own ? "No crossings within one cloth" : "No other cloth comes through";
        string size = legend ? $"{total.Pixels:N0} px" : Count(total.Pixels, "pixel");
        return $"{size} in {Count(total.Places, "place")} {what}, {(legend ? "" : "peak ")}{total.PeakMm:F2} mm";
    }
    string Through(bool legend = false) => OtherCloth is { } total ? Total(total, false, legend) :
        "Through other cloth: not measured, parts are missing";
    string Measured => Unmeasured ? Cloth != null && leftOut.Length > 0 ? Through() : $"Not measured: {Unknown}"
        : Backs != null ? Found == 0 ? "Every surface shows its front in this view" : string.Join("   ·   ", Legend.Select(l => (l.Name, Pixels: Backs.Layers.Where(f => f.Fault == l.Fault).Sum(f => f.Pixels)))
            .Where(l => l.Pixels > 0).Select(l => $"{l.Name} {l.Pixels:N0} px"))
        : $"{Through()}   ·   {Total(OneCloth!, true)}";
    public string Summary => Measured + (Backs != null && leftOut.Length > 0 && !Unmeasured ? "   ·   parts are missing" : "");

    /// <summary>The meshes with a fault, the largest first.</summary>
    public string[] Where => [.. Backs?.Layers.Select(Said) ?? Cloth!.Layers.Select(Said)];
    public IEnumerable<string> ConsoleLines()
    {
        var lines = Cloth == null ? Backs!.Layers.Take(8).Select(Said) :
            Cloth.Layers.Where(l => !l.Own).Take(8).Concat(Cloth.Layers.Where(l => l.Own).Take(3)).Select(Said);
        int more = Found;
        foreach (string line in lines) { more--; yield return line; }
        if (more > 0) yield return $"and {more} more, in the JSON file";
    }
    /// <summary>What this says nothing about.</summary>
    public string[] Not => [.. !Unmeasured && Missing != "" ? new[] { Missing } : [],
        .. (Cloth?.Apart ?? []).Select(a => $"{Sight.Said([a.Item1])} and {Sight.Said([a.Item2])} are made for different people, so not compared"),
        .. (Backs?.Both ?? []).Select(b => $"{b.Mesh} has a front and a back in the same place and shows both, so it may flicker"),
        .. Loose > 0 ? new[] { $"{Count(Loose, "loose pixel")} not counted" } : []];
    static string Of(double share) => $"{(share > .995 ? "all" : share < .01 ? "under 1%" : share.ToString("0%", CultureInfo.InvariantCulture))} of it";
    string? Stock(DrawnParts.Part p) => p.Garment ? DrawnParts.Stock(p.Slot, equipped) : null;
    string Name(DrawnParts.Part p, bool mesh = false) => Stock(p) ?? (mesh ? p.LayerName : p.Name);
    string Id(DrawnParts.Part p) => Stock(p) ?? p.Id;
    static string Locations(DrawnParts.Location[] where) => where.Length == 0 ? "" : "   " + DrawnParts.Describe(where);
    string Heading(BackMap.Layer l) => $"{Name(l.Pieces[0].Part, l.Pieces.Length > 1)}   {Legend.First(f => f.Fault == l.Fault).Name}   {l.Pixels:N0} px";
    string Heading(ClothMap.Layer l) => $"{Name(l.Deepest.Inner, true)} through {(l.Itself ? "itself" : Name(l.Deepest.Outer, true))}   {l.Pixels:N0} px";
    string Said(BackMap.Layer l) => $"{Heading(l)}, " +
        (l.Pieces.Length == 1 ? Of(l.Pieces[0].Share) : $"{Of(l.Share)}, most on {Id(l.Pieces[0].Part)}, {Of(l.Pieces[0].Share)}") + Locations(l.Where);
    string Said(ClothMap.Layer l) => $"{Heading(l)} in {Count(l.Places, "place")}   " +
        $"{l.Deepest.Millimetres:F2} mm, {Id(l.Deepest.Inner)} through {Id(l.Deepest.Outer)}" + Locations(l.Where);

    IEnumerable<string> PictureLines()
    {
        const int most = 4;
        var lines = Backs != null ? Backs.Layers.Take(most).Select(l => (Heading(l), l.Where, Of(l.Share))) :
            Cloth!.Layers.Take(most).Select(l => (Heading(l), l.Where, $"{Count(l.Places, "place")}, {l.Deepest.Millimetres:F2} mm"));
        foreach (var (heading, where, fallback) in lines)
        {
            yield return heading;
            yield return "    " + (where.Length > 0 ? DrawnParts.Describe(where) : fallback);
        }
        if (Found > most) yield return $"and {Found - most} more, in the JSON file";
    }

    /// <summary>For the pointer in the window.</summary>
    public string At(int i)
    {
        int part = Backs?.At[i] ?? Cloth!.At[i];
        if (part < 0) return Backs != null ? "Point at cloth or skin" : "Point at cloth";
        string name = Name(parts.Parts[part]);
        return Backs != null ? $"{name}    ·    {(Backs.Faults[i] == BackMap.Fault.None ? "its front" : Legend.First(l => l.Fault == Backs.Faults[i]).Name)}"
            : Cloth!.Under[i] >= 0 ? $"{name} comes {Cloth.Depth[i]:F2} mm through {Name(parts.Parts[Cloth.Under[i]])}" : name;
    }

    static uint Pale(uint colour, uint grey)
    {
        uint Channel(int shift) => (2 * ((colour >> shift) & 255) + 3 * (grey & 255)) / 5 << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    BitmapSource Paint()
    {
        int w = Width, h = Height;
        var pixels = new uint[w * h];
        new FormatConvertedBitmap(Original, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 4 * w, 0);
        for (int i = 0; i < pixels.Length; i++)
        {
            uint grey = FitOverlay.Dim(pixels[i]);
            if (Cloth?.Depth[i] > 0)
            {
                uint colour = FitOverlay.Colour(Cloth.Depth[i], FitOverlay.Depths);
                pixels[i] = Cloth.OwnAt(i) ? Pale(colour, grey) : colour;
            }
            else pixels[i] = Backs != null && Backs.Faults[i] != BackMap.Fault.None ? Legend.First(l => l.Fault == Backs.Faults[i]).Colour : grey;
        }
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
            bool pale = Cloth?.OtherCloth.Pixels == 0;
            var rings = pale ? Places.Take(3) : Places.Take(Cloth?.OtherCloth.Places ?? Places.Count).Where(p => p.Pixels < 2000).Take(8);
            foreach (var place in rings)
            {
                double radius = Math.Clamp(10 + Math.Sqrt(place.Pixels) * .74, 15, 45);
                d.DrawEllipse(null, new Pen(pale ? Brushes.LightGray : Brushes.White, 1.6), new Point(place.X, place.Y), radius, radius);
            }
            string[] where = [.. PictureLines(), .. Not];
            bool split = OneCloth != null;
            double room = where.Length * 20 + (split ? 22 : 0), left = 20, top = h - 135 - room;
            bool Behind(double x) => Enumerable.Range(0, w * h).Any(i => i / w > top && Math.Abs(i % w - x - 242) < 242 && (Backs != null ? Backs.Faults[i] != BackMap.Fault.None : Cloth!.Depth[i] > 0));
            if (w > 1000 && Behind(left) && !Behind(w - 504)) left = w - 504;
            d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null, new Rect(left, top, 484, 115 + room), 10, 10);
            Label(Backs != null ? "BACKS OF SURFACES" : "CLOTH THROUGH CLOTH   /   mm      Pale within one cloth", left + 18, top + 10, 16, 448);
            var stops = Backs != null ? Legend.Select(l => (l.Name, l.Colour)).ToArray() : FitOverlay.Depths.Select(s => (Name: $"{s.At:g}", Colour: s.Rgb)).ToArray();
            double x = left + 28;
            foreach (var (name, c) in stops)
            {
                d.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), null, new Point(x, top + 53), 9, 9);
                Label(name, x + 16, top + (Backs != null ? 43 : 40), Backs != null ? 14 : 18, 170);
                x += Backs != null ? name.Length * 7.2 + 40 : 92;
            }
            if (split)
            {
                Label(Through(legend: true), left + 18, top + 76, 17, 448);
                Label(Total(OneCloth!, true, true), left + 18, top + 98, 17, 448);
            }
            else Label(Measured, left + 18, top + 76, 19, 448);
            for (int i = 0; i < where.Length; i++) Label(where[i], left + 18, top + (split ? 125 : 103) + i * 20, 16, 448);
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
            OtherCloth, OneCloth, OneClothGroups = Cloth == null ? null : oneClothGroups,
            LoosePixels = Loose,
            Backs = Backs?.Layers.Select(l => new
            {
                Fault = l.Fault.ToString(), Mesh = l.Pieces[0].Part.Layer, l.Pieces[0].Part.Material, l.Pixels, ShareOfMesh = l.Share,
                l.Where, Pieces = l.Pieces.Select(f => new { f.Part.Id, f.Pixels, ShareOfPiece = f.Share, f.X, f.Y, f.Where })
            }),
            FrontAndBackInOnePlace = Backs?.Both.Select(b => new { b.Mesh, b.Pixels }),
            Crossings = Cloth?.Layers.Select(l => new
            {
                Inner = l.Deepest.Inner.Layer, InnerMaterial = l.Deepest.Inner.Material, Outer = l.Deepest.Outer.Layer, OuterMaterial = l.Deepest.Outer.Material, l.Pixels, l.Places, l.Deepest.Millimetres,
                SameCloth = l.Own, l.Where, l.OuterWhere,
                Pairs = l.Pairs.Select(c => new { Inner = c.Inner.Id, Outer = c.Outer.Id, c.Pixels, c.Millimetres, c.X, c.Y, c.Where, c.OuterWhere })
            }),
            parts.Garments, LeftOut = leftOut, NotInPicture = unseen, SeeThroughOrHidden = absent, NotCompared = Cloth?.Apart.Select(a => new[] { a.Item1, a.Item2 })
        };
        File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(report, Options));
    }
}
