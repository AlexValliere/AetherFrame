using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AetherFrame;

internal partial class CameraEditor : Window
{
    readonly CameraPose initial;
    readonly Action<CameraPose> preview;
    readonly DispatcherTimer later = new() { Interval = TimeSpan.FromMilliseconds(180) };
    public Dictionary<string, CameraPose> Presets { get; }

    public CameraEditor(CameraPose current, IReadOnlyDictionary<string, CameraPose> presets, Action<CameraPose> preview)
    {
        initial = current;
        this.preview = preview;
        Presets = new(presets, StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        Follow.ItemsSource = new[] { "Nothing", "Hips", "Left foot", "Right foot" };
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Loaded += (_, _) =>
        {
            // Leave the centre of the studio visible.
            if (Owner != null) Left += Math.Max(0, (Owner.ActualWidth - ActualWidth) / 2 - 20);
            Yaw.Focus();
            Yaw.SelectAll();
        };
        Fill(current);
        RefreshViews();
        later.Tick += (_, _) => Preview();
        Closed += (_, _) => later.Stop();
        foreach (var box in new[] { Yaw, Pitch, Distance, Side, HeightField, Depth, LensField })
            box.TextChanged += (_, _) => { later.Stop(); later.Start(); };
        Follow.SelectionChanged += (_, _) => { ShowTarget(); if (!filling) Preview(); };
        ViewName.TextChanged += (_, _) => UpdateSave();
    }

    bool filling;
    double lens = Lens.Usual;           // that the distance in its field belongs to

    /// <summary>With a foot, the target is a point of the character at rest.</summary>
    void ShowTarget() => TargetTitle.Text = Follow.SelectedIndex > 1 ? "Target on the character at rest, from between the feet" : "Target relative to the character’s feet";

    // Keep the exact captured value when an unrelated field changes.
    static string Format(double value) => value.ToString("0.####", CultureInfo.CurrentCulture);

    void Fill(CameraPose p)
    {
        static void Set(TextBox box, double value)
        {
            box.Tag = value;
            box.Text = Format(value);
        }
        filling = true;
        Set(Yaw, p.Yaw);
        Set(Pitch, p.Pitch);
        Set(Distance, p.Distance);
        Set(Side, p.X);
        Set(HeightField, p.Y);
        Set(Depth, p.Z);
        lens = p.Lens ?? Lens.Usual;
        LensField.Tag = lens;
        LensField.Text = p.Lens == null ? UsualText : Format(lens);
        Follow.SelectedIndex = p.Foot switch { "left" => 2, "right" => 3, _ => p.Follow ? 1 : 0 };
        filling = false;
        ShowTarget();
    }

    static readonly string UsualText = Lens.Usual.ToString("0", CultureInfo.CurrentCulture);

    static double Number(TextBox box)
    {
        if (box.Tag is double original && box.Text == Format(original)) return original;
        if (double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double value) && double.IsFinite(value)) return value;
        throw new FormatException($"Enter a number for {AutomationProperties.GetName(box)}.");
    }

    void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    CameraPose? Preview()
    {
        later.Stop();
        try
        {
            bool usual = LensField.Text.Trim() == UsualText;
            double through = usual ? Lens.Usual : Number(LensField);
            var pose = new CameraPose(Number(Yaw), Number(Pitch), Number(Distance),
                Number(Side), Number(HeightField), Number(Depth), Follow.SelectedIndex > 0, usual ? null : through,
                Follow.SelectedIndex switch { 2 => "left", 3 => "right", _ => null });
            pose.Validate();
            if (through != lens)        // as much as before, from further away or closer
            {
                pose = pose with { Distance = pose.Distance * Lens.Further(through) / Lens.Further(lens) };
                pose.Validate();
                lens = through;
                Distance.Tag = pose.Distance;
                Distance.Text = Format(pose.Distance);
            }
            preview(pose);
            ShowError("");
            return pose;
        }
        catch (Exception ex) { ShowError(ex.Message); return null; }
    }

    void RefreshViews(string? selected = null)
    {
        Views.ItemsSource = Presets.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (selected == null) Views.SelectedIndex = Presets.Count == 0 ? -1 : 0;
        else Views.SelectedItem = selected;
        Recall.IsEnabled = Remove.IsEnabled = Views.IsEnabled = Presets.Count != 0;
        UpdateSave();
    }

    void UpdateSave()
    {
        string name = ViewName.Text.Trim();
        Save.Content = Presets.ContainsKey(name) ? "Rep_lace" : "_Save";
        Save.IsEnabled = name.Length != 0;
    }

    void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSave(sender, e);
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        if (Preview() is not { } pose) return;
        string name = ViewName.Text.Trim();
        try { CameraPose.ValidateName(name); }
        catch (Exception ex) { ShowError(ex.Message); return; }
        Presets.Remove(name); // Also retain the user's chosen capitalisation on replacement.
        Presets[name] = pose;
        RefreshViews(name);
    }

    void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Views.SelectedItem is not string name) return;
        Presets.Remove(name);
        if (ViewName.Text.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) ViewName.Clear();
        RefreshViews();
    }

    void OnRecall(object sender, RoutedEventArgs e)
    {
        if (Views.SelectedItem is not string name) return;
        ViewName.Text = name;
        Fill(Presets[name]);
        Preview();
    }

    void OnReset(object sender, RoutedEventArgs e)
    {
        ViewName.Clear();
        Fill(initial);
        Preview();
    }

    void OnApply(object sender, RoutedEventArgs e)
    {
        if (Preview() != null) DialogResult = true;
    }
}
