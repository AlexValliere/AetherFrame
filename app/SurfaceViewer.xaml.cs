using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>A checked picture, and what was found in it.</summary>
internal interface IChecked
{
    string Title { get; }
    /// <summary>What to do with the pointer, and how to read the colours.</summary>
    string Hint { get; }
    string Mode { get; }
    BitmapSource Original { get; }
    BitmapSource Image { get; }
    string Summary { get; }
    string[] Where { get; }
    /// <summary>What this says nothing about.</summary>
    string[] Not { get; }
    string At(int pixel);
    /// <summary>The picture, and all numbers beside it in a JSON file.</summary>
    void Save(string path);
}

/// <summary>Backs of surfaces, cloth through cloth, or gaps between pieces, in the picture that was on screen.</summary>
internal partial class SurfaceViewer : Window
{
    readonly IChecked overlay;

    internal SurfaceViewer(IChecked overlay)
    {
        InitializeComponent();
        this.overlay = overlay;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Title = Heading.Text = overlay.Title;
        Picture.Source = overlay.Image;
        Summary.Text = overlay.Summary;
        Details.Text = string.Join("\n\n", [.. overlay.Where, .. overlay.Not]);
        Readout.Text = overlay.Hint;
    }

    void OnOriginal(object sender, RoutedEventArgs e) => Picture.Source = Source.IsChecked == true ? overlay.Original : overlay.Image;

    void OnLeave(object sender, MouseEventArgs e) => Readout.Text = overlay.Hint;

    void OnPoint(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(Picture);
        int w = overlay.Original.PixelWidth, h = overlay.Original.PixelHeight;
        int x = Math.Clamp((int)(p.X * w / Picture.ActualWidth), 0, w - 1);
        int y = Math.Clamp((int)(p.Y * h / Picture.ActualHeight), 0, h - 1);
        Readout.Text = $"({x}, {y})    {overlay.At(y * w + x)}";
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
