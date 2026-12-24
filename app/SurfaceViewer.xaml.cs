using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;

namespace AetherFrame;

/// <summary>Backs of surfaces, or cloth through cloth, in the picture that was on screen.</summary>
internal partial class SurfaceViewer : Window
{
    readonly SurfaceOverlay overlay;
    readonly string hint;

    internal SurfaceViewer(SurfaceOverlay overlay)
    {
        InitializeComponent();
        this.overlay = overlay;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Title = Heading.Text = overlay.Backs != null ? "Backs of surfaces" : "Cloth through cloth";
        hint = overlay.Backs != null
            ? "Point at a surface for its name. A single sheet of cloth shows its back where it hangs open, and that can be right."
            : "Point at a coloured pixel for the two pieces. The resting model says which one should cover the other.";
        Picture.Source = overlay.Image;
        Summary.Text = overlay.Summary;
        Details.Text = string.Join("\n\n", [.. overlay.Where, .. overlay.Not]);
        Readout.Text = hint;
    }

    void OnOriginal(object sender, RoutedEventArgs e) => Picture.Source = Source.IsChecked == true ? overlay.Original : overlay.Image;

    void OnLeave(object sender, MouseEventArgs e) => Readout.Text = hint;

    void OnPoint(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(Picture);
        int x = Math.Clamp((int)(p.X * overlay.Width / Picture.ActualWidth), 0, overlay.Width - 1);
        int y = Math.Clamp((int)(p.Y * overlay.Height / Picture.ActualHeight), 0, overlay.Height - 1);
        Readout.Text = $"({x}, {y})    {overlay.At(y * overlay.Width + x)}";
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var save = new SaveFileDialog { Filter = "PNG picture|*.png", FileName = overlay.Mode + ".png" };
        if (save.ShowDialog(this) != true) return;
        string json = System.IO.Path.ChangeExtension(save.FileName, ".json");
        if (System.IO.File.Exists(json) && MessageBox.Show(this, $"Replace {json}?", "Save picture and data", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { overlay.Save(save.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save"); }
    }
}
