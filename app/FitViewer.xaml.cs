using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;

namespace AetherFrame;

internal partial class FitViewer : Window
{
    readonly FitOverlay overlay;
    readonly string Hint = "Point at a coloured pixel for its depth. Measurements use submitted triangles and may include alpha cutouts.";

    readonly SourceLookup? sources;
    readonly string geometry;
    int selected = -1, spot;
    internal FitViewer(FitOverlay overlay, SourceLookup? sources, string geometry)
    {
        InitializeComponent();
        this.overlay = overlay;
        this.sources = sources;
        this.geometry = geometry;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        FrameArea.Width = overlay.Map.Width;
        FrameArea.Height = overlay.Map.Height;
        if (overlay.Map.Regions == null)
        {
            Next.IsEnabled = overlay.Map.Spots.Count > 0;
            if (overlay.Map.Spots.Count <= 1) Next.Content = "Peak";
            if (overlay.Map.Clearance is { Pixels: > 0 }) Next.IsEnabled = true;
            if (overlay.Map.Spots.Count > 0) Every.Visibility = Visibility.Visible;
            SelectPixel(ContactSource.Peak(overlay.Map));
        }
        else Inspector.Visibility = Visibility.Collapsed;
        if (overlay.Map.Regions != null)
        {
            Heading.Text = "Skin by body part";
            Hint = "Hover to identify a skin section and side. Grey marks unmatched skin. Texture cutouts can change visibility.";
        }
        if (overlay.Map.Clearance is { } gaps)
        {
            Heading.Text = "Room under the cloth";
            Hint = $"Hatching marks {gaps.Unmeasured:N0} garment pixels without a skin match within 100 mm. Hover to measure a gap.";
        }
        Picture.Source = overlay.Image;
        // Tail and hair have colours of their own in the picture and count apart from the skin.
        Summary.Text = string.Join("\n", [overlay.Summary, .. overlay.Map.Contacts?.Brief.Select(l => l.Text) ?? []]);
        Readout.Text = Hint;
    }

    void OnOriginal(object sender, RoutedEventArgs e) =>
        Picture.Source = Source.IsChecked == true ? overlay.Original : overlay.Image;

    void OnLeave(object sender, MouseEventArgs e) => Readout.Text = Hint;

    void SelectPixel(int pixel)
    {
        var map = overlay.Map;
        Readout.Text = Hint;
        selected = pixel;
        Pin.Visibility = pixel >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pixel >= 0)
        {
            System.Windows.Controls.Canvas.SetLeft(Pin, pixel % map.Width + .5 - Pin.Width / 2);
            System.Windows.Controls.Canvas.SetTop(Pin, pixel / map.Width + .5 - Pin.Height / 2);
            Column.Text = (pixel % map.Width).ToString();
            Row.Text = (pixel / map.Width).ToString();
        }
        var detail = ContactSource.At(map, sources, pixel);
        Export.IsEnabled = detail != null;
        Details.Text = (detail?.Describe() ?? (pixel < 0 ? "No measurement in this view." : TailOrHair(pixel) is { } what ? what + "." : "No measured contact at this pixel.")) +
            (sources?.MissingSlots is { Length: > 0 } missing ? "\n\nUnavailable slots   " + string.Join(", ", missing) : "");
        Details.ScrollToHome();
    }

    void OnGo(object sender, RoutedEventArgs e)
    {
        var map = overlay.Map;
        try { SelectPixel(ContactSource.Pixel([Column.Text, Row.Text], map.Width, map.Height)); }
        catch (ArgumentException) { Readout.Text = $"Enter X from 0 to {map.Width-1} and Y from 0 to {map.Height-1}."; }
    }

    void OnPick(object sender, MouseButtonEventArgs e)
    {
        FrameArea.Width = overlay.Map.Width;
        FrameArea.Height = overlay.Map.Height;
        if (overlay.Map.Regions == null) SelectPixel(PixelAt(e));
    }

    void OnNext(object sender, RoutedEventArgs e)
    {
        var map = overlay.Map;
        if (map.Clearance != null) { SelectPixel(ContactSource.Peak(map)); return; }
        var peak = map.Spots[spot = (spot + 1) % map.Spots.Count];
        SelectPixel(peak.Y * map.Width + peak.X);
    }

    void OnContactSave(object sender, RoutedEventArgs e)
    {
        var file = new SaveFileDialog { Filter = "Contact JSON|*.json", FileName = $"{overlay.Mode}-{selected % overlay.Map.Width}-{selected / overlay.Map.Width}.json" };
        if (file.ShowDialog(this) != true) return;
        try { ContactSource.Save(file.FileName, overlay.Map, sources, selected); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save contact"); }
    }

    void OnEverySave(object sender, RoutedEventArgs e)
    {
        var file = new SaveFileDialog { Filter = "Contact JSON|*.json", FileName = $"{overlay.Mode}, every spot.json" };
        if (file.ShowDialog(this) != true) return;
        try { overlay.SaveSpots(file.FileName, sources); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save the spots"); }
    }

    void OnGeometry(object sender, RoutedEventArgs e)
    {
        var file = new SaveFileDialog { Filter = "AetherFrame geometry|*.fit", FileName = $"{overlay.Mode}.fit" };
        if (file.ShowDialog(this) != true) return;
        try { System.IO.File.Copy(geometry, file.FileName, true); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save geometry"); }
    }

    int PixelAt(MouseEventArgs e)
    {
        var map = overlay.Map;
        Point p = e.GetPosition(Picture);
        int x = Math.Clamp((int)(p.X * map.Width / Picture.ActualWidth), 0, map.Width - 1);
        int y = Math.Clamp((int)(p.Y * map.Height / Picture.ActualHeight), 0, map.Height - 1);
        return y * map.Width + x;
    }

    string? TailOrHair(int pixel) => (overlay.Map.Contacts?.ColourAt(pixel) ?? 0) switch
    {
        TailAndHair.TailColour => "The tail goes through the clothes here", TailAndHair.HairColour => "Hair lies in or on the clothes here", _ => null
    };

    void OnPoint(object sender, MouseEventArgs e)
    {
        var map = overlay.Map;
        int i = PixelAt(e), x = i % map.Width, y = i / map.Width;
        var pixel = map.Visible[i];
        string surface = pixel.InverseW > 0 ? $"{map.Pieces[pixel.Draw].Kind} {pixel.Draw}" : "Background";
        string result = map.Regions != null ? map.Regions[i]?.Replace('-', ' ') ?? "No visible skin here"
            : map.Clearance != null
            ? map.Target[i] >= 0 ? $"{map.Depth[i]:F3} mm to skin draw {map.Target[i]}" :
                map.GarmentAt(i) ? "No skin match within 100 mm" : "Point at clothing"
            : map.Target[i] >= 0 ? $"{map.Depth[i]:F3} mm through garment draw {map.Target[i]}" : TailOrHair(i) ?? "No measured overlap here";
        Readout.Text = $"({x}, {y})    {surface}    ·    {result}";
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var save = new SaveFileDialog { Filter = "PNG picture|*.png", FileName = overlay.Mode + ".png" };
        if (save.ShowDialog(this) != true) return;
        var json = System.IO.Path.ChangeExtension(save.FileName, ".json");
        if (System.IO.File.Exists(json) && MessageBox.Show(this, $"Replace {json}?", "Save inspection",
            MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { overlay.Save(save.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save inspection"); }
    }
}
