using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AetherFrame;

internal sealed partial class MotionViewer : Window
{
    /// <param name="Says">What was found, or why nothing is known.</param>
    /// <param name="Unseen">The clothes aren't in the picture, or hardly.</param>
    sealed record Capture(MotionSample Time, string Real, string Map, int Pixels, float Peak, string Says, bool Unseen);
    readonly List<Capture> frames = [];
    readonly Func<string, Task<string>> send;
    readonly MotionSample current;
    readonly Func<MeshVisibility> resolve;
    readonly string[] pieces;
    (SkinSections Sections, SourceLookup? Sources) names;
    bool kept;              // the geometry of the frames with contact
    readonly DirectoryInfo cache;
    readonly Dispatcher worker;
    bool scanning, stop, closing;
    volatile int revision;

    /// <param name="resolve">What is worn, with the source of each triangle.</param>
    /// <param name="pieces">The slots of the clothes that are checked, as in sho.</param>
    public MotionViewer(Func<string, Task<string>> send, MotionSample current, string title, Func<MeshVisibility> resolve, string[] pieces)
    {
        InitializeComponent();
        this.send = send;
        this.current = current;
        this.resolve = resolve;
        this.pieces = pieces;
        ClipName.Text = title;
        Limits.Text = $"Frames 0–{current.Count - 1}   ·   30 fps   ·   paused at {current.Frame}";
        First.Text = Math.Max(0, current.Frame - 5).ToString();
        Last.Text = Math.Min(current.Count - 1, current.Frame + 5).ToString();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        cache = Directory.CreateTempSubdirectory("AetherFrame-Motion-");

        // Paint and encode on one WPF thread. Keep only the frame being viewed in memory.
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        worker = ready.Task.GetAwaiter().GetResult();
    }

    async Task<string> Ask(string command)
    {
        string reply = await send(command).WaitAsync(TimeSpan.FromSeconds(120));
        if (string.IsNullOrWhiteSpace(reply) || reply.StartsWith("error")) throw new IOException(reply);
        return reply;
    }

    static Capture Measure(MotionSample actual, string bmp, bool trace, (SkinSections, SourceLookup?) names, string[] pieces)
    {
        var overlay = new FitOverlay(bmp, names: names, pieces: pieces);
        string real = Path.ChangeExtension(bmp, ".png"), map = Path.ChangeExtension(bmp, ".heat.png");
        using (var output = File.Create(real))
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(overlay.Original) } }.Save(output);
        overlay.Save(map);
        File.Delete(bmp);
        if (trace && overlay.Map.Spots.Count != 0) File.Move(bmp + ".fit", real + ".fit");
        else File.Delete(bmp + ".fit");
        var spots = overlay.Map.Spots;
        return new(actual, real, map, spots.Sum(s => s.Pixels), spots.FirstOrDefault()?.Millimetres ?? 0, overlay.Summary, overlay.Unseen);
    }

    async void OnScan(object sender, RoutedEventArgs e)
    {
        if (scanning) { RequestStop(); return; }
        if (!int.TryParse(First.Text, out int first) || !int.TryParse(Last.Text, out int last) ||
            first < 0 || last < first || last >= current.Count)
        {
            Status.Text = $"Choose a range from 0 to {current.Count - 1}, first frame through last.";
            return;
        }
        scanning = true;
        stop = false;
        Scan.Content = "Cancel scan";
        Range.IsEnabled = Review.IsEnabled = false;
        ++revision;
        frames.Clear();
        Timeline.Maximum = 0;
        Picture.Source = Strip.Source = null;
        Metrics.Text = "";
        Empty.Visibility = Visibility.Visible;
        Empty.Text = "Preparing the first frame…";
        try
        {
            await worker.InvokeAsync(ClearFiles);
            kept = Trace.IsChecked == true;
            var mesh = resolve();
            names = (mesh.Sections, mesh.Sources);
            for (int i = first; !stop && i <= last; i++)
            {
                Status.Text = $"Scanning frame {i}   ·   {i - first + 1} of {last - first + 1}";
                string path = Path.Combine(cache.FullName, $"{i}.bmp");
                await Ask(MotionSample.Seek(i, i == first));
                await Ask("trace " + path);
                var actual = MotionSample.Parse(await Ask("moment"));
                actual.Verify(current.Motion, i);
                var capture = await worker.InvokeAsync(() => Measure(actual, path, kept, names, pieces));
                bool follow = frames.Count == 0 || Timeline.Value == frames.Count - 1;
                frames.Add(capture);
                Empty.Visibility = Visibility.Collapsed;
                Review.IsEnabled = true;
                Contact.IsEnabled = Peak.IsEnabled = frames.Any(f => f.Pixels > 0);
                Timeline.Maximum = frames.Count - 1;
                if (follow && frames.Count > 1) Timeline.Value = frames.Count - 1;
                else if (frames.Count == 1) ShowFrame();
                else Chart();
            }
            Status.Text = $"{(stop ? "Stopped" : "Done")}   ·   {frames.Count} captured   ·   {frames.Count(f => f.Pixels > 0)} with contact" +
                (frames.Count(f => f.Unseen) is > 0 and var unseen ? $"   ·   {unseen} without the clothes in the picture" : "");
        }
        catch (Exception ex) { Status.Text = $"Scan stopped. {ex.Message}"; }
        finally
        {
            scanning = false;
            Scan.Content = "Scan frames";
            Scan.IsEnabled = Range.IsEnabled = true;
            if (frames.Count > 0) ShowFrame();
            if (frames.Count == 0) Empty.Text = "No frames captured.";
            if (closing) Close();
        }
    }

    static readonly Brush Unknown = new SolidColorBrush(Color.FromRgb(0x2B, 0x36, 0x42));

    void Chart()
    {
        var bars = new DrawingGroup();
        using (var dc = bars.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, frames.Count, 25));
            for (int i = 0; i < frames.Count; i++)
            {
                float depth = frames[i].Peak;
                double height = frames[i].Unseen ? 25 : depth == 0 ? 2 : 5 + 20 * depth / FitMap.Limit;
                var colour = depth switch { 0 when frames[i].Unseen => Unknown, 0 => Brushes.SlateGray, < 1 => Brushes.Gold, < 3 => Brushes.Orange, _ => Brushes.Tomato };
                dc.DrawRectangle(colour, null, new Rect(i + .04, 25 - height, .92, height));
            }
            dc.DrawRectangle(Brushes.White, null, new Rect(Timeline.Value, 0, 1, 3));
        }
        Strip.Source = new DrawingImage(bars);
    }

    async void ShowFrame()
    {
        if (frames.Count == 0) return;
        int index = (int)Timeline.Value, request = ++revision;
        var shot = frames[index];
        InspectFrame.IsEnabled = !scanning && kept && shot.Pixels > 0;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < frames.Count;
        Chart();
        string path = Original.IsChecked == true ? shot.Real : shot.Map;
        try
        {
            var image = await worker.InvokeAsync(() =>
            {
                if (request != revision) return null;
                var frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            });
            if (request != revision) return;
            Picture.Source = image;
            Metrics.Text = $"Frame {shot.Time.Frame}   ·   {shot.Time.Seconds:F3} s   ·   " + (shot.Unseen ? shot.Says : $"{shot.Pixels:N0} pixels   ·   peak {shot.Peak:F2} mm");
        }
        catch (Exception ex) { if (request == revision) Status.Text = ex.Message; }
    }

    void OnInspectFrame(object sender, RoutedEventArgs e)
    {
        if (scanning || !kept || frames.Count == 0) return;
        string path = frames[(int)Timeline.Value].Real;
        try { new FitViewer(new FitOverlay(path, names: names, pieces: pieces), names.Sources, path + ".fit") { Owner = this }.ShowDialog(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Inspect captured frame"); }
    }

    void OnSelect(object sender, RoutedEventArgs e) => ShowFrame();
    void OnStep(object sender, RoutedEventArgs e) => Timeline.Value += sender == Next ? 1 : -1;
    void OnFirst(object sender, RoutedEventArgs e) => Timeline.Value = frames.FindIndex(f => f.Pixels > 0);
    void OnPeak(object sender, RoutedEventArgs e) => Timeline.Value = frames.IndexOf(frames.MaxBy(f => f.Peak)!);
    void OnBar(object sender, MouseButtonEventArgs e) =>
        Timeline.Value = Math.Min(frames.Count - 1, (int)(e.GetPosition(Strip).X * frames.Count / Strip.ActualWidth));

    void RequestStop()
    {
        stop = true;
        Scan.IsEnabled = false;
        Status.Text = "Stopping after the current frame…";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (scanning) { e.Cancel = closing = true; RequestStop(); }
        base.OnClosing(e);
    }

    void ClearFiles()
    {
        foreach (var file in cache.EnumerateFiles()) file.Delete();
    }

    protected override void OnClosed(EventArgs e)
    {
        ++revision;
        Picture.Source = null;
        try { worker.Invoke(ClearFiles); cache.Delete(); }
        catch (IOException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        finally { worker.BeginInvokeShutdown(DispatcherPriority.Background); }
        base.OnClosed(e);
    }
}
