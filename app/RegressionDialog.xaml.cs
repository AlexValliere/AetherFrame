using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace AetherFrame;

internal sealed partial class RegressionDialog : Window
{
    internal sealed record Request(string Baseline, string Candidate, string[] BeforeOptions, string[] AfterOptions,
        string Plan, string Folder, int Repeat);

    readonly Func<Request, Action<string>, CancellationToken, Task<string>> run;
    CancellationTokenSource? active;
    bool closing;
    const string SuiteFilter = "Motion comparison suite|*.json";

    /// <param name="candidate">The package that is asked about, or nothing.</param>
    internal RegressionDialog(string initialPlan, Func<Request, Action<string>, CancellationToken, Task<string>> run, string candidate = "")
    {
        InitializeComponent();
        Candidate.Text = candidate;
        Folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AetherFrame");
        this.run = run;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Plan.Text = initialPlan;
        Repeat.ItemsSource = Enumerable.Range(1, 10);
        Repeat.SelectedIndex = 1;
    }

    void OnBrowse(object sender, RoutedEventArgs e)
    {
        bool before = sender is Button { Tag: "Before" };
        var picker = new OpenFileDialog
        {
            Title = before ? "Choose the package from before" : "Choose the package to compare",
            Filter = "Penumbra packages|*.pmp"
        };
        if (picker.ShowDialog(this) == true)
            (before ? Baseline : Candidate).Text = picker.FileName;
    }

    void OnCopy(object sender, RoutedEventArgs e) => AfterOptions.Text = BeforeOptions.Text;

    void OnFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose output folder" };
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    void OnLoad(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = SuiteFilter, Title = "Load test suite" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            Plan.Text = File.ReadAllText(picker.FileName);
            Feedback($"Loaded {picker.SafeFileName}.");
        }
        catch (Exception ex) { Feedback(ex.Message, true); }
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = SuiteFilter, FileName = "motion-suite.json", DefaultExt = ".json" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!Path.GetExtension(picker.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Save the test suite as a .json file.");
            RegressionSuite.Parse(Plan.Text);
            File.WriteAllText(picker.FileName, Plan.Text);
            Feedback($"Saved {picker.SafeFileName}.");
        }
        catch (Exception ex) { Feedback(ex.Message, true); }
    }

    void OnOpen(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = ReportPath.Text;
            if (!File.Exists(path) || !Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The HTML report is unavailable.");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Feedback(ex.Message, true); }
    }

    void Feedback(string message, bool error = false)
    {
        Status.Foreground = error ? Brushes.LightSalmon : Brushes.LightSteelBlue;
        Status.Text = message;
    }

    void ShowProgress(string message)
    {
        Feedback(message);
        // The reporter prefixes each capture with its ordinal and total (e.g. 5/66).
        var counts = message.Split(' ', 2)[0].Split('/');
        if (counts.Length != 2 || !int.TryParse(counts[0], out int current) ||
            !int.TryParse(counts[1], out int total) || total < 1 || current < 1 || current > total) return;
        Progress.Maximum = total;
        Progress.Value = current;
        Progress.IsIndeterminate = false;
    }

    Request ReadRequest()
    {
        static string Package(string value, string label)
        {
            string path = value.Trim().Trim('"');
            if (!File.Exists(path) || !Path.GetExtension(path).Equals(".pmp", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Choose an existing .pmp file for {label}.");
            return Path.GetFullPath(path);
        }

        static string[] Options(string text) => text.Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string before = Package(Baseline.Text, "Before"), after = Package(Candidate.Text, "After");
        string folder = Folder.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(folder) || File.Exists(folder))
            throw new ArgumentException("Choose a folder for the report.");
        if (Repeat.SelectedItem is not int count || count is < 1 or > 10)
            throw new ArgumentException("Choose 1 to 10 repeats.");
        return new(before, after, Options(BeforeOptions.Text), Options(AfterOptions.Text),
            Plan.Text, Path.GetFullPath(folder), count);
    }

    async void OnStart(object sender, RoutedEventArgs e)
    {
        if (active != null) return;
        Request request;
        try { request = ReadRequest(); }
        catch (Exception ex) { Feedback(ex.Message, true); return; }
        using var source = new CancellationTokenSource();
        active = source;
        Start.IsEnabled = Form.IsEnabled = false;
        Result.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Stop.Content = "Cancel run";
        Feedback("Preparing comparison…");
        // A worker can report progress after a cancellation or even after the next run starts.
        void Report(string message) => Dispatcher.InvokeAsync(() =>
        {
            if (active == source && !source.IsCancellationRequested) ShowProgress(message);
        });
        try
        {
            ReportPath.Text = await run(request, Report, source.Token);
            Result.Visibility = Visibility.Visible;
            Feedback("Comparison complete.");
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { Feedback("Comparison cancelled."); }
        catch (Exception ex) { Feedback(ex.Message, true); }
        finally
        {
            active = null;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            Start.IsEnabled = Form.IsEnabled = Stop.IsEnabled = true;
            Stop.Content = "Close";
            if (closing) _ = Dispatcher.InvokeAsync(Close);
        }
    }

    void CancelRun()
    {
        Stop.IsEnabled = false;
        Feedback("Stopping after the current frame…");
        active?.Cancel();
    }

    void OnStop(object sender, RoutedEventArgs e)
    {
        if (active == null) Close();
        else CancelRun();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnStop(this, e);
        }
        base.OnKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (active != null)
        {
            e.Cancel = closing = true;
            CancelRun();
        }
        base.OnClosing(e);
    }
}
