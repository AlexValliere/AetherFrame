using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Part = AetherFrame.MeshParts.Part;

namespace AetherFrame;

internal sealed partial class LayerDialog : Window
{
    internal sealed record Row(int Frame, double DistanceMm, long ContactPairs, string Image, bool Complete);
    readonly IReadOnlyList<Part> parts;
    readonly int count;
    readonly Func<string, string, int, int, Action<Row>, CancellationToken, Task> run;
    readonly Action<string> save;
    CancellationTokenSource? active;
    bool closing, previewFailed;

    internal LayerDialog(IReadOnlyList<Part> parts, MotionSample current, string title,
        Func<string, string, int, int, Action<Row>, CancellationToken, Task> run, Action<string> save)
    {
        this.parts = parts;
        this.run = run;
        this.save = save;
        count = current.Count;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Motion.Text = title;
        Limits.Text = $"Frames 0–{count - 1}   ·   30 fps   ·   paused at {current.Frame}";
        First.Text = Last.Text = current.Frame.ToString();
        Filter(PartA, PartB, "");
        Filter(PartB, PartA, "");
    }

    void Filter(ComboBox box, ComboBox other, string query)
    {
        var old = box.SelectedItem as Part;
        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        var matches = parts.Where(p => Match(p.Id) || Match(p.Material) || Match(p.Label)).ToArray();
        box.ItemsSource = matches;
        box.SelectedItem = matches.FirstOrDefault(p => p.Id.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? matches.FirstOrDefault(p => p == old)
            ?? matches.FirstOrDefault(p => p.Id != (other.SelectedItem as Part)?.Id)
            ?? matches.FirstOrDefault();
        box.IsEnabled = matches.Length > 0;
        Refresh();
    }

    void OnFilter(object sender, TextChangedEventArgs e)
    {
        if (sender == FilterA) Filter(PartA, PartB, FilterA.Text.Trim());
        else Filter(PartB, PartA, FilterB.Text.Trim());
    }

    void OnChange(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) Refresh();
    }

    void Refresh()
    {
        ClearResults();
        Scan.IsEnabled = false;
        if (parts.Count < 2) Status.Text = "Choose an outfit with at least two separate pieces.";
        else if (PartA.SelectedItem is not Part a || PartB.SelectedItem is not Part b)
            Status.Text = "No matching piece. Check both search fields.";
        else if (a.Id == b.Id) Status.Text = "Choose two different pieces.";
        else if (!int.TryParse(First.Text, out int first) || !int.TryParse(Last.Text, out int last) ||
                 first < 0 || last < first || last >= count)
            Status.Text = $"Choose a range from 0 to {count - 1}, first frame through last.";
        else
        {
            Status.Text = $"{a.Id}   ↔   {b.Id}   ·   {last - first + 1:N0} {(first == last ? "frame" : "frames")}";
            Scan.IsEnabled = true;
        }
    }

    void ClearResults()
    {
        Save.IsEnabled = previewFailed = false;
        Frames.Items.Clear();
        Picture.Source = null;
        Empty.Visibility = Visibility.Visible;
    }

    async void OnMeasure(object sender, RoutedEventArgs e)
    {
        if (active != null || !Scan.IsEnabled) return;
        var a = (Part)PartA.SelectedItem;
        var b = (Part)PartB.SelectedItem;
        int first = int.Parse(First.Text), last = int.Parse(Last.Text);
        ClearResults();
        using var source = new CancellationTokenSource();
        active = source;
        Settings.IsEnabled = Scan.IsEnabled = false;
        Stop.Content = "Cancel";
        Status.Text = "Preparing the first frame…";
        void Add(Row row)
        {
            if (active != source || source.IsCancellationRequested) return;
            if (row.Frame != first + Frames.Items.Count || row.Frame > last)
                throw new InvalidDataException($"Unexpected frame {row.Frame}.");
            bool follow = Frames.SelectedIndex == Frames.Items.Count - 1;
            Frames.Items.Add(row);
            Status.Text = $"Frame {row.Frame}   ·   {Frames.Items.Count} of {last - first + 1}";
            if (follow) Frames.SelectedItem = row;
        }
        try
        {
            await run(a.Id, b.Id, first, last, Add, source.Token);
            source.Token.ThrowIfCancellationRequested();
            if (Frames.Items.Count != last - first + 1) throw new InvalidDataException("Incomplete frame range.");
            var nearest = Frames.Items.Cast<Row>().OrderBy(r => r.DistanceMm).ThenByDescending(r => r.ContactPairs).First();
            Frames.SelectedItem = nearest;
            if (previewFailed) throw new IOException("Unable to load a marked frame. Run the measurement again.");
            Status.Text = $"Minimum {nearest.DistanceMm:F5} mm at frame {nearest.Frame}   ·   {nearest.ContactPairs:N0} contact pairs";
            if (Frames.Items.Cast<Row>().Any(r => !r.Complete)) Status.Text += "   ·   Some parts couldn't be measured";
            Save.IsEnabled = true;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { Status.Text = "Measurement cancelled."; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            active = null;
            Settings.IsEnabled = Scan.IsEnabled = Stop.IsEnabled = true;
            Stop.Content = "Close";
            if (closing) _ = Dispatcher.InvokeAsync(Close);
        }
    }

    void OnFrame(object sender, SelectionChangedEventArgs e)
    {
        if (Frames.SelectedItem is not Row row) return;
        try
        {
            // Decode once and release the file so the next run can reuse its temporary folder.
            using var stream = File.OpenRead(row.Image);
            Picture.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Empty.Visibility = Visibility.Collapsed;
            Frames.ScrollIntoView(row);
        }
        catch (Exception ex)
        {
            Picture.Source = null;
            Save.IsEnabled = false;
            previewFailed = true;
            Status.Text = ex.Message;
        }
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Save the report and marked frames" };
        if (picker.ShowDialog(this) != true) return;
        try { save(picker.FolderName); Status.Text = $"Report saved in {picker.FolderName}"; }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void CancelRun()
    {
        Stop.IsEnabled = false;
        Status.Text = "Stopping after the current frame…";
        active?.Cancel();
    }

    void OnStop(object sender, RoutedEventArgs e)
    {
        if (active == null) Close();
        else CancelRun();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; OnStop(this, e); }
        base.OnKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (active != null) { e.Cancel = closing = true; CancelRun(); }
        base.OnClosing(e);
    }
}
