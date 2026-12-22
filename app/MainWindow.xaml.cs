using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AetherFrame;

/// <summary>What the studio remembers between sessions.</summary>
public sealed class Saved
{
    /// <summary>The version that ran last. Version 1.0 didn't write it.</summary>
    public string Version { get; set; } = "";
    /// <summary>For the studio that opens again after an update, once.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    internal Resume? Resume { get; set; }
    public const Skin DefaultSkin = Skin.Smooth;
    public string Game { get; set; } = "";
    public string Look { get; set; } = "";
    /// <summary>The character as changed in the character editor and not saved, and the name she was given there.</summary>
    public string Edited { get; set; } = "";
    public string EditedName { get; set; } = "";
    public int EditedVoice { get; set; }
    public string Place { get; set; } = "";
    public double Hour { get; set; } = 17;
    public bool Rays { get; set; } = true;
    public bool Light { get; set; } = true;
    public bool PlaceShadows { get; set; } = true;
    public bool GroundShadows { get; set; }
    public bool SharpShadows { get; set; }
    public Skin Skin { get; set; } = DefaultSkin;
    public Hair Hair { get; set; } = Hair.Washed;
    public List<Outfit> Outfits { get; set; } = [];
    /// <summary>Library folders of outfits that were removed or replaced, deleted at the next start unless a design uses them: until then the engine may read them.</summary>
    public List<string> Discarded { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string, CameraPose> Cameras { get; set; } = [];
    public string DesignName { get; set; } = "";
    public bool GearWorn { get; set; }
    public List<Slot> Gear { get; set; } = [];
    public ObservableCollection<Design> Designs { get; set; } = [];

    public static string In(string root) => Path.Combine(root, "library", "studio.json");
    public static Saved Read(string root)
    {
        if (!File.Exists(In(root))) return new();
        Saved saved;
        try { saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(In(root))) ?? throw new JsonException("The file is empty."); }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The studio's settings are damaged:\n{In(root)}\n\n{e.Message}\n\nRename this file to start with new settings, then import your outfits again.", e);
        }
        foreach (var outfit in saved.Designs.SelectMany(d => d.Outfits).Concat(saved.Outfits)) outfit.Locate(Path.Combine(root, "library"));
        if (!Enum.IsDefined(saved.Skin)) saved.Skin = DefaultSkin;          // from a studio that has other choices
        if (!Enum.IsDefined(saved.Hair)) saved.Hair = new Saved().Hair;
        return saved;
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    /// <summary>Writes next to the old settings, then takes their place: a full disk or a power cut leaves the old ones.</summary>
    public void Write(string root)
    {
        string next = In(root) + ".new";
        using (var file = File.Create(next))
        {
            JsonSerializer.Serialize(file, this, Indented);
            file.Flush(true);
        }
        for (int tries = 20; ; tries--)
            try { File.Move(next, In(root), true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries == 0) throw new IOException($"The settings can't be saved in {In(root)}\n\n{e.Message}", e);
                Thread.Sleep(25);       // being read, by a virus scanner or a picture run
            }
    }

    /// <summary>A new version takes the place of one in the list. If it comes from the same package, also in the designs that have that one.</summary>
    public void Replace(Outfit listed, Outfit next)
    {
        foreach (var kept in Designs.SelectMany(d => d.Outfits).Where(o => o.FolderName == listed.FolderName && o.From(next.Source))) kept.Take(next);
        Discarded.Add(listed.FolderName);
    }

    /// <summary>
    /// Designs keep the files they have. Earlier versions of the studio deleted those of a design when its outfit had a new version:
    /// it then takes the listed one, if that came from the same package.
    /// </summary>
    public void Settle()
    {
        foreach (var kept in Designs.SelectMany(d => d.Outfits))
            if (Outfits.Find(o => !o.Missing && o.Name == kept.Name && o.From(kept.Source) && kept.GoneFrom(o)) is { } listed) kept.Take(listed);
    }

    /// <summary>Opens the outfits. Those that can't be stay in the settings, marked missing. Returns the ones the user hasn't been told about.</summary>
    public List<Outfit> Open(string library)
    {
        List<Outfit> lost = [];
        Outfits = [.. Outfits.Select(saved =>
        {
            if (saved.Restore(library) is { } outfit) return outfit;
            if (!saved.Missing) lost.Add(saved);
            saved.Missing = true;
            return saved;
        })];
        Settle();
        // Only what the studio itself put aside is deleted. A folder it doesn't know may be an outfit it failed to find.
        Discarded.RemoveAll(name =>
        {
            if (name == "" || !name.All(char.IsAsciiDigit) || Outfits.Any(o => o.FolderName == name)) return true;
            if (Designs.Any(d => d.Outfits.Any(o => o.FolderName == name))) return false;       // for as long as the design is there
            string folder = Path.Combine(library, name);
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }        // in use: next time
        });
        return lost;
    }
}

/// <summary>How she looks beyond what the studio always remembers.</summary>
/// <param name="Moment">Where her animation is paused, in seconds.</param>
/// <param name="Repaired">Lost files came back, and nothing else is new.</param>
sealed record Resume(string Pose, string Wet, int Materials, double Turn, double Speed, int Motion, double? Moment, int Weather, CameraPose? Camera, bool Repaired);

public partial class MainWindow : Window
{
    readonly string root = AppContext.BaseDirectory;
    readonly Saved saved;
    readonly Engine engine;
    readonly ObservableCollection<Outfit> outfits = [];
    readonly ObservableCollection<Appearance> looks;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) }, clock = new() { Interval = TimeSpan.FromMilliseconds(50) };
    bool ready, fillingWeather, paused, following, dressing;
    CharacterEditor? editor;
    Appearance? edited;         // the character as the editor has her, when she isn't one of the others
    bool showing;               // the editor is changing which character is chosen
    string pose = "pose clear", wet = "wet off";        // as set in the editor
    Slot? choosing;             // the part whose gear is being chosen
    WindowState before;         // full screen
    Resume? resume;             // for the first place and pose after an update, until they are there
    readonly bool ran;          // Setup writes settings too, but without a character. Those are of a new copy, which has no news

    public MainWindow(Saved settings, Updates? updates = null)
    {
        saved = settings;
        ran = saved.Look != "";
        this.updates = updates;
        looks = [.. Lists.Looks()];
        InitializeComponent();
        WindowPlace.Fit(this);
        Wardrobe.Library = Path.Combine(root, "library");
        string game = Directory.CreateDirectory(Path.Combine(Wardrobe.Library, "game")).FullName;
        foreach (string file in Directory.GetFiles(game)) File.Delete(file);       // what was worn last time
        var lost = saved.Open(Wardrobe.Library);
        foreach (var outfit in saved.Outfits.Where(o => !o.Missing)) outfits.Add(outfit);

        Outfits.ItemsSource = outfits;
        Shots.ItemsSource = Lists.Shots;
        Places.ItemsSource = Scenes.Places;
        Places.SelectedItem = Scenes.Restore(saved.Place);
        var motions = new ListCollectionView(Lists.Motions);
        motions.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Motion.Kind)));
        Motions.ItemsSource = motions;
        Motions.SelectedIndex = 0;
        string[] samples = ["Selected character", .. RacePreview.Labels];
        for (int i = 0; i < samples.Length; ++i)
        {
            var item = new MenuItem { Header = samples[i], Tag = i == 0 ? "" : RacePreview.Clans.Values.ElementAt(i - 1), IsChecked = i == 0 };
            item.Click += OnBodyPreview;
            BodyMenu.Items.Add(item);
        }
        Looks.ItemsSource = looks;
        Designs.ItemsSource = saved.Designs;
        foreach (var design in saved.Designs) LookOf(design);
        if (saved.Edited.Length == 52) looks.Insert(1, edited = new($"{saved.EditedName}, edited", Convert.FromHexString(saved.Edited), saved.EditedVoice));
        if (saved.Gear.Count == 0) saved.Gear = Design.Slots();
        (Designs.Text, Slots.ItemsSource, GearWorn.IsChecked) = (saved.DesignName, saved.Gear, saved.GearWorn);
        Looks.SelectedItem = looks.FirstOrDefault(l => l.Name == saved.Look) ?? Appearance.Default;
        Hour.Value = saved.Hour;
        (Rays.IsChecked, Light.IsChecked, PlaceShadows.IsChecked, GroundShadows.IsChecked, SharpShadows.IsChecked) = (saved.Rays, saved.Light, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows);
        (Skins.SelectedIndex, Hairs.SelectedIndex) = ((int)saved.Skin, (int)saved.Hair);
        if ((resume = saved.Resume) != null)
        {
            (pose, wet, Turn.Value, Speed.Value) = (resume.Pose, resume.Wet, resume.Turn, resume.Speed);
            if (resume.Materials >= 0 && resume.Materials < Materials.Items.Count) Materials.SelectedIndex = resume.Materials;
            if (Lists.Motions.FirstOrDefault(m => m.Id == resume.Motion) is { } played) Motions.SelectedItem = played;
        }
        OnHour(); OnSpeed();

        engine = new Engine(root);
        engine.Stopped += () => Dispatcher.BeginInvoke(() => Stop("The game engine stopped."));
        timer.Tick += (_, _) => Watch();
        foreach (var box in new[] { Designs, Looks, Skins, Hairs, Materials })       // a wheel turned over them scrolls the column, and changes nothing
            box.PreviewMouseWheel += (_, e) =>
            {
                if (box.IsDropDownOpen) return;
                e.Handled = true;
                Above.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
            };
        clock.Tick += (_, _) => Follow();
        // someone works in the character editor, answers a question, or uses another program. Of the picture, OnKey hears
        Line.Left = () => !engine.InFront || !IsWindowEnabled(new WindowInteropHelper(this).Handle) || Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsActive);
        ComponentDispatcher.ThreadFilterMessage += OnKey;
        Chooser.Closed += (_, _) => Keyboard.ClearFocus();      // the character gets her keys back
        Designs.DropDownClosed += (_, _) => Keyboard.ClearFocus();
        Loaded += (_, _) =>
        {
            FollowUpdates();
            Start();
            if (lost.Count > 0) TellLeftOut("your outfits", lost);
        };
    }

    // ---- engine -----------------------------------------------------------------

    int starts;                 // the last one counts. An earlier one that still waits for its engine gives up
    static readonly TimeSpan Long = TimeSpan.FromSeconds(90), Trusted = TimeSpan.FromMinutes(2);

    async void Start()
    {
        int mine = ++starts;
        engine.Close();         // one that hangs
        Message.Text = "Starting the game engine…";
        Busy.Visibility = Visibility.Visible;
        Restart.Visibility = GoBack.Visibility = Visibility.Collapsed;
        ShowArrival();
        try { engine.Start(); }
        catch (System.ComponentModel.Win32Exception ex) { Stop($"The game engine can't be started. A virus scanner may be holding it back.\n\n{ex.Message}"); return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Stop(ex.Message); return; }
        SayIfLong(mine);
        IntPtr window;
        while ((window = engine.Window) == 0) { await Task.Delay(30); if (mine != starts) return; }
        View.Show(window);
        while (!(await engine.Ask("status")).Contains("ready=1")) { if (mine != starts) return; await Task.Delay(300); }
        if (mine != starts) return;
        ready = true;
        Line.Broken = false;
        if (updates != null) TidyUpdates(mine);
        engine.Send(FormattableString.Invariant($"time {Hour.Value}"));
        engine.Send("view " + Lists.Shots[0].View);
        OnTurn(); OnPlace(); OnSkin();
        string? damaged = null;
        try { Dress(); }
        catch (Exception ex)        // a worn outfit that lost some of its files must not keep the studio from opening
        {
            damaged = ex.Message;
            WearOnly(null);
            Dress();
        }
        OnMotion(); OnSpeed();
        engine.Send(pose); engine.Send(wet);
        await Task.Delay(1500);
        if (mine != starts || !ready) return;
        View.Width = View.Height = double.NaN;
        Controls.IsEnabled = true;
        timer.Start(); clock.Start();
        if (damaged != null) MessageBox.Show(this, $"The outfits worn last time were taken off, because they can't be shown:\n\n{damaged}\n\nIf an outfit has lost files, import its package again.", "AetherFrame");
    }

    /// <summary>An engine that never shows her would otherwise leave everyone waiting.</summary>
    async void SayIfLong(int start)
    {
        await Task.Delay(Long);
        if (start != starts || ready || Busy.Visibility != Visibility.Visible) return;
        Message.Text = "This takes longer than usual. The first start after a new graphics driver can.";
        OfferWayOut(false);
    }

    // ---- updates ----------------------------------------------------------------

    readonly Updates? updates;
    UpdateFlow? flow;

    void FollowUpdates()
    {
        if (updates == null) return;
        Title = $"AetherFrame {updates.Current}";
        flow = new(updates) { Leaving = KeepHer, Leave = Close };
        string now = $"{updates.Current}";
        bool updated = saved.Version == "" ? ran : Version.TryParse(saved.Version, out var last) && last < updates.Current;
        Line.Follow(flow, updated ? $"Updated to {now}" : resume?.Repaired == true ? "The files are back" : "",
            updated ? WhatsNew.Between(WhatsNew.Here, Version.TryParse(saved.Version, out var was) ? was : new(1, 0), updates.Current) : []);
        if (!updated) saved.Version = now;
        _ = flow.Begin();
    }

    /// <summary>Greets who comes from an earlier version, in the empty place where the picture will be.</summary>
    void ShowArrival()
    {
        bool show = updates != null && starts == 1 && Line.News.Length > 0;
        Arrival.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || Arrival.Children.Count > 0) return;
        UpdateParts.Fill(Arrival, 22, UpdateParts.Title48($"Welcome to {updates!.Current}", "The update is done"), UpdateParts.News(Line.News));
    }

    /// <summary>This version works once it has shown her for a while. Until then, the files of the earlier one are kept.</summary>
    async void TidyUpdates(int start)
    {
        saved.Version = $"{updates!.Current}";
        _ = Task.Run(() => Updates.Tidy(root, false));
        await Task.Delay(Trusted);
        if (start == starts && ready) _ = Task.Run(() => Updates.Tidy(root));
    }

    /// <summary>For the version that opens next, so that she looks the same there.</summary>
    async Task KeepHer()
    {
        while (ComponentDispatcher.IsThreadModal) await Task.Delay(300);        // a comparison runs, or a dialog is open
        bool repaired = flow!.Repairs && !flow.GoingBack;
        if (resume != null)        // she was never shown here, so there is nothing newer to say
        {
            saved.Resume = resume with { Materials = Materials.SelectedIndex, Repaired = repaired };
            Save();
            return;
        }
        CameraPose? camera = null;
        if (ready)
            try { camera = CameraPose.Read(await engine.Ask("camera").WaitAsync(TimeSpan.FromSeconds(3))); }
            catch (Exception e) when (e is TimeoutException or InvalidDataException or ArgumentException or FormatException) { }       // then she is seen from the front
        saved.Resume = new(pose, wet, Materials.SelectedIndex, Turn.Value, Speed.Value, (Motions.SelectedItem as Motion)?.Id ?? 0,
            paused ? Frame.Value / 30 : null, (Weathers.SelectedItem as Weather)?.Id ?? 0, camera, repaired);
        Save();
    }

    async void OnGoBack(object sender, RoutedEventArgs e)
    {
        if (flow == null) return;
        GoBack.IsEnabled = Restart.IsEnabled = false;
        if (await flow.GoBack() is { } trouble) Message.Text = $"{trouble.Title}. {trouble.Text}";
        GoBack.IsEnabled = Restart.IsEnabled = true;
    }

    /// <summary>Starting again, and the version before this one if this one never worked here.</summary>
    /// <param name="broken">The engine stopped. Otherwise it only takes long.</param>
    void OfferWayOut(bool broken)
    {
        (Restart.Visibility, GoBack.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        if (updates?.Earlier() is not { } earlier) return;
        Line.Broken = broken;
        (GoBack.Content, GoBack.Visibility, Arrival.Visibility) = ($"Go back to {earlier.Version}", Visibility.Visible, Visibility.Collapsed);
        GoBack.SetResourceReference(StyleProperty, broken ? "AccentButtonStyle" : typeof(Button));
        Message.Text += $"\n\nIf version {updates.Current} doesn't work on your PC, you can go back to {earlier.Version}. Your outfits, designs and settings stay.";
    }

    void TellLeftOut(string from, List<Outfit> outfits) =>
        MessageBox.Show(this, Outfit.LeftOut(from, outfits) + "\n\nDrop a package on the window to bring its outfit back.", "AetherFrame");

    void Stop(string message)
    {
        ready = false;
        timer.Stop(); clock.Stop();
        PauseSweep();
        View.Width = View.Height = 1;
        Controls.IsEnabled = false;
        Message.Text = message;
        Busy.Visibility = Arrival.Visibility = Visibility.Collapsed;
        OfferWayOut(true);
    }

    /// <summary>Picks up rebuilt packages and files dropped on the picture.</summary>
    async void Watch()
    {
        while (Outfit.Rebuilt(outfits) is { } package) Import([package], true);
        string dropped = await engine.Ask("dropped");
        if (dropped != "" && !dropped.StartsWith("error")) Import(dropped.Split('|', StringSplitOptions.RemoveEmptyEntries));
    }

    void Send(string line) { if (ready) engine.Send(line); }

    MeshVisibility? meshView;

    Appearance? preview;

    void SetPreview(Appearance? body)
    {
        preview = body;
        CharacterLabel.Text = body == null ? "Character" : $"Character   ·   Previewing {body.Name}";
        foreach (MenuItem item in BodyMenu.Items) item.IsChecked = (string)item.Tag == (body?.Name ?? "");
    }

    void OnBodyPreview(object sender, RoutedEventArgs e)
    {
        string clan = (string)((MenuItem)sender).Tag;
        var previous = preview;
        try
        {
            SetPreview(clan == "" ? null : RacePreview.Samples([clan]).Single());
            Dress();
            if (previous == null && preview != null) Send("view " + RacePreview.FullView("0.25"));
        }
        catch (Exception ex)
        {
            SetPreview(previous);
            MessageBox.Show(this, ex.Message, "Body preview");
        }
    }

    void OnMeshes(object sender, RoutedEventArgs e)
    {
        if (!ready || Looks.SelectedItem is not Appearance look) return;
        try
        {
            var choice = meshView ?? new MeshVisibility();
            Wardrobe.Commands(outfits.Where(o => o.Worn).OrderBy(o => o.Since),
                GearWorn.IsChecked == true ? saved.Gear : [], (preview ?? look).Bytes, Display.Real, visibility: choice);
            var dialog = new MeshPicker(choice.Parts, choice.Hidden) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            choice.Hidden = dialog.Hidden;
            meshView = choice.Hidden.Count == 0 ? null : choice;
            Dress();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Mesh visibility"); }
    }

    void RenderOutfit(IEnumerable<Outfit> worn, Appearance look)
    {
        foreach (string line in Wardrobe.Commands(worn, GearWorn.IsChecked == true ? saved.Gear : [],
            (preview ?? look).Bytes, (Display)Materials.SelectedIndex, visibility: meshView))
            engine.Send(line);
    }

    void Dress()
    {
        if (dressing) return;
        var worn = outfits.Where(o => o.Worn).OrderBy(o => o.Since).ToList();
        foreach (var slot in saved.Gear) slot.Show(worn.FindLast(o => o.Covers(slot.Part))?.Name);
        if (ready && Looks.SelectedItem is Appearance look) RenderOutfit(worn, look);
        if (meshView?.Hidden.Count == 0) meshView = null;
        MeshButton.Header = meshView == null ? "Meshes" : $"Meshes ({meshView.Hidden.Count} hidden)";
        OnExtras();
        Save();
    }

    void Remember()
    {
        foreach (var outfit in outfits) outfit.Remember();
        saved.Outfits = [.. outfits, .. saved.Outfits.Where(o => o.Missing && !outfits.Any(x => x.Name == o.Name))];
        saved.Settle();
        saved.GearWorn = GearWorn.IsChecked == true;
    }

    void Save() { Remember(); saved.Write(root); }

    // ---- outfits ------------------------------------------------------------------

    void Import(IEnumerable<string> packages, bool reload = false)
    {
        foreach (string package in packages.Where(p => p.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)))
        {
            var outfit = Outfit.Import(package, Wardrobe.Library);
            foreach (var other in outfits.Where(o => o.From(package))) other.SourceTime = outfit.SourceTime;        // under another name too, or it would be imported again for them
            int old = outfits.ToList().FindIndex(o => o.Name == outfit.Name);
            if (!reload) WearOnly(null);
            if (old < 0)
            {
                if (saved.Outfits.Find(o => o.Missing && o.Name == outfit.Name) is { } missing) outfit.Follow(missing);
                outfit.Worn = true;
                outfits.Insert(0, outfit);
                continue;
            }
            outfit.Follow(outfits[old]);        // a new version keeps the choices made for the previous one
            if (!reload) outfit.Worn = true;
            saved.Replace(outfits[old], outfit);
            outfits[old] = outfit;
        }
        Dress();
    }

    static Outfit Of(object sender) => (Outfit)((FrameworkElement)sender).DataContext;

    void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Penumbra packages|*.pmp", Multiselect = true, Title = "Import outfits" };
        if (dialog.ShowDialog(this) == true) Import(dialog.FileNames);
    }

    void OnDrop(object sender, DragEventArgs e) { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Import(files); }

    void WearOnly(Outfit? one)
    {
        foreach (var outfit in outfits) outfit.Worn = outfit == one;
        GearWorn.IsChecked = false;
    }

    void OnWearOnly(object sender, RoutedEventArgs e) { WearOnly(Of(sender)); Dress(); }

    void OnExtras(object? sender = null, EventArgs? e = null)
    {
        if (sender != null) (saved.Rays, saved.Light, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows, saved.Hair) = (Rays.IsChecked == true, Light.IsChecked == true, PlaceShadows.IsChecked == true, GroundShadows.IsChecked == true, SharpShadows.IsChecked == true, (Hair)Hairs.SelectedIndex);
        bool real = Materials.SelectedIndex == 0;
        Send($"rays {(real ? (saved.Rays ? 1 : 0) + (saved.Light ? 2 : 0) + (saved.Light && saved.PlaceShadows ? 4 + (saved.GroundShadows ? 8 : 0) + (saved.SharpShadows ? 16 : 0) : 0) : 0)}");
        Send($"hair {(real ? (int)saved.Hair : 0)}");
    }

    void OnWorn(object sender, RoutedEventArgs e) => Dress();
    void OnChoice(object sender, EventArgs e) => Dress();
    void OnRemove(object sender, RoutedEventArgs e)
    {
        Remember();     // a design without files takes those of the listed version
        saved.Discarded.Add(Of(sender).FolderName);
        outfits.Remove(Of(sender));
        Dress();
    }

    // ---- game gear -------------------------------------------------------------------

    void OnGearOnly(object sender, RoutedEventArgs e)
    {
        WearOnly(null);
        GearWorn.IsChecked = true;
        Dress();
    }

    void OnChoose(object sender, RoutedEventArgs e)
    {
        choosing = (Slot)((FrameworkElement)sender).DataContext;
        Search.Text = "";
        OnSearch();
        Chooser.PlacementTarget = (UIElement)sender;
        Chooser.IsOpen = true;
        Search.Focus();
    }

    void OnSearch(object? sender = null, TextChangedEventArgs? e = null)
    {
        if (choosing == null) return;
        int part = Math.Min(choosing.Part, 8);      // rings fit both hands
        var found = Lists.Gear.Values.Where(g => g.Part == part && CultureInfo.CurrentCulture.CompareInfo.IndexOf(g.Name, Search.Text.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        var choices = found.OrderBy(g => g.Name).Prepend(Gear.Nothing).ToList();
        Choices.ItemsSource = choices;
        Choices.SelectedItem = choosing.Gear;
        Choices.ScrollIntoView(choices.Find(g => g == choosing.Gear) ?? Gear.Nothing);
    }

    void OnGear(object sender, SelectionChangedEventArgs e)
    {
        if (Choices.SelectedItem is not Gear gear || gear == choosing!.Gear) return;
        choosing.Item = gear.Id;
        Dress();
    }

    void OnChooserKey(object sender, KeyEventArgs e) { if (e.Key is Key.Enter or Key.Escape) Chooser.IsOpen = false; }

    // ---- designs ----------------------------------------------------------------------

    Appearance LookOf(Design design)
    {
        byte[] look = Convert.FromHexString(design.Look);
        if (looks.FirstOrDefault(l => l.Bytes.SequenceEqual(look)) is { } known) return known;
        looks.Add(new(design.Name, look));
        return looks[^1];
    }

    void Wear(Design chosen)
    {
        var design = chosen.Copy();
        dressing = true;
        WearOnly(null);
        Slots.ItemsSource = saved.Gear = design.Gear;
        GearWorn.IsChecked = design.Gear.Any(s => s.Item > 0);
        List<Outfit> lost = [];
        foreach (var kept in design.Outfits)
            if (outfits.FirstOrDefault(o => o.Name == kept.Name) is { } outfit) outfit.Follow(kept);
            else if (kept.Restore(Wardrobe.Library) is { } restored)
            {
                restored.PassOver();
                outfits.Add(restored);
            }
            else lost.Add(kept);
        Looks.SelectedItem = LookOf(design);
        dressing = false;
        Dress();
        Dispatcher.BeginInvoke(() =>        // once the list has shown its own choice
        {
            ShowDesign(chosen.Name);
            if (lost.Count > 0) TellLeftOut($"the design {chosen.Name}", lost);
        });
    }

    void OnDesign(object sender, SelectionChangedEventArgs e)
    {
        if (Designs.SelectedItem is Design design) Wear(design);
    }

    /// <summary>The name stays, but nothing is selected: choosing the design again then undoes what was changed.</summary>
    void ShowDesign(string name)
    {
        Designs.SelectedItem = null;
        Designs.Text = saved.DesignName = name;
    }

    void OnSaveDesign(object sender, RoutedEventArgs e)
    {
        string name = Designs.Text.Trim();
        if (name == "" || Looks.SelectedItem is not Appearance look) return;
        var design = new Design
        {
            Name = name, Look = Convert.ToHexString(look.Bytes), Outfits = [.. outfits.Where(o => o.Worn)],
            Gear = GearWorn.IsChecked == true ? saved.Gear : Design.Slots(),
        }.Copy();
        int old = saved.Designs.ToList().FindIndex(d => d.Name == name);
        if (old < 0) saved.Designs.Add(design); else saved.Designs[old] = design;
        ShowDesign(name);
        Save();
    }

    void OnRemoveDesign(object sender, RoutedEventArgs e)
    {
        string name = Designs.Text.Trim();
        if (saved.Designs.FirstOrDefault(d => d.Name == name) is { } design) saved.Designs.Remove(design);
        ShowDesign(name);       // saving brings it back
        Save();
    }

    // ---- keyboard ---------------------------------------------------------------------

    static readonly int[] Keys = ['Z', 'Q', 'S', 'D', 'A', 'E', ' ', 0x6F];      // the last is / on the number pad

    /// <summary>Gives the character her keys, whatever was clicked last.</summary>
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool IsWindowEnabled(IntPtr window);

    void OnKey(ref MSG message, ref bool handled)
    {
        if (message.message == ViewHost.Used && message.hwnd == View.Handle) { Line.ClosePanel(); handled = true; return; }
        if (message.message != 0x100) return;
        if (message.hwnd != View.Handle && (!IsActive || Keyboard.FocusedElement is ComboBoxItem or ListBoxItem or TextBox)) return;       // in a list or a text, and not from the picture
        int key = (int)message.wParam;
        if (Line.PanelIsOpen && key == 0x1B) { Line.ClosePanel(); handled = true; return; }
        if (Line.PanelIsOpen && message.hwnd != View.Handle) return;        // Space and Enter are for its buttons
        if (handled = Keys.Contains(key)) View.Press(key);
        else if (key == 0x1B && WindowStyle == WindowStyle.None) ShowFull(false);
        else if (key == 'L' && (message.lParam & 0x40000000) == 0)      // not a repeat
        {
            Light.IsChecked = !Light.IsChecked;
            OnExtras(Light);
        }
    }

    void OnFullScreen(object sender, RoutedEventArgs e) => ShowFull(true);

    void ShowFull(bool on)
    {
        Line.ClosePanel();
        if (on) before = WindowState;
        Side.Visibility = Controls.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        WindowState = WindowState.Normal;       // a window that is already maximised would leave room for the taskbar
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = on ? WindowState.Maximized : before;
    }

    // ---- scene ----------------------------------------------------------------------

    void OnLook(object sender, SelectionChangedEventArgs e)
    {
        if (Looks.SelectedItem is not Appearance look) return;
        SetPreview(null);
        saved.Look = look.Name;
        if (showing) return;
        Dress();
        editor?.ShowLook(look.Bytes, look == edited ? saved.EditedName : look.Name, look.Voice);
    }

    // ---- character editor -------------------------------------------------------------------

    void OnEditor(object sender, RoutedEventArgs e)
    {
        if (preview != null) { SetPreview(null); Dress(); }
        if (editor != null) { editor.Activate(); return; }
        var look = Looks.SelectedItem as Appearance ?? Appearance.Default;
        editor = new CharacterEditor(this, look.Bytes, look == edited ? saved.EditedName : look.Name, look.Voice, pose, wet);
        editor.Closed += (_, _) => editor = null;
        editor.Show();
    }

    /// <summary>
    /// Shows her as the character editor has her. She stays in the Character list as edited, unless she is one of the others.
    /// Anew: her haircut or her clan changed, which needs other files and drawing her anew. Kept: she has just been saved.
    /// </summary>
    internal void ShowEdited(byte[] look, string name, int voice, bool anew, bool kept = false)
    {
        if (preview != null) { SetPreview(null); anew = true; }
        if (name == "") name = "Character";
        // A character whose voice isn't known has the voice the editor gives her then: her clan's first
        int unknown = CharaMake.Voices(look[4] == CharaMake.Keepers ? CharaMake.Keepers : CharaMake.Seekers)[0];
        var known = looks.FirstOrDefault(l => l != edited && l.Bytes.SequenceEqual(look) && (!kept || l.Name == name) && (l.Voice == voice || l.Voice == 0 && !kept && voice == unknown));
        if (known == null && kept) looks.Insert(1, known = new(name, [.. look], voice));
        showing = true;
        if (known != null)
        {
            Looks.SelectedItem = known;
            if (edited != null) looks.Remove(edited);
            edited = null;
            saved.Edited = saved.EditedName = "";
            saved.EditedVoice = 0;
        }
        else
        {
            var shown = new Appearance($"{name}, edited", [.. look], voice);
            int at = edited == null ? -1 : looks.IndexOf(edited);
            if (at >= 0) looks[at] = shown; else looks.Insert(1, shown);
            Looks.SelectedItem = edited = shown;
            (saved.Edited, saved.EditedName, saved.EditedVoice) = (Convert.ToHexString(look), name, voice);
        }
        showing = false;
        if (anew) Dress();
        else { Send("look " + Convert.ToHexString(look)); Save(); }
    }

    internal void SetPose(string line) => Send(pose = line);
    internal void SetWet(string line) => Send(wet = line);

    void OnSkin(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        saved.Skin = (Skin)Skins.SelectedIndex;
        Send($"skin {Skins.SelectedIndex}");
    }

    async void OnPlace(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        if (!ready) return;
        if (sender != null) resume = saved.Resume = null;       // another place, so not that view
        await LoadPlace((Scene)Places.SelectedItem);
    }

    async Task LoadPlace(Scene place)
    {
        if (place.Name != "Stripes") PauseSweep();
        saved.Place = place.Name;
        var last = resume;
        int mine = starts;
        await engine.Ask("scene " + place.Place);
        if (last?.Camera is { } camera) engine.Send(camera.Command());
        string status;
        do { await Task.Delay(300); status = await engine.Ask("status"); } while (status.Contains("loading=1"));
        if (mine != starts || place != (Scene)Places.SelectedItem) return;
        fillingWeather = true;
        Weathers.ItemsSource = status[(status.IndexOf("weathers=") + 9)..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(w => Lists.WeatherOf(int.Parse(w))).ToList();
        fillingWeather = false;
        Weathers.SelectedIndex = last == null ? 0 : Math.Max(0, Weathers.Items.Cast<Weather>().ToList().FindIndex(w => w.Id == last.Weather));
        if (last?.Moment is { } moment)
        {
            ShowPaused(true);
            Send(FormattableString.Invariant($"moment {moment} 80"));        // hair and cloth get time to follow
        }
        if (last == null || flow?.Now == UpdateFlow.Step.Restarting) return;
        resume = saved.Resume = null;       // not before: an engine that stops meanwhile can be started again
        Save();
    }

    void OnWeather(object sender, SelectionChangedEventArgs e)
    {
        if (!fillingWeather && Weathers.SelectedItem is Weather weather) Send($"weather {weather.Id}");
    }

    void OnHour(object? sender = null, RoutedPropertyChangedEventArgs<double>? e = null)
    {
        saved.Hour = Hour.Value;
        HourLabel.Text = $"Time of day  {(int)Hour.Value % 24}:{(int)(Hour.Value % 1 * 60):00}";
        Send(FormattableString.Invariant($"time {Hour.Value}"));
    }

    readonly System.Diagnostics.Stopwatch rotation = new();
    int degreesPerSecond = 30;
    bool advancing;

    void PauseSweep()
    {
        rotation.Reset();
        Sweep.Content = "Sweep";
    }

    async void OnSweep(object sender, RoutedEventArgs e)
    {
        if (!ready || !Sweep.IsEnabled) return;
        int speed = sender is MenuItem { Tag: string rate } ? int.Parse(rate) :
            rotation.IsRunning ? 0 : degreesPerSecond;
        if (speed == 0) { PauseSweep(); return; }
        degreesPerSecond = speed;
        if (rotation.IsRunning) return;
        Sweep.IsEnabled = false;
        try
        {
            ShowPaused(true);
            Send("pause 1");
            if (Places.SelectedItem is not Scene { Name: "Stripes" })
            {
                var camera = CameraPose.Read(await engine.Ask("camera").WaitAsync(TimeSpan.FromSeconds(10)));
                Places.SelectedItem = Scenes.Places.First(s => s.Name == "Stripes");
                Send(camera.Command());
            }
            Sweep.Content = "Hold";
            rotation.Restart();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Reflection stripes"); }
        finally { Sweep.IsEnabled = true; }
    }

    // Only one turn may be outstanding. Slow scenes should never build up a queue of rotations.
    async Task AdvanceSweep()
    {
        if (advancing || !rotation.IsRunning) return;
        double delta = rotation.Elapsed.TotalSeconds;
        rotation.Restart();
        advancing = true;
        try
        {
            Turn.Value = (Turn.Value + degreesPerSecond * Math.Min(delta, .15)) % 360;
            await engine.Ask(FormattableString.Invariant($"turn {Turn.Value * Math.PI / 180:R}")).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException) { PauseSweep(); }
        finally { advancing = false; }
    }

    void OnTurn(object? sender = null, RoutedPropertyChangedEventArgs<double>? e = null)
    {
        TurnLabel.Text = $"Light direction  {Turn.Value:0}°";
        if (advancing && rotation.IsRunning) return;
        Send(FormattableString.Invariant($"turn {Turn.Value * Math.PI / 180}"));
    }

    void OnMotion(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        if (following || Motions.SelectedItem is not Motion motion) return;
        Send($"play {motion.Id}");
        ShowPaused(false);
    }

    void OnSpeed(object? sender = null, RoutedPropertyChangedEventArgs<double>? e = null)
    {
        if (SpeedLabel == null) return;
        SpeedLabel.Text = $"Speed  {Speed.Value:0%}";
        Send(FormattableString.Invariant($"speed {Speed.Value}"));
    }

    /// <summary>Moves the timeline with the animation, and shows which one it is when the keys change it.</summary>
    async void Follow()
    {
        if (rotation.IsRunning) await AdvanceSweep();
        string reply = await engine.Ask("moment");
        if (!clock.IsEnabled || reply == "0 0 0" || reply.StartsWith("error")) return;
        MotionSample now;
        try { now = MotionSample.Parse(reply); }
        catch (InvalidDataException) { return; }
        following = true;
        Frame.Maximum = now.Count - 1;
        if (!paused || !Frame.IsMouseCaptureWithin) Frame.Value = now.Frame;
        FrameLabel.Text = $"Frame {Frame.Value:0} of {Frame.Maximum:0}";
        int playing = now.Motion;
        if (Lists.Motions.FirstOrDefault(m => m.Id == playing) is { } motion) Motions.SelectedItem = motion;
        following = false;
    }

    void ShowPaused(bool on)
    {
        if (!on) PauseSweep();
        paused = on;
        Pause.Content = on ? "\uE768" : "\uE769";
        Pause.ToolTip = on ? "Play" : "Pause";
    }

    void OnPause(object sender, RoutedEventArgs e)
    {
        ShowPaused(!paused);
        Send(paused ? "pause 1" : "pause 0");
    }

    void OnStep(object sender, RoutedEventArgs e)
    {
        double frames = Frame.Maximum + 1, next = Math.Round(Frame.Value) + (sender == Next ? 1 : -1);
        Frame.Value = (next + frames) % frames;
    }

    void OnFrame(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (following) return;
        ShowPaused(true);
        Send(FormattableString.Invariant($"moment {Frame.Value / 30}"));
    }

    void OnInspectMenu(object sender, RoutedEventArgs e)
    {
        Inspect.ContextMenu.PlacementTarget = Inspect;
        Inspect.ContextMenu.IsOpen = true;
    }

    async void OnCamera(object sender, RoutedEventArgs e)
    {
        PauseSweep();
        if (!ready || !Inspect.IsEnabled) return;
        Inspect.IsEnabled = false;
        try
        {
            var current = CameraPose.Read(await engine.Ask("camera").WaitAsync(TimeSpan.FromSeconds(10)));
            var dialog = new CameraEditor(current, saved.Cameras, pose => Send(pose.Command())) { Owner = this };
            if (dialog.ShowDialog() != true) Send(current.Command());
            else { saved.Cameras = dialog.Presets; Save(); }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Inspection camera"); }
        finally { Inspect.IsEnabled = true; }
    }

    async void OnLayers(object sender, RoutedEventArgs e)
    {
        PauseSweep();
        if (!ready || !Inspect.IsEnabled) return;
        timer.Stop();
        clock.Stop();
        Inspect.IsEnabled = false;
        ShowPaused(true);
        var temp = Directory.CreateTempSubdirectory("AetherFrame-Layers-");
        try
        {
            async Task<string> Ask(string command)
            {
                string result = await engine.Ask(command).WaitAsync(TimeSpan.FromSeconds(120));
                return result.StartsWith("error") ? throw new IOException(result) : result;
            }
            await Ask("pause 1");
            var now = MotionSample.Parse(await Ask("moment"));
            string title = Lists.Motions.FirstOrDefault(m => m.Id == now.Motion)?.Name ?? $"Animation {now.Motion}";
            var mesh = InspectionMeshes(true);
            var islands = mesh.Parts.Where(p => p.Region.Length == 0 && !mesh.Hidden.Contains(p.Id)).ToList();
            var frames = new List<LayerShot>();
            async Task Measure(string a, string b, int first, int last, Action<LayerDialog.Row> show, CancellationToken stop)
            {
                frames.Clear();
                var parts = LayerCheck.Select(islands, [a, b]);
                string path = Path.Combine(temp.FullName, "pose.bmp");
                for (int i = first; i <= last; ++i)
                {
                    stop.ThrowIfCancellationRequested();
                    await Ask(MotionSample.Seek(i, i == first));
                    await Ask("trace " + path);
                    var sample = MotionSample.Parse(await Ask("moment"));
                    sample.Verify(now.Motion, i);
                    var shot = LayerShot.Capture(path, mesh, parts, temp.FullName, $"layers-{i:D4}", title, sample);
                    frames.Add(shot);
                    show(new(i, shot.Gap.DistanceMm, shot.Gap.ContactPairs, Path.Combine(temp.FullName, shot.Picture), shot.Gap.Complete));
                }
            }

            void SaveFrames(string parent)
            {
                string folder = Path.Combine(parent, $"layers-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                Directory.CreateDirectory(folder);
                foreach (var entry in frames)
                    foreach (string file in new[] { entry.Picture, entry.Original })
                        File.Copy(Path.Combine(temp.FullName, file), Path.Combine(folder, file));
                LayerShot.Report(folder, frames);
            }

            try { new LayerDialog(islands, now, title, Measure, SaveFrames) { Owner = this }.ShowDialog(); }
            finally { Send(MotionSample.Seek(now.Frame, true)); }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Garment separation"); }
        finally
        {
            Inspect.IsEnabled = true;
            if (ready) { clock.Start(); timer.Start(); }
            try { temp.Delete(true); } catch (IOException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        }
    }

    async void OnRegression(object sender, RoutedEventArgs e)
    {
        PauseSweep();
        if (!ready || !Inspect.IsEnabled || Looks.SelectedItem is not Appearance look) return;
        timer.Stop();
        clock.Stop();
        Inspect.IsEnabled = false;
        try
        {
            async Task<string> Run(RegressionDialog.Request request, Action<string> progress, CancellationToken stop)
            {
                var suite = RegressionSuite.Parse(request.Plan);
                var character = (preview ?? look).Bytes.ToArray();
                var temp = Directory.CreateTempSubdirectory("AetherFrame-Compare-");
                try
                {
                    RegressionRun.Version Load(string side, string package, string[] options)
                    {
                        var outfit = Outfit.Import(package, Path.Combine(temp.FullName, side));
                        Pictures.SelectOptions([outfit], options);
                        return new([outfit], []);
                    }
                    var before = Load("before", request.Baseline, request.BeforeOptions);
                    var after = Load("after", request.Candidate, request.AfterOptions);
                    var restore = Wardrobe.Commands(outfits.Where(o => o.Worn).OrderBy(o => o.Since),
                        GearWorn.IsChecked == true ? saved.Gear : [], character, (Display)Materials.SelectedIndex, visibility: meshView);
                    var camera = CameraPose.Read(await engine.Ask("camera").WaitAsync(TimeSpan.FromSeconds(10)));
                    await engine.Ask("pause 1").WaitAsync(TimeSpan.FromSeconds(10));
                    try
                    {
                        var now = MotionSample.Parse(await engine.Ask("moment").WaitAsync(TimeSpan.FromSeconds(10)));
                        try
                        {
                            return await RegressionRun.Run(suite, request.Repeat, request.Folder, before, after, character,
                                [], false, null, false, saved.Cameras, engine.Ask, progress, stop);
                        }
                        finally
                        {
                            foreach (string command in restore) Send(command);
                            Send(pose);
                            Send($"play {now.Motion}");
                            Send(MotionSample.Seek(now.Frame, true));
                            await engine.Ask(camera.Command()).WaitAsync(TimeSpan.FromSeconds(30));
                        }
                    }
                    finally { Send(paused ? "pause 1" : "pause 0"); }
                }
                finally { temp.Delete(true); }
            }
            new RegressionDialog(RegressionSuite.Example, Run) { Owner = this }.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Package comparison"); }
        finally
        {
            Inspect.IsEnabled = true;
            if (ready) { clock.Start(); timer.Start(); }
        }
    }

    async void OnMotionScan(object sender, RoutedEventArgs e)
    {
        PauseSweep();
        if (!ready || !Inspect.IsEnabled) return;
        timer.Stop();
        clock.Stop();
        Inspect.IsEnabled = false;
        ShowPaused(true);
        try
        {
            await engine.Ask("pause 1").WaitAsync(TimeSpan.FromSeconds(10));
            var now = MotionSample.Parse(await engine.Ask("moment").WaitAsync(TimeSpan.FromSeconds(10)));
            string title = Lists.Motions.FirstOrDefault(m => m.Id == now.Motion)?.Name ?? $"Animation {now.Motion}";
            new MotionViewer(engine.Ask, now, title, () => InspectionMeshes(true).Sources!) { Owner = this }.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Motion inspection"); }
        finally
        {
            Inspect.IsEnabled = true;
            if (ready) { clock.Start(); timer.Start(); }
        }
    }

    MeshVisibility InspectionMeshes(bool trace)
    {
        if (Looks.SelectedItem is not Appearance look) throw new InvalidOperationException("Choose a character to inspect.");
        var choice = meshView ?? new MeshVisibility();
        choice.TraceSources = trace;
        try
        {
            Wardrobe.Commands(outfits.Where(o => o.Worn).OrderBy(o => o.Since),
                GearWorn.IsChecked == true ? saved.Gear : [], (preview ?? look).Bytes, Display.Real, visibility: choice);
            return choice;
        }
        finally { choice.TraceSources = false; }
    }

    async void OnInspect(object sender, RoutedEventArgs e)
    {
        PauseSweep();
        if (!ready || !Inspect.IsEnabled) return;
        Inspect.IsEnabled = false;
        Inspect.Content = "Measuring…";
        ShowPaused(true);
        Send("pause 1");
        string path = Path.Combine(Path.GetTempPath(), $"AetherFrame-{Guid.NewGuid():N}.bmp");
        try
        {
            bool regions = sender is MenuItem { Tag: "Sections" };
            var choice = InspectionMeshes(!regions);
            var sections = regions ? choice.Sections : null;
            string reply = await engine.Ask((regions ? "sections " : "trace ") + path).WaitAsync(TimeSpan.FromSeconds(120));
            if (reply.StartsWith("error")) throw new IOException(reply);
            var view = new FitViewer(new FitOverlay(path, sender is MenuItem { Tag: "Clearance" }, sections, regions ? null : (choice.Sections, choice.Sources)), choice.Sources, path + ".fit") { Owner = this };
            view.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Fit inspection"); }
        finally
        {
            Inspect.IsEnabled = true;
            Inspect.Content = "Inspect  ▾";
            File.Delete(path);
            File.Delete(path + ".fit");
        }
    }

    void OnShot(object sender, RoutedEventArgs e)
    {
        var shot = (Shot)((Button)sender).DataContext;
        string view = preview != null && shot.Name is "Full" or "Back"
            ? RacePreview.FullView(shot.View.Split(' ')[0]) : shot.View;
        Send("view " + view);
    }
    void OnRestart(object sender, RoutedEventArgs e) => Start();

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        saved.Resume = flow?.Now == UpdateFlow.Step.Restarting ? saved.Resume : null;
        try { Save(); } finally { engine.Close(); }
    }
}
