using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AetherFrame.GapReport;

namespace AetherFrame;

/// <summary>One moment. The first recording supplies all 36 sides. Each actual
/// picture still has its own projection, visible pixels and measured area.</summary>
internal sealed class GapOverlay(string subject, string moment, string version, string[] requested, string[] leftOut)
{
    sealed record Photo(string Bmp, string Name, string View, CameraPose Camera, MotionSample Time, GapMap.View Result,
        string[] Absent, string[] Unseen, bool None, string Missing, SortedDictionary<string, string> Garments);
    readonly List<Photo> photos = [];
    GapMap.Survey? survey;
    Photo? source;

    public void Capture(string bmp, string name, string viewName, CameraPose camera, MotionSample sample, MeshVisibility mesh, FitMap.Piece[] pieces)
    {
        var (width, height) = PictureSize.Of(bmp);
        bool empty = pieces.Length == 0;
        var map = new GapMap(pieces, new DrawnParts(pieces, mesh.Sources), mesh.Sections, mesh.Equipped, mesh.Races, compare: version != "");
        var view = map.Picture(width, height, camera.Lens ?? Lens.Usual).TakenFrom(camera);
        string[] absent = empty ? [] : [.. requested.Except(map.Worn)];
        string[] unseen = [.. requested.Intersect(map.Worn).Except(view.Seen)];
        bool none = requested.Length == 0 ? view.Seen.Length == 0 : !requested.Intersect(view.Seen).Any();
        string missing = empty ? "no character in this picture" : map.Worn.Length == 0 || requested.Length > 0 && absent.Length == requested.Length
            ? "no matching opaque clothes" : !pieces.Any(p => p is { Kind: FitMap.Surface.Body, Bind: not null }) ? "no body skin recorded" : "";
        // A saved design can supply other clothes even when every requested slot is out of frame.
        // Don't draw their patches or count them as evidence from an unmeasured picture.
        if (none) view = view with { Patches = [], BareAtRest = [], Unjudged = [], Apart = [] };
        var photo = new Photo(bmp, name, viewName, camera, sample, view, absent, unseen, none, missing, map.Garments);
        photos.Add(photo);
        if (survey == null || survey.Views.Length == 0 && missing == "")
        {
            source = photo;
            survey = missing == "" ? map.Scan(camera) : new(camera, [], missing);
        }
    }

    // Keep only patch data between views. The temporary bitmaps are still available
    // after the recordings are released. Apply all exclusions before drawing any rings.
    public void Save(string folder, List<GapReport.Shot> shots, List<object>? timeline, Action<string> report,
        Action<string>? select = null, Action<string>? complete = null)
    {
        if (survey == null || source == null) return;
        var round = survey.Finish(photos.Select(p => p.Result));
        string missing = survey.NotMeasured != "" ? survey.NotMeasured : leftOut.Length > 0 ? "parts are missing" : "";
        foreach (var photo in photos)
        {
            select?.Invoke(photo.Name);
            var shot = SavePicture(folder, photo, source, round, missing, report);
            complete?.Invoke(photo.Name);
            shots.Add(shot);
            var time = photo.Time;
            timeline?.Add(new
            {
                shot.Picture, time.Motion, time.Frame, time.Count, time.Seconds, photo.View,
                Display = "Gaps", Version = version, LeftOut = leftOut, shot.Pixels,
                DistanceMm = (double?)null, ContactPairs = (int?)null, shot.Unseen, BendDegrees = (double?)null, PeakMm = (double?)null
            });
        }
    }

    /// <summary>The first picture, for a window of its own. Its files stay in this folder until then.</summary>
    public IChecked Look(string folder)
    {
        var shots = new List<GapReport.Shot>();
        Save(folder, shots, null, _ => { });
        var photo = photos[0];
        var round = survey!.Finish(photos.Select(p => p.Result));
        var view = photo.Result.Exclude(round.OpenWork);
        string unknown = shots[0].NotMeasured, missing = shots[0].AllRoundNotMeasured;
        var places = GapMap.Group(view.Patches, p => p);
        return new Seen(Path.Combine(folder, photo.Name + ".png"), photo.Bmp, view)
        {
            Summary = Said(view, places, unknown) + "   ·   " + (missing != "" && round.Places.Length == 0 ? "" : "from all round: ") + Around(round, missing),
            Where = [.. places.Select(Detail), .. new[] { AlsoAtRest(view) }.Where(l => l != ""),
                .. round.Places.Length > 0 ? new[] { "From all round:" } : [], .. round.Places.Select(Detail), .. AlsoAtRest(round).Where(l => !l.Contains("--camera"))],
            Not = [.. photo.Unseen.Length > 0 ? new[] { $"{Sight.Said(photo.Unseen)} not in this picture" } : [],
                .. photo.Absent.Length > 0 ? new[] { $"{Sight.Said(photo.Absent)} see-through, hidden or unmatched" } : [],
                .. round.Places.Length > 0 && missing != "" ? new[] { missing } : [],
                .. round.OpenWork.Count > 0 ? new[] { NotChecked(round) } : [], .. NotJudged(view.Apart.Union(round.Apart))]
        };
    }

    sealed class Seen(string file, string bmp, GapMap.View view) : IChecked
    {
        public string Title => "Gaps between pieces";
        public string Hint => "Pink is skin that shows between two pieces which cover it at rest. Where it is orange, one looks inside. Point at a place for its size.";
        public string Mode => "Gaps";
        public BitmapSource Original { get; } = Load(bmp);
        public BitmapSource Image { get; } = Load(file);
        public required string Summary { get; init; }
        public required string[] Where { get; init; }
        public required string[] Not { get; init; }

        static BitmapSource Load(string file)
        {
            var image = BitmapFrame.Create(new Uri(file), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }

        public string At(int pixel) =>
            view.Patches.FirstOrDefault(p => p.Marked.Contains(pixel)) is { } gap ? Detail([gap]) :
            view.BareAtRest.FirstOrDefault(p => p.Marked.Contains(pixel)) is { } open ? "Open at rest too: " + Detail([open]) : "Point at a marked place";

        public void Save(string path)
        {
            File.Copy(file, path, true);
            File.Copy(Path.ChangeExtension(file, ".json"), Path.ChangeExtension(path, ".json"), true);
        }
    }

    static string Said(GapMap.View view, List<List<GapMap.Patch>> places, string unknown) =>
        unknown != "" ? $"Not measured: {unknown}" : places.Count == 0 ? "No gaps found in this view"
            : $"{Count(places.Count)} in this view, {view.Patches.Sum(p => p.AreaMm2):0.#} mm²";
    static string Around(GapMap.Round round, string missing) =>
        missing != "" && round.Places.Length == 0 ? $"Not measured: {missing}" : Count(round.Places.Length);

    GapReport.Shot SavePicture(string folder, Photo photo, Photo recording, GapMap.Round round, string missing, Action<string> warn)
    {
        var image = BitmapFrame.Create(new Uri(photo.Bmp), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        string name = photo.Name, file = name + ".png";
        var view = photo.Result.Exclude(round.OpenWork);
        var places = GapMap.Group(view.Patches, p => p);
        string unknown = photo.Missing != "" ? photo.Missing : photo.None ? "clothes not in this picture"
            : leftOut.Length > 0 && view.Patches.Length == 0 ? "parts are missing" : "";
        int? pixels = unknown == "" ? view.Patches.Sum(p => p.Pixels) : null;
        string summary = Said(view, places, unknown), around = Around(round, missing);
        if (pixels == null) warn($"Warning: {name}   {summary}");
        else Console.WriteLine($"{name}   {summary}");
        foreach (var place in places) Console.WriteLine("      " + Detail(place));
        string rest = AlsoAtRest(view);
        if (rest != "") Console.WriteLine("      " + rest);
        foreach (string line in NotJudged(view.Apart)) Console.WriteLine("      " + line);
        if (photo.Unseen.Length > 0) Console.WriteLine($"      {Sight.Said(photo.Unseen)} not in this picture");
        if (photo.Absent.Length > 0) Console.WriteLine($"      {Sight.Said(photo.Absent)} see-through, hidden or unmatched");
        if (photo == recording)
        {
            if (missing != "") warn($"Warning: {name}   From all round: {around}" + (round.Places.Length > 0 ? $"   ·   {missing}" : ""));
            else Console.WriteLine($"   From all round: {around}");
            foreach (var place in round.Places) Console.WriteLine("      " + Detail(place));
            foreach (string line in AlsoAtRest(round)) Console.WriteLine("      " + line);
            if (round.OpenWork.Count > 0) Console.WriteLine("      " + NotChecked(round));
            foreach (string line in NotJudged(round.Apart.Except(view.Apart))) Console.WriteLine("      " + line);
        }
        Paint(image, view, [summary, .. places.Take(4).Select(Short), .. new[] { rest }.Where(l => l != ""),
            $"All round   ·   {around}" + (view.OpenWork.Count == 0 ? "" : "   ·   Open work excluded")], Path.Combine(folder, file));
        var report = new
        {
            Width = image.PixelWidth, Height = image.PixelHeight, Mode = "Gaps", Moment = moment, photo.Time.Motion, photo.Time.Frame, photo.Camera,
            Method = "Enclosed body skin of at least 1 mm² in projection, with the hidden backs of the skin. InsideMm2 is their part of AreaMm2: the engine leaves them out, so one looks inside the arm or leg there. More than half was covered by similarly facing worn cloth within 15 mm along the resting skin normal. Places are grouped within 30 mm at rest or where they show the same skin.",
            Limits = "Places to inspect. Triangles before texture cutouts, with lace and other see-through cloth taken for solid. Glass, missing skin, scenery and holes to the background are not measured. Meshes bordering more than 10 openings in one view are excluded, including slits beside them.",
            Units = "X and Y in pixels from the upper left of each view. RestMm in model axes. PosedMm in the recording camera's axes. AllRound uses its named recording, 1 mm per pixel, and angles in degrees as in --views.",
            Pixels = pixels, AreaMm2 = pixels == null ? (double?)null : view.Patches.Sum(p => p.AreaMm2),
            InsideMm2 = pixels == null ? (double?)null : view.Patches.Sum(p => p.InsideMm2),
            Places = pixels == null ? (int?)null : places.Count, view.Patches, view.BareAtRest,
            NotMeasured = pixels == null ? unknown : "", photo.Garments, NotInPicture = photo.Unseen, SeeThroughOrHidden = photo.Absent, LeftOut = leftOut,
            NotCompared = view.Apart.Union(round.Apart).Select(a => new[] { a.Item1, a.Item2 }),
            round.OpenWork, OpenWorkMaterials = round.OpenWork.Keys.ToDictionary(m => m, m => round.Meshes.GetValueOrDefault(m, "")), AllRound = new { Picture = recording.Name + ".png", recording.Camera, Sides = survey!.Views.Length, round.Places, round.BareAtRest, NotMeasured = missing }
        };
        File.WriteAllText(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(report, Options));
        // The painted pixels aren't needed any more.
        GapMap.Patch[] Bare(GapMap.Patch[] patches) => [.. patches.Select(p => p with { Marked = [], Inside = [] })];
        return new(subject, moment, version == "before", file, pixels, photo.None, report.NotMeasured, missing, photo.Camera,
            view with { Patches = Bare(view.Patches), BareAtRest = Bare(view.BareAtRest), Unjudged = [], Skin = [], Eighths = [] }, photo == recording ? round : null, photo.Absent);
    }

    const uint Skin = 0xFF3689, Inside = 0xFFB02E, Rest = 0x35D9E8;

    static void Paint(BitmapSource image, GapMap.View view, string[] lines, string file)
    {
        int w = image.PixelWidth, h = image.PixelHeight;
        var pixels = new uint[w * h];
        new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 4 * w, 0);
        for (int i = 0; i < pixels.Length; ++i) pixels[i] = FitOverlay.Dim(pixels[i]);
        foreach (int i in view.Marked) pixels[i] = Skin;
        foreach (int i in view.Patches.SelectMany(p => p.Inside)) pixels[i] = Inside;
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4), new Rect(0, 0, w, h));
            var face = new Typeface("Segoe UI Semibold");
            // Only the marks that this picture has.
            List<(string Name, uint Colour, bool Ring)> marks = [];
            if (view.Patches.Any(p => p.Pixels > p.InsidePixels)) marks.Add(("skin", Skin, false));
            if (view.Patches.Any(p => p.InsidePixels > 0)) marks.Add(("one looks inside", Inside, false));
            if (view.BareAtRest.Length > 0) marks.Add(("also open at rest", Rest, true));
            double top = marks.Count == 0 ? 35 : 59, height = top + 15 + 24 * lines.Length;
            Rect[] corners = [new(20, h - height - 20, 480, height), new(w - 500, h - height - 20, 480, height),
                new(20, 20, 480, height), new(w - 500, 20, 480, height)];
            var box = corners.MinBy(r => view.Patches.Count(p => r.Contains(p.X, p.Y)));
            d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 16, 23, 33)), null, box, 10, 10);
            static Brush Ink(uint rgb) => new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            void Label(string text, double y, double size, Brush brush, double x = 0)
            {
                var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, 1);
                if (label.Width > box.Width - 36 - x) label.SetFontSize(size * (box.Width - 36 - x) / label.Width);
                d.DrawText(label, new Point(box.X + 18 + x, box.Y + y));
            }
            Label("GAPS    /    VISIBLE SKIN", 10, 16, Brushes.HotPink);
            double x = 0;
            foreach (var (name, colour, ring) in marks)
            {
                var mark = new Point(box.X + 26 + x, box.Y + 47);
                if (ring) d.DrawEllipse(null, new Pen(Ink(colour), 1.6), mark, 7, 7);
                else d.DrawEllipse(Ink(colour), null, mark, 7, 7);
                Label(name, 36, 15, Brushes.White, x + 22);
                x += 40 + name.Length * 7.6;
            }
            for (int i = 0; i < lines.Length; i++) Label(lines[i], top + i * 24, i == 0 ? 19 : 16, Brushes.White);
            foreach (var patch in view.BareAtRest.Concat(view.Patches))
            {
                var centre = new Point(patch.X + .5, patch.Y + .5);
                double radius = Math.Max(15, 5 + patch.Marked.Max(i => (new Point(i % w + .5, i / w + .5) - centre).Length));
                d.DrawEllipse(null, view.BareAtRest.Contains(patch) ? new Pen(Ink(Rest), 1.2) : new Pen(Brushes.White, 1.6), centre, radius, radius);
            }
        }
        var result = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        using var output = File.Create(file);
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(result) } }.Save(output);
    }
}
