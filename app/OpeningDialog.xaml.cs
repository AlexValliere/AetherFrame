using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AetherFrame;

/// <summary>The open edges of one piece in one held picture, against the skin all the way round.</summary>
internal sealed partial class OpeningDialog : Window
{
    readonly BitmapSource original;
    readonly FitMap.Piece[] pieces;
    readonly SourceLookup sources;
    readonly FitMap scene;
    OpeningCheck? check;

    /// <param name="path">The picture of the engine's trace, with its .fit beside it.</param>
    internal OpeningDialog(string path, SourceLookup? sources)
    {
        this.sources = sources ?? throw new InvalidDataException("The clothes couldn't be read.");
        pieces = FitMap.Read(path + ".fit");
        var sheets = OpeningReport.Sheets(pieces, sources);
        if (sheets.Length == 0) throw new InvalidDataException("These clothes can't be measured. All of them are hidden, or each triangle is there twice, as a front and a back in the same place.");
        original = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        original.Freeze();
        scene = new(original.PixelWidth, original.PixelHeight, pieces, sections: new());     // only what is in front of what
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Picture.Source = original;
        Sheets.ItemsSource = sheets;
        Sheets.SelectedIndex = 0;
    }

    async void OnSheet(object sender, SelectionChangedEventArgs e)
    {
        if (Sheets.SelectedItem is not OpeningReport.Sheet sheet) return;
        check = null;
        Openings.ItemsSource = null;
        Status.Text = "Measuring…";
        try
        {
            var found = await Task.Run(() => OpeningCheck.Measure(pieces, sheet.Draw));
            if (Sheets.SelectedItem != (object)sheet) return;       // another was chosen meanwhile
            check = found;
            var rows = found.Loops.Select(l => new OpeningReport.Row(l)).ToArray();
            Openings.ItemsSource = rows;
            Openings.SelectedItem = rows.MaxBy(r => r.Loop.RestLengthMm);
            string[] says = [rows.Length == 0 ? "No open edge of this piece goes all the way round. Try another piece." : rows.Length == 1 ? "1 opening." : $"{rows.Length} openings.",
                found.Skipped == 0 || rows.Length == 0 ? "" : found.Skipped == 1 ? "1 more edge branches, so it isn't measured." : $"{found.Skipped} more edges branch, so they aren't measured.",
                found.BodyTriangles == 0 ? "There is no body here to measure against." : found.FaceTriangles == 0 ? "There is no face here, so a collar may read too far." : ""];
            Status.Text = string.Join(" ", says.Where(s => s.Length > 0));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { Status.Text = ex.Message; }
    }

    void OnOpening(object sender, SelectionChangedEventArgs e) => Draw();
    void OnOriginal(object sender, RoutedEventArgs e) => Draw();

    void Draw()
    {
        Save.IsEnabled = Openings.SelectedItem != null;         // Ctrl+click takes the choice away
        Picture.Source = Source.IsChecked != true && check != null && Openings.SelectedItem is OpeningReport.Row row ? Marked(check.Draw, row) : original;
        if (Openings.SelectedItem != null) Openings.ScrollIntoView(Openings.SelectedItem);
    }

    BitmapSource Marked(int draw, OpeningReport.Row row)
    {
        var loop = row.Loop;
        int w = original.PixelWidth, h = original.PixelHeight;
        var at = OpeningReport.Project(pieces[draw], loop, scene);
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(original, new(0, 0, w, h));
            var ways = new Dictionary<(uint Colour, bool Hidden), StreamGeometry>();
            var open = new Dictionary<(uint, bool), StreamGeometryContext>();
            (uint, bool)? last = null;
            for (int i = 0; i < at.Length; i++)
            {
                int j = (i + 1) % at.Length;
                if (at[i] is not { } a || at[j] is not { } b) { last = null; continue; }
                var (p, q) = (loop.Samples[i], loop.Samples[j]);
                (uint, bool) kind = (p.Inside == true || q.Inside == true ? 0xFFB067u : p.Target != null && q.Target != null ? 0x59F6E5u : 0xB8BEC6u, a.Hidden || b.Hidden);
                if (!open.TryGetValue(kind, out var way)) open[kind] = way = (ways[kind] = new()).Open();
                if (last != kind) way.BeginFigure(new(a.X + .5, a.Y + .5), false, false);      // else the dashes would begin again at each corner
                way.LineTo(new(b.X + .5, b.Y + .5), true, true);
                last = kind;
            }
            foreach (var way in open.Values) way.Close();
            // what is hidden first, so that the front lies over it
            foreach (var ((colour, hidden), way) in ways.OrderByDescending(k => k.Key.Hidden))
            {
                var ink = new SolidColorBrush(Color.FromRgb((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour)) { Opacity = hidden ? .75 : 1 };
                if (!hidden) d.DrawGeometry(null, new(new SolidColorBrush(Color.FromArgb(190, 16, 23, 33)), 6), way);
                d.DrawGeometry(null, new(ink, hidden ? 1.6 : 3) { DashStyle = hidden ? new([3, 3], 0) : DashStyles.Solid }, way);
            }
            int least = Array.FindIndex(loop.Samples, s => s.SignedMm != null && s.Gap == row.Least);
            if (least >= 0 && at[least] is { } spot)
                foreach (var pen in new Pen[] { new(Brushes.Black, 5), new(Brushes.White, 2) })
                    d.DrawEllipse(null, pen, new(spot.X + .5, spot.Y + .5), 11, 11);
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        if (Sheets.SelectedItem is not OpeningReport.Sheet sheet) return;
        var file = new SaveFileDialog { Filter = "Openings JSON|*.json", FileName = $"Openings {sheet.Part.Id}.json" };
        if (file.ShowDialog(this) != true) return;
        if (Beside(file.FileName).Where(File.Exists).ToArray() is { Length: > 0 } old && MessageBox.Show(this,
            "Replace " + string.Join(" and ", old.Select(Path.GetFileName)) + "?", "Save report", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try
        {
            Store(file.FileName);
            Status.Text = $"Saved {file.FileName}, with the pictures beside it.";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save the report"); }
    }

    static string[] Beside(string file)
    {
        string name = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file));
        return [name + ".png", name + ", original.png"];
    }

    void Store(string file)
    {
        if (check == null || Sheets.SelectedItem is not OpeningReport.Sheet sheet || Openings.SelectedItem is not OpeningReport.Row row) return;
        OpeningReport.Save(file, check, sheet.Part.Id, sources);
        foreach (var (name, picture) in Beside(file).Zip([Marked(check.Draw, row), original]))
        {
            using var output = File.Create(name);
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(output);
        }
    }
}
