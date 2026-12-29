using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using MenuBase = System.Windows.Controls.Primitives.MenuBase;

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
    public string LookBytes { get; set; } = "";
    /// <summary>The character as changed in the character editor and not saved, and the name she was given there.</summary>
    public string Edited { get; set; } = "";
    public string EditedName { get; set; } = "";
    public int EditedVoice { get; set; }
    public string Place { get; set; } = "";
    /// <summary>The time of day chosen last in a place that has several. The others go by the hour.</summary>
    public string Time { get; set; } = "";
    public double Hour { get; set; } = 17;
    public bool Rays { get; set; } = true;
    public bool Light { get; set; } = true;
    public bool PlaceShadows { get; set; } = true;
    public bool GroundShadows { get; set; }
    public bool SharpShadows { get; set; }
    /// <summary>A place made for pictures is seen through a lens.</summary>
    public bool Lens { get; set; } = true;
    public Skin Skin { get; set; } = DefaultSkin;
    public Hair Hair { get; set; } = Hair.Washed;
    public List<Outfit> Outfits { get; set; } = [];
    /// <summary>Library folders of outfits that were removed or replaced, deleted at the next start unless a design uses them: until then the engine may read them.</summary>
    public List<string> Discarded { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string, CameraPose> Cameras { get; set; } = [];
    public string DesignName { get; set; } = "";
    /// <summary>Something was changed since that look was put on.</summary>
    public bool DesignChanged { get; set; }
    public bool GearWorn { get; set; }
    public List<Slot> Gear { get; set; } = [];
    public ObservableCollection<Design> Designs { get; set; } = [];
    /// <summary>The section of the panel that was open last, and whether the panel was folded.</summary>
    public int Tab { get; set; }
    public bool Folded { get; set; }
    /// <summary>The hint about the mouse and the keys was read.</summary>
    public bool KnowsKeys { get; set; }
    /// <summary>The shape of the picture, and how many times larger than on the screen it is saved.</summary>
    public PictureShape Shape { get; set; }
    public int Times { get; set; } = 1;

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
        if (!Enum.IsDefined(saved.Shape)) saved.Shape = PictureShape.Window;
        saved.Times = Math.Clamp(saved.Times, 1, 3);
        return saved;
    }

    /// <summary>The character that was shown last. One that came from a saved look is there under another name once that is renamed, and nowhere once it is deleted.</summary>
    public Appearance Shown(IEnumerable<Appearance> looks)
    {
        if (looks.Where(l => l.Name == Look).MaxBy(l => Convert.ToHexString(l.Bytes) == LookBytes) is { } named) return named;      // two can have the same name
        string bytes = LookBytes != "" ? LookBytes : Designs.FirstOrDefault(d => d.Name == DesignName)?.Look ?? "";     // earlier versions didn't write them
        if (Look == "" || bytes.Length != 52) return Appearance.Default;
        return looks.FirstOrDefault(l => Convert.ToHexString(l.Bytes) == bytes) ?? new(Look, Convert.FromHexString(bytes));
    }

    /// <summary>The place that was shown last, at its time of day. Up to 1.10 the Lake had no times, and other sides: from there one comes to its best side.</summary>
    public Scene LastPlace()
    {
        var place = Scenes.Restore(Place, Time);
        if (Time != "" || place.Set is not { } set || place.Times.Length == 0) return place;
        Time = place.Time;
        Resume = Resume == null ? null : Resume with { Turn = set.Behind[0].Turn };
        return place;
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

/// <summary>As the window, 4 to 5, 1 to 1, or 16 to 9.</summary>
public enum PictureShape { Window, Portrait, Square, Wide }

/// <summary>How she looks beyond what the studio always remembers.</summary>
/// <param name="Moment">Where her animation is paused, in seconds.</param>
/// <param name="Repaired">Lost files came back, and nothing else is new.</param>
sealed record Resume(string Pose, string Wet, int Materials, double Turn, double Speed, int Motion, double? Moment, int Weather, CameraPose? Camera, bool Repaired);

/// <summary>
/// The studio. This part has the engine, what she wears, who she is, where she is and how she moves. MainWindow.Views.cs has the bars
/// around the picture, and MainWindow.Check.cs has the section Check fit.
/// </summary>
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
    string pose = "pose clear", wet = "wet off";
    Display display = Display.Real;
    double speed = 1;
    Scene place;
    Slot? choosing;             // the part whose gear is being chosen
    Resume? resume;             // for the first place and pose after a start, until they are there
    readonly bool ran;          // Setup writes settings too, but without a character. Those are of a new copy, which has no news

    public MainWindow(Saved settings, Updates? updates = null)
    {
        saved = settings;
        ran = saved.Look != "";
        bool altered = saved.DesignChanged;
        this.updates = updates;
        looks = [.. Lists.Looks()];
        InitializeComponent();
        WindowPlace.Fit(this);
        over = new(this, Stage);
        Wardrobe.Library = Path.Combine(root, "library");
        string game = Directory.CreateDirectory(Path.Combine(Wardrobe.Library, "game")).FullName;
        foreach (string file in Directory.GetFiles(game)) File.Delete(file);       // what was worn last time
        var lost = saved.Open(Wardrobe.Library);
        foreach (var outfit in saved.Outfits.Where(o => !o.Missing).OrderBy(o => !o.Worn)) outfits.Add(outfit);

        Outfits.ItemsSource = outfits;
        CollectionViewSource.GetDefaultView(outfits).Filter = o => Matches(((Outfit)o).Name, Find.Text);
        outfits.CollectionChanged += (_, _) => ShowWardrobe();
        place = home = saved.LastPlace();
        var motions = new ListCollectionView(Lists.Motions);
        motions.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Motion.Kind)));
        Motions.ItemsSource = motions;
        Motions.SelectedIndex = 0;
        Bodies.ItemsSource = new[] { "The character's own" }.Concat(RacePreview.Labels).ToList();
        showing = true; Bodies.SelectedIndex = 0; showing = false;      // no choice of someone: it would save the settings before they are all in place
        Looks.ItemsSource = looks;
        Designs.ItemsSource = saved.Designs;
        foreach (var design in saved.Designs) LookOf(design);
        if (saved.Edited.Length == 52) looks.Insert(1, edited = new($"{saved.EditedName}, edited", Convert.FromHexString(saved.Edited), saved.EditedVoice));
        if (saved.Gear.Count == 0) saved.Gear = Design.Slots();
        (Slots.ItemsSource, GearWorn.IsChecked) = (saved.Gear, saved.GearWorn);

        FillPicks();
        if ((resume = saved.Resume) != null)
        {
            (pose, wet, Turn.Value, speed) = (resume.Pose, resume.Wet, resume.Turn, resume.Speed);
            if (resume.Materials is >= 0 and <= (int)Display.Mirror) display = (Display)resume.Materials;
            if (Lists.Motions.FirstOrDefault(m => m.Id == resume.Motion) is { } played) Motions.SelectedItem = played;
        }
        Speed.SelectedItem = Speeds.MinBy(s => Math.Abs(s.Rate - speed));
        var last = saved.Shown(looks);
        if (!looks.Contains(last)) looks.Add(last);
        Looks.SelectedItem = last;
        Hour.Value = saved.Hour;
        (Rays.IsChecked, PlaceShadows.IsChecked, GroundShadows.IsChecked, SharpShadows.IsChecked, ThroughLens.IsChecked) = (saved.Rays, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows, saved.Lens);

        engine = new Engine(root);
        engine.Stopped += () => Dispatcher.BeginInvoke(() => Stop("The game engine stopped."));
        timer.Tick += (_, _) => Watch();
        clock.Tick += (_, _) => Follow();
        // someone works in the character editor, answers a question, or uses another program. Of the picture, OnKey hears
        Line.Left = () => !engine.InFront || !IsWindowEnabled(new WindowInteropHelper(this).Handle) || Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsActive);
        ComponentDispatcher.ThreadFilterMessage += OnKey;
        StartViews();
        OnHour(); OnTurn(); ShowPlace();
        worn = altered ? "?" : "";
        ShowWardrobe(); ShowState();
        sky = resume?.Weather ?? 0;
        StartHistory();
        Loaded += (_, _) =>
        {
            _ = Task.Run(FitCheck.TidyUp);
            FollowUpdates();
            Start();
            if (lost.Count > 0) TellLeftOut("your outfits", lost);
        };
    }

    /// <summary>The choices that are all in sight.</summary>
    void FillPicks()
    {
        Skins.Fill([new((int)Skin.Smooth, "Smooth", "The finest lines, and no shine under the eyes"), new((int)Skin.Natural, "Natural", "Softer pores, with darker creases in the lips"),
            new((int)Skin.Matte, "Matte", "Drier skin, with glossy creased lips"), new((int)Skin.Glowing, "Glowing", "Fine lines and pores, with a moist shine"), new((int)Skin.Game, "Game", "As in the game")]);
        Skins.Value = (int)saved.Skin;
        Skins.Picked += value => { saved.Skin = (Skin)value; SendSkin(); Save(); };

        Hairs.Fill([new((int)Hair.Washed, "Washed", "Every hair, loose and fluffy as when just washed, with a softer shine"), new((int)Hair.WashedShiny, "Washed, shiny", "As Washed, with the shine of Natural"),
            new((int)Hair.WashedMatte, "Washed, matte", "As Washed, with the softest shine, as dry hair"), new((int)Hair.Natural, "Natural", "Every hair, with the soft shine of real hair"),
            new((int)Hair.Glossy, "Glossy", "Every hair, with a stronger shine"), new((int)Hair.Game, "Game", "Painted strips, as in the game")]);
        Hairs.Value = (int)saved.Hair;
        Hairs.Picked += value => { saved.Hair = (Hair)value; SendExtras(); Save(); };

        string[] few = ["Standing", "Left knee up", "Arms up", "Twist", "Head tilted"];
        PosePicks.Fill(few.Select(n => Array.FindIndex(Poses.All, p => p.Name == n)).Select(i => new Pick(i, PoseName(Poses.All[i]), Poses.All[i].Hint)), "More poses…", OnMorePoses);
        PosePicks.Picked += value => { if (value >= 0) TakePose(Poses.All[value]); };

        WetPicks.Fill(Wetness.All.Select((w, i) => new Pick(i, w.Name, w.Hint)), "By hand…", () => OpenEditor("Wet"));
        WetPicks.Picked += value => { if (value >= 0) TakeWet(Wetness.All[value]); };

        Materials.Fill([new((int)Display.Real, "Real", "As in the game"), new((int)Display.Parts, "Part colours", "A colour for each piece: shows which one pokes through"),
            new((int)Display.Grey, "Plain grey", "No textures: a mark that stays is in the shape"), new((int)Display.Mirror, "Mirror", "Shows what is around the character: bent reflections are flaws in the surface")]);
        Materials.Picked += value => { display = (Display)value; Dress(); };

        Light.Fill([new(1, "Ray-traced (L)", "Real shadows and light on the character. Press L to turn it on or off anytime, even in full screen"), new(0, "As in the game")]);
        Light.Value = saved.Light ? 1 : 0;
        Light.Picked += value => { saved.Light = value == 1; SendExtras(); Save(); };

        Behind.Picked += value => Turn.Value = value;

        Places.Picked += value => ChoosePlace(Scenes.Places[value].At(saved.Time));
        EveryPlace.Picked += value => { PlacesPanel.IsOpen = false; ChoosePlace(Scenes.Places[value].At(saved.Time)); };
        TimesOfDay.Picked += value => ChooseTime(place.At(place.Times[value].Name));
        Speed.ItemsSource = Speeds;
        Speed.DisplayMemberPath = nameof(Pace.Label);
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
        ShowSide(0, 0);
        OnTurn(); SendSkin();
        _ = Go(place, resume);
        string? damaged = null;
        Quietly(() =>
        {
            try { Dress(); }
            catch (Exception ex)        // a worn outfit that lost some of its files must not keep the studio from opening
            {
                damaged = ex.Message;
                WearOnly(null);
                Dress();
            }
        });
        OnMotion(); OnSpeed();
        engine.Send(pose); engine.Send(wet);
        await Task.Delay(1500);
        if (mine != starts || !ready) return;
        ShowPicture(true);
        timer.Start(); clock.Start();
        ShowPlaces();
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
        while (ComponentDispatcher.IsThreadModal || working || saving || returning != null) await Task.Delay(300);     // a comparison or a check runs, a picture is saved, or a dialog is open
        bool repaired = flow!.Repairs && !flow.GoingBack;
        if (resume != null)        // she was never shown here, so there is nothing newer to say
        {
            saved.Resume = resume with { Materials = (int)display, Repaired = repaired };
            Save();
            return;
        }
        if (away != null) saved.Resume = Before(away) with { Repaired = repaired };
        else
        {
            CameraPose? camera = null;
            if (ready)
                try { camera = CameraPose.Read(await engine.Ask("camera").WaitAsync(TimeSpan.FromSeconds(3))); }
                catch (Exception e) when (e is TimeoutException or InvalidDataException or ArgumentException or FormatException) { }       // then she is seen from the front
            saved.Resume = AsShe(camera) with { Repaired = repaired };
        }
        Save();
    }

    /// <summary>How she is now.</summary>
    Resume AsShe(CameraPose? camera) => new(pose, wet, (int)display, Turn.Value, speed, (Motions.SelectedItem as Motion)?.Id ?? 0,
        paused ? Frame.Value / 30 : null, (Weathers.SelectedItem as Weather)?.Id ?? 0, camera, false);

    /// <summary>How she was before a check, with what no check changes.</summary>
    Resume Before(Stay stay) => stay.How with { Wet = wet, Speed = speed };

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
        Message.Text += $"\n\nIf version {updates.Current} doesn't work on your PC, you can go back to {earlier.Version}. Your outfits, saved looks and settings stay.";
    }

    void TellLeftOut(string from, List<Outfit> outfits) =>
        MessageBox.Show(this, Outfit.LeftOut(from, outfits) + "\n\nDrop a package on the window to bring its outfit back.", "AetherFrame");

    void Stop(string message)
    {
        ready = false;
        timer.Stop(); clock.Stop();
        checking?.Cancel();
        returning = null;
        PauseSweep();
        ShowPicture(false);
        Message.Text = message;
        Busy.Visibility = Arrival.Visibility = Visibility.Collapsed;
        OfferWayOut(true);
    }

    /// <summary>Picks up rebuilt packages and files dropped on the picture.</summary>
    async void Watch()
    {
        while (Outfit.Rebuilt(outfits) is { } package) Quietly(() => Import([package], true));
        string dropped = await engine.Ask("dropped");
        if (dropped != "" && !dropped.StartsWith("error")) Import(dropped.Split('|', StringSplitOptions.RemoveEmptyEntries));
    }

    void Send(string line) { if (ready) engine.Send(line); }

    /// <summary>Waits for the answer, and gives up on an error, when it takes too long, or when it is stopped.</summary>
    async Task<string> Ask(string line, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        string reply = await engine.Ask(line).WaitAsync(TimeSpan.FromMinutes(line.StartsWith("picture ") ? 5 : 2), stop);
        return reply.StartsWith("error", StringComparison.OrdinalIgnoreCase) ? throw new IOException(reply) : reply;
    }

    // ---- what she wears -------------------------------------------------------------

    MeshVisibility? meshView;

    /// <summary>What she has on, in the order she put it on. In place of an outfit that shows its version before, that one.</summary>
    List<Outfit> Worn => [.. outfits.Where(o => o.Worn).OrderBy(o => o.Since).Select(o => o.Shown)];
    IEnumerable<Slot> WornGear => GearWorn.IsChecked == true ? saved.Gear : [];

    /// <summary>The engine's commands for what she has on.</summary>
    List<string> Clothes(IEnumerable<Outfit> worn, Appearance look, List<Need>? needs = null) => Wardrobe.Commands(worn, WornGear, (preview ?? look).Bytes, display, visibility: meshView, needs: needs);

    List<Need> needs = [];      // what she wears and can't show

    void Dress()
    {
        if (dressing) return;
        var worn = Worn;
        foreach (var slot in saved.Gear) slot.Show(worn.FindLast(o => o.Covers(slot.Part))?.Name);
        if (ready && Looks.SelectedItem is Appearance look)
        {
            List<Need> lacking = [];
            foreach (string line in Clothes(worn, look, lacking)) engine.Send(line);
            needs = lacking;
            foreach (var outfit in outfits) outfit.Needs = Need.Tell(needs.Where(n => n.Outfit != null && (n.Outfit == outfit || n.Outfit == outfit.Previous)), "This outfit");
        }
        else if (!ready)        // known again once the engine runs
        {
            needs = [];
            foreach (var outfit in outfits) outfit.Needs = "";
        }
        if (meshView?.Hidden.Count == 0) meshView = null;
        dressed = Outfitted();
        SendExtras();
        ShowWardrobe();
        ShowState();
        Save();
    }

    string dressed = "";        // what she was given last

    /// <summary>What she wears and who she is, to tell whether that changed.</summary>
    string Outfitted()
    {
        string Dyed(Dyeing d) => $"{d.First}/{d.Second}";
        return string.Join('|', Worn.Select(o => $"{o.FolderName} {string.Join(',', o.Groups.SelectMany(g => g.Options).Select(x => x.On ? 1 : 0))} {string.Join(',', o.ShownDyes.Select(Dyed))}")
            .Concat(WornGear.Select(s => $"{s.Item} {Dyed(s)}")).Append(Convert.ToHexString((preview ?? Looks.SelectedItem as Appearance)?.Bytes ?? [])).Concat(meshView?.Hidden.Order() ?? Enumerable.Empty<string>()));
    }

    void Remember()
    {
        foreach (var outfit in outfits) outfit.Remember();
        saved.Outfits = [.. outfits, .. saved.Outfits.Where(o => o.Missing && !outfits.Any(x => x.Name == o.Name))];
        saved.Settle();
        saved.GearWorn = GearWorn.IsChecked == true;
    }

    void Save() { Remember(); saved.Write(root); Track(); }

    // ---- outfits ------------------------------------------------------------------

    const int Many = 8;         // from here on, a list needs a search

    static bool Matches(string name, string part) => CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, part.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>With nothing to wear yet, the section says how to begin.</summary>
    void ShowWardrobe()
    {
        bool first = outfits.Count == 0 && saved.Designs.Count == 0 && GearWorn.IsChecked != true;
        (FirstOutfit.Visibility, Wardrobes.Visibility) = first ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible);
        Finding.Visibility = outfits.Count >= Many ? Visibility.Visible : Visibility.Collapsed;
        if (outfits.Count < Many && Find.Text != "") Find.Text = "";
        ShowDesign();
    }

    void OnFind(object sender, TextChangedEventArgs e)
    {
        FindHint.Visibility = Find.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        CollectionViewSource.GetDefaultView(outfits).Refresh();
    }

    /// <summary>Takes packages in. She puts on what someone adds, and keeps on what was only rebuilt.</summary>
    void Import(IEnumerable<string> files, bool reload = false)
    {
        List<string> troubles = [];
        bool undressed = reload;
        foreach (string file in files)
        {
            if (!file.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase))
            {
                troubles.Add($"{Path.GetFileName(file)} isn't a Penumbra package. Those end in .pmp.");
                continue;
            }
            Outfit outfit;
            try { outfit = Outfit.Import(file, Wardrobe.Library); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { troubles.Add(e.Message); continue; }
            if (!undressed) WearOnly(null);
            undressed = true;
            foreach (var other in outfits.Where(o => o.From(file))) other.SourceTime = outfit.SourceTime;        // under another name too, or it would be imported again for them
            int old = outfits.ToList().FindIndex(o => o.Name == outfit.Name);
            if (old < 0)
            {
                if (saved.Outfits.Find(o => o.Missing && o.Name == outfit.Name) is { } missing) outfit.Follow(missing);
                outfit.Worn = true;
                outfits.Insert(0, outfit);
                continue;
            }
            outfit.Renew(outfits[old], reload);        // a new version keeps the choices made for the previous one
            if (!reload) outfit.Worn = true;
            saved.Replace(outfits[old], outfit);
            if (outfits[old].FolderName != "")        // the look has the new version too
            {
                worn = worn.Replace(outfits[old].FolderName, outfit.FolderName);
                if (reload) rebuilt.Add((outfits[old], outfit));
            }
            outfits[old] = outfit;
        }
        if (!reload) { Find.Text = ""; if (undressed) OpenTab(0); }
        Dress();
        if (troubles.Count == 0) return;
        if (reload) Dispatcher.BeginInvoke(Tell); else Tell();      // a rebuilt one is taken in quietly, and what someone does while the message is open isn't
        void Tell() => MessageBox.Show(this, string.Join("\n\n", troubles), "AetherFrame");
    }

    static Outfit Of(object sender) => (Outfit)((FrameworkElement)sender).DataContext;

    void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Penumbra packages|*.pmp", Multiselect = true, Title = "Add outfits" };
        if (dialog.ShowDialog(this) == true) Import(dialog.FileNames);
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !working && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e) { if (!working && e.Data.GetData(DataFormats.FileDrop) is string[] files) Import(files); }

    void WearOnly(Outfit? one)
    {
        foreach (var outfit in outfits) outfit.Worn = outfit == one;
        GearWorn.IsChecked = false;
    }

    void OnWorn(object sender, RoutedEventArgs e)
    {
        Dress();
        // for those who can't see the line that came into the card
        if (Of(sender).Needs is { Length: > 0 } needs) UIElementAutomationPeer.FromElement((UIElement)sender)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, needs, "needs");
    }
    void OnChoice(object sender, EventArgs e) => Dress();
    void OnEarlier(object sender, RoutedEventArgs e) { Of(sender).Earlier ^= true; Dress(); }

    void OnOutfitMenu(object sender, RoutedEventArgs e)
    {
        var outfit = Of(sender);
        Open((UIElement)sender,
            Item("Wear only this", () => { WearOnly(outfit); Dress(); }),
            outfit.Several ? Item("Dye each piece separately", () => { outfit.Separate = !outfit.Separate; Dress(); }, on: outfit.Separate) : null,
            Item("Compare with…", () => Compare(outfit), "Two versions of it, or any two packages"),
            new Separator(),
            Item("Remove", () => Remove(outfit), "The package stays where it is"));
    }

    void Remove(Outfit outfit)
    {
        if (!outfits.Contains(outfit)) return;
        TakeOut(outfit);
        Dress();
        Note();
        over.Notice($"{outfit.Name} is removed", "Undo", () => Undo());
    }

    /// <summary>Its files are deleted at the next start, not before.</summary>
    void TakeOut(Outfit outfit)
    {
        Remember();     // a design without files takes those of the listed version
        saved.Discarded.Add(outfit.FolderName);
        outfits.Remove(outfit);
    }

    void OnGearMenu(object sender, RoutedEventArgs e) => Open((Button)sender,
        Item("Wear only this", () => OnGearOnly(sender, e), "Without any outfit"),
        Item("Hide parts…", () => OnMeshes(sender, e), "Show, hide or single out parts of the clothes and of the skin"));

    void OnMeshes(object sender, RoutedEventArgs e)
    {
        if (!ready || Looks.SelectedItem is not Appearance look) return;
        try
        {
            var choice = meshView ?? new MeshVisibility();
            Wardrobe.Commands(Worn, WornGear, (preview ?? look).Bytes, Display.Real, visibility: choice);
            var dialog = new MeshPicker(choice.Parts, choice.Hidden) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            choice.Hidden = dialog.Hidden;
            meshView = choice.Hidden.Count == 0 ? null : choice;
            Dress();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Hide parts"); }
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
        var choices = Lists.Gear.Values.Where(g => g.Part == part && Matches(g.Name, Search.Text)).OrderBy(g => g.Name).Prepend(Gear.Nothing).ToList();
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

    // ---- saved looks ----------------------------------------------------------------------

    string worn = "";           // what she had on when the look with this name was put on or saved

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
        List<Outfit> lost = [];
        try
        {
            if (preview != null) SetPreview(null);
            WearOnly(null);
            Slots.ItemsSource = saved.Gear = design.Gear;
            GearWorn.IsChecked = design.Gear.Any(s => s.Item > 0);
            foreach (var kept in design.Outfits)
                if (outfits.FirstOrDefault(o => o.Name == kept.Name) is { } outfit) outfit.Follow(kept);
                else if (kept.Restore(Wardrobe.Library) is { } restored)
                {
                    restored.PassOver();
                    outfits.Add(restored);
                }
                else lost.Add(kept);
            Looks.SelectedItem = LookOf(design);
        }
        finally { dressing = false; }
        (saved.DesignName, worn) = (chosen.Name, "");
        Dress();
        if (lost.Count > 0) Dispatcher.BeginInvoke(() => TellLeftOut($"the look {chosen.Name}", lost));      // once the list has closed
    }

    void OnDesign(object sender, SelectionChangedEventArgs e)
    {
        if (Designs.SelectedItem is not Design design) return;
        // Nothing stays selected: choosing the look again then undoes what was changed
        Dispatcher.BeginInvoke(() => { Designs.SelectedItem = null; Wear(design); });
    }

    Design? Current => saved.Designs.FirstOrDefault(d => d.Name == saved.DesignName);

    /// <summary>The name of the look she has on, and whether something was changed since.</summary>
    void ShowDesign()
    {
        string now = Outfitted();
        if (worn == "") worn = now;
        bool known = Current != null;
        saved.DesignChanged = known && now != worn;
        DesignNow.Text = known ? saved.DesignName + (saved.DesignChanged ? ", changed" : "") : saved.Designs.Count == 0 ? "None yet" : "Choose a look";
        DesignNow.Foreground = (System.Windows.Media.Brush)FindResource(known ? "Soft" : "Dim");
        Designs.IsEnabled = saved.Designs.Count > 0;
        LookMenu.IsEnabled = known;
    }

    void OnSaveDesign(object sender, RoutedEventArgs e)
    {
        string name = Current != null ? saved.DesignName : Worn.LastOrDefault()?.Name ?? "";
        AskName(SaveLook, "Save this look", name.Length > 48 ? name[..48].Trim() : name,
            text => saved.Designs.Any(d => d.Name == text) ? ("Takes the place of the one with this name.", "Replace") : ("The character with clothes and dyes.", "Save"), SaveDesign);
    }

    void SaveDesign(string name)
    {
        if (Looks.SelectedItem is not Appearance look) return;
        Remember();
        var design = new Design
        {
            Name = name, Look = Convert.ToHexString(look.Bytes), Outfits = [.. outfits.Where(o => o.Worn)],
            Gear = GearWorn.IsChecked == true ? saved.Gear : Design.Slots(),
        }.Copy();
        int old = saved.Designs.ToList().FindIndex(d => d.Name == name);
        if (old < 0) saved.Designs.Add(design); else saved.Designs[old] = design;
        (saved.DesignName, worn) = (name, "");
        ShowDesign();
        Save();
    }

    void OnLookMenu(object sender, RoutedEventArgs e)
    {
        if (Current is not { } design) return;
        Open(LookMenu,
            Item("Wear it as it was saved", () => Wear(design)),
            Item("Rename…", () => AskName(LookMenu, "Rename this look", design.Name,
                text => text == design.Name ? ("", "") : saved.Designs.Any(d => d.Name == text) ? ("There is one with this name already.", "") : ("", "Rename"), text => Rename(design, text))),
            new Separator(),
            Item("Delete", () => Delete(design)));
    }

    void Rename(Design design, string name)
    {
        int at = saved.Designs.IndexOf(design);
        if (at < 0) return;
        var renamed = design.Copy();
        renamed.Name = name;
        saved.Designs[at] = renamed;        // the list only sees another element, not another name
        saved.DesignName = name;
        ShowDesign();
        Save();
    }

    void Delete(Design design)
    {
        int at = saved.Designs.IndexOf(design);
        if (at < 0) return;
        saved.Designs.RemoveAt(at);
        ShowWardrobe();
        Save();
        Note();
        over.Notice($"{design.Name} is deleted", "Undo", () => Undo());
    }

    // ---- keyboard ---------------------------------------------------------------------

    [System.Runtime.InteropServices.DllImport("user32")] static extern bool IsWindowEnabled(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [System.Runtime.InteropServices.DllImport("user32")] static extern short GetKeyState(int key);

    /// <summary>Her keys by their place on the keyboard: W A S D and Q E on an English one, Z Q S D and A E on a French one. Then Space, and / on the number pad.</summary>
    static readonly int[] Keys = [0x11, 0x1E, 0x1F, 0x20, 0x10, 0x12, Jump, 0x135];
    const int Jump = 0x39;

    /// <summary>Gives the character her keys, whatever was clicked last, and hears those that the picture passes on.</summary>
    void OnKey(ref MSG message, ref bool handled)
    {
        bool picture = message.hwnd == View.Handle;
        if (message.message == ViewHost.Used && picture) { Line.ClosePanel(); Used(); handled = true; return; }
        bool editing = !picture && editor is { IsActive: true };
        if (message.message != 0x100 || !picture && !IsActive && !editing) return;
        int key = (int)message.wParam, how = (int)message.lParam.ToInt64(), where = how >> 16 & 0x1FF;
        // How it was when the key went down: Ctrl may be up again when an undo before this one took its time. The picture is another program's
        // window, so only how it is now can be asked there, but that sends these letters only with Ctrl.
        bool Down(int other) => (picture ? GetAsyncKeyState(other) : GetKeyState(other)) < 0;
        bool again = (how & 0x40000000) != 0, control = (Down(0x11) || picture && key is 'S' or 'Y' or 'Z') && !Down(0x12);        // both together are AltGr, which writes letters
        var focus = picture ? null : Keyboard.FocusedElement;
        if (control && !again && key is 'Z' or 'Y' && !(focus is TextBox or MenuItem or MenuBase or ComboBoxItem or ComboBox { IsDropDownOpen: true }))
        {
            handled = true;
            Undo(key == 'Y' || Down(0x10));     // with Shift it does the same as Ctrl+Y
            return;
        }
        if (editing) return;
        if (key == 0x1B)
        {
            if (focus is MenuItem or MenuBase or ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
            handled = Leave();
            return;
        }
        if (key == 0x7A) { handled = true; if (!again) ShowFull(WindowStyle != WindowStyle.None); return; }      // F11
        if (control)
        {
            if (key == 'S' && !again) { handled = true; SavePictureNow(); }
            return;
        }
        if (working || Down(0x12)) return;      // Alt
        if (focus is ComboBoxItem or ListBoxItem or MenuItem or MenuBase or TextBox or ComboBox) return;        // in a list or a text
        if (Line.PanelIsOpen && !picture) return;       // Space and Enter are for its buttons
        if (key == 0x09 && focus is null or Window) { handled = MoveFocus(new(FocusNavigationDirection.First)); return; }
        if (where == Jump && focus is Control and not Window) return;       // someone who came there with the Tab key presses that button
        if (Keys.Contains(where)) { handled = true; View.Press(key, message.lParam); }
        else if (key == 'L' && !again)
        {
            handled = true;
            saved.Light = !saved.Light;
            Light.Value = saved.Light ? 1 : 0;
            SendExtras();
            Track();
        }
    }

    /// <summary>Escape: closes what is open, stops what runs, or leaves full screen, whichever comes first.</summary>
    bool Leave()
    {
        if (Line.PanelIsOpen) { Line.ClosePanel(); return true; }
        foreach (var panel in new[] { Chooser, PlacesPanel, Naming, ShapePanel }) if (panel.IsOpen) { panel.IsOpen = false; return true; }
        if (checking != null) { checking.Cancel(); return true; }
        if (WindowStyle == WindowStyle.None) { ShowFull(false); return true; }
        return false;
    }

    // ---- character ----------------------------------------------------------------------

    Appearance? preview;        // another body under the outfit, only to look

    void SetPreview(Appearance? body)
    {
        preview = body;
        showing = true;
        Bodies.SelectedIndex = body == null ? 0 : 1 + RacePreview.Clans.Values.ToList().IndexOf(body.Name);
        showing = false;
        ShowState();
    }

    void OnBody(object sender, SelectionChangedEventArgs e)
    {
        if (showing || Bodies.SelectedIndex < 0) return;
        var before = preview;
        try
        {
            SetPreview(Bodies.SelectedIndex == 0 ? null : RacePreview.Samples([RacePreview.Clans.Values.ElementAt(Bodies.SelectedIndex - 1)]).Single());
            Dress();
            if (near is 0 or 1 && marked != null) ShowSide(side, near);     // she may be taller
        }
        catch (Exception ex)
        {
            SetPreview(before);
            MessageBox.Show(this, ex.Message, "Body");
        }
    }

    void OnLook(object sender, SelectionChangedEventArgs e)
    {
        if (Looks.SelectedItem is not Appearance look) return;
        if (preview != null) SetPreview(null);
        (saved.Look, saved.LookBytes) = (look.Name, Convert.ToHexString(look.Bytes));
        ShowHaircut();
        if (showing) return;
        Dress();
        editor?.ShowLook(look.Bytes, look == edited ? saved.EditedName : look.Name, look.Voice);
    }

    (int, int) haircut;

    /// <summary>The game's picture of her haircut.</summary>
    void ShowHaircut()
    {
        if (Looks.SelectedItem is not Appearance look || haircut == (look.Bytes[4], look.Bytes[6])) return;
        haircut = (look.Bytes[4], look.Bytes[6]);
        try { Haircut.ImageSource = CharaMake.Choices(look.Bytes[4], 6).Find(c => c.Value == look.Bytes[6]) is { Icon: > 0 } cut ? GameFiles.Icon((int)cut.Icon) : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Haircut.ImageSource = null; }       // only a picture
    }

    void OnEditor(object sender, RoutedEventArgs e) => OpenEditor("Hair");

    void OpenEditor(string tab)
    {
        if (preview != null) { SetPreview(null); Dress(); }
        if (editor == null)
        {
            var look = Looks.SelectedItem as Appearance ?? Appearance.Default;
            editor = new CharacterEditor(this, Stage, look.Bytes, look == edited ? saved.EditedName : look.Name, look.Voice, pose, wet);
            editor.Closed += (_, _) => { editor = null; over.Behind = null; };
            editor.PreviewMouseUp += (_, _) => history.LetGo(DateTime.UtcNow);
            editor.Show();
            over.Behind = editor;
        }
        editor.Open(tab);
        editor.Activate();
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
        if (known != null) Choose(known);
        else
        {
            var shown = new Appearance($"{name}, edited", [.. look], voice);
            Choose(shown, shown, name, voice);
        }
        if (anew) Dress();
        else { over.Ring(""); Send("look " + Convert.ToHexString(look)); ShowDesign(); Save(); }
    }

    /// <summary>Chooses a character in the list, where one that was changed in the editor and not saved has a place too.</summary>
    /// <param name="edit">That one, with the name and the voice it was given.</param>
    void Choose(Appearance look, Appearance? edit = null, string name = "", int voice = 0)
    {
        showing = true;
        if (edit != null && edit != edited)
        {
            int at = edited == null ? -1 : looks.IndexOf(edited);
            if (at >= 0) looks[at] = edit; else looks.Insert(1, edit);
        }
        if (!looks.Contains(look)) looks.Add(look);
        Looks.SelectedItem = look;
        if (edit == null && edited != null) looks.Remove(edited);
        edited = edit;
        (saved.Edited, saved.EditedName, saved.EditedVoice) = edit == null ? ("", "", 0) : (Convert.ToHexString(edit.Bytes), name, voice);
        showing = false;
    }

    static string PoseName(Pose pose) => pose.Turns.Length == 0 ? "As animated" : pose.Name;

    void TakePose(Pose chosen)
    {
        SetPose(Pose.Command(chosen.Turns));
        editor?.ShowPose(chosen);
    }

    void TakeWet(Wetness chosen)
    {
        SetWet(chosen.Command);
        editor?.ShowWet(chosen.Command);
    }

    internal void SetPose(string line) { over.Ring(""); Send(pose = line); ShowState(); }
    internal void SetWet(string line) { Send(wet = line); ShowState(); }

    void OnMorePoses()
    {
        var poses = Poses.All.Select(p => (object?)Item(PoseName(p), () => TakePose(p), p.Hint, on: Pose.Command(p.Turns) == pose));
        Open(PosePicks, [.. poses, new Separator(), Item("Turn each joint…", () => OpenEditor("Pose"))]);
    }

    void SendSkin() => Send($"skin {(int)saved.Skin}");

    /// <summary>The light, the reflections and the hair that the game doesn't have. They need the real materials.</summary>
    void SendExtras()
    {
        bool real = display == Display.Real;
        Send($"rays {(real ? (saved.Rays ? 1 : 0) + (saved.Light ? 2 : 0) + (saved.Light && saved.PlaceShadows ? 4 + (saved.GroundShadows ? 8 : 0) + (saved.SharpShadows ? 16 : 0) : 0) : 0)}");
        Send($"hair {(real ? (int)saved.Hair : 0)}");
        Send(place.Set is not { } set ? "photo off" : real && saved.Lens ? set.Photo : set.Plain);
        PlaceShadows.IsEnabled = saved.Light;
        GroundShadows.IsEnabled = SharpShadows.IsEnabled = saved.Light && saved.PlaceShadows;
        LightNeeds.Visibility = real ? Visibility.Collapsed : Visibility.Visible;
        ShadowsNeed.Text = saved.Light ? "" : "Real shadows of the place need the ray-traced light.";
        ShadowsNeed.Visibility = saved.Light ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnExtras(object sender, RoutedEventArgs e)
    {
        (saved.Rays, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows, saved.Lens) = (Rays.IsChecked == true, PlaceShadows.IsChecked == true, GroundShadows.IsChecked == true, SharpShadows.IsChecked == true, ThroughLens.IsChecked == true);
        SendExtras();
        Save();
    }

    // ---- scene ----------------------------------------------------------------------

    static readonly string[] Favourites = ["Winter Garden", "Lake", "Golden Gallery", "Sun Court", "Neon Rain", "Studio", "Eclipse", "Salon", "New Gridania", "Tuliyollal", "Old Sharlayan", "Urqopacha", "Yak T'el", "Kozama'uka"];
    bool pictured;              // the places' pictures are being read, or have been

    /// <summary>Six places in sight: the favourites, and where she is.</summary>
    void ShowPlace()
    {
        int now = Array.FindIndex(Scenes.Places, s => s.Name == place.Name);
        List<int> six = [.. Favourites.Select(n => Array.FindIndex(Scenes.Places, s => s.Name == n)).Where(i => i >= 0).Take(6)];
        if (!six.Contains(now)) six[^1] = now;
        if (!six.SequenceEqual(sixth)) Places.Fill((sixth = six).Select(i => new Pick(i, Scenes.Places[i].Name)));
        Places.Value = EveryPlace.Value = now;
        foreach (int i in six) if (pictures.TryGetValue(i, out var picture)) Places.Give(i, picture);
        // A place made for pictures has only one weather. The hour still moves the main light on the character there, unless the place has times of its own.
        WeatherChoice.Visibility = place.Set == null ? Visibility.Visible : Visibility.Collapsed;
        (HourChoice.Visibility, TimeChoice.Visibility) = place.Times.Length == 0 ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible);
        if (!place.Times.SequenceEqual(times)) TimesOfDay.Fill((times = place.Times).Select((t, i) => new Pick(i, t.Name)));       // only then: whoever chooses with the keys keeps their place
        TimesOfDay.Value = Array.FindIndex(times, t => t.Name == place.Time);
        (int Turn, string Name)[] behind = place.Set?.Behind ?? [];
        TurnName.Text = behind.Length > 0 ? "Behind the character" : "Light direction";
        Behind.Visibility = behind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (behind.Length > 0) Behind.Fill(behind.Select(b => new Pick(b.Turn, b.Name)));
        Behind.Value = (int)Math.Round(Turn.Value) % 360;
        ThroughLens.Visibility = place.Set != null ? Visibility.Visible : Visibility.Collapsed;
    }

    List<int> sixth = [];
    TimeOfDay[] times = [];     // that are in sight
    readonly Dictionary<int, System.Windows.Media.ImageSource> pictures = [];

    /// <summary>Reads the pictures of the places, those in sight first.</summary>
    async void ShowPlaces()
    {
        if (pictured) return;
        pictured = true;
        EveryPlace.Fill(Scenes.Places.Select((s, i) => new Pick(i, s.Name)));
        ShowPlace();
        await ScenePictures.Show(sixth.Concat(Enumerable.Range(0, Scenes.Places.Length)).Distinct().Select(i => Scenes.Places[i]).ToList(), (scene, picture) =>
        {
            int i = Array.IndexOf(Scenes.Places, scene);
            pictures[i] = picture;
            Places.Give(i, picture);
            EveryPlace.Give(i, picture);
        });
    }

    void OnAllPlaces(object sender, RoutedEventArgs e) => OpenPanel(PlacesPanel, AllPlaces);

    /// <summary>Someone chose a place. She stays there, also when a check had brought her elsewhere.</summary>
    void ChoosePlace(Scene chosen, int weather = 0)
    {
        resume = saved.Resume = null;       // another place, so not that view
        StayHere();
        bool another = home.Name != chosen.Name;
        (home, saved.Place, sky) = (chosen, chosen.Name, weather);
        if (chosen.Time != "") saved.Time = chosen.Time;
        // It has a few good sides, begins with the best, and another angle of the light would show none of them. Undo brings back the angle that was there.
        if (quiet == 0 && chosen.Set is { } set && (another || set.Behind.All(b => b.Turn != (int)Math.Round(Turn.Value) % 360))) Turn.Value = set.Behind[0].Turn;
        _ = Go(chosen);
        Save();
        ShowState();
    }

    /// <summary>Someone chose a time of day. Only the light changes: the view, what is behind, the animation and where the character is stay.</summary>
    void ChooseTime(Scene chosen, int weather = 0)
    {
        if (chosen == home) return;
        var how = resume ?? returning?.How;      // the first start, or the way back from a check, goes on there
        StayHere();
        (home, saved.Time, sky) = (chosen, chosen.Time, weather);
        _ = Go(chosen, how, stays: true);
        Save();
        ShowState();
    }

    /// <summary>The check is over without the way back. What it changed goes back, unless someone chose something else since.</summary>
    void StayHere()
    {
        if (away is { } was) Quietly(() =>
        {
            if (pose == Pose.Command([])) SetPose(was.How.Pose);
            if (place.Name == "Stripes") Turn.Value = was.How.Turn;     // it went round there by itself
            if (place.Name == "Stripes" && display == Display.Mirror) { display = (Display)was.How.Materials; Dress(); }
            if (shown != null)      // seen from close up
            {
                Play(was.How.Motion);
                if (was.How.Camera is { } camera) Send(camera.Command());
                Mark(was.View);
            }
        });
        (away, returning, shown) = (null, null, null);
        CheckIsOver(false);
    }

    Scene home = Scenes.Default;        // the place that someone chose. A check shows another one for a while
    int going, arrived;         // the last place counts

    /// <summary>Takes her to a place, and waits until it is there.</summary>
    /// <param name="how">What to put back once she is there.</param>
    /// <param name="camera">From where she is seen there. Without one, nothing about that changes.</param>
    /// <param name="spot">Where she stands and faces, when that isn't where the place begins.</param>
    /// <param name="stays">It is the same place at another time of day, so that is where she is now.</param>
    async Task<bool> Go(Scene next, Resume? how = null, CameraPose? camera = null, string spot = "", bool stays = false)
    {
        place = next;
        ShowPlace();
        if (next.Name != "Stripes") PauseSweep();
        if (!ready) return false;
        int mine = ++going, start = starts;
        if (there) Message.Text = $"Loading {(next.Name is "Studio" or "Salon" or "Lake" or "Winter Garden" or "Eclipse" or "Sun Court" or "Golden Gallery" ? "the " : "")}{next.Name}…";
        if (stays)
        {
            spot = await engine.Ask("where");
            if (mine != going || start != starts || !ready) return false;       // of several quick choices only the last one loads
            if (spot.StartsWith("error")) spot = "";
        }
        if (next.Set is { } set) engine.Send(set.Ground);
        SendHour();
        SendExtras();
        await engine.Ask("scene " + (spot == "" ? next.Place : $"{spot} {next.Place.Split(' ', 5)[4]}"));
        if (camera != null) engine.Send(camera.Command());
        if (how?.Camera is { } seen) { engine.Send(seen.Command()); Mark(null); }
        string status;
        do { await Task.Delay(300); status = await engine.Ask("status"); } while (status.Contains("loading=1"));
        if (mine != going || start != starts || !ready || status.StartsWith("error")) return false;
        fillingWeather = true;
        Weathers.ItemsSource = status[(status.IndexOf("weathers=") + 9)..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(w => Lists.WeatherOf(int.Parse(w))).ToList();
        int wanted = next == home && sky != 0 ? sky : how?.Weather ?? 0;
        Weathers.SelectedIndex = Math.Max(0, Weathers.Items.Cast<Weather>().ToList().FindIndex(w => w.Id == wanted));
        fillingWeather = false;
        arrived = mine;
        Weathers.IsEnabled = Weathers.Items.Count > 1;
        if (Weathers.SelectedItem is Weather first)
        {
            Send($"weather {first.Id}");
            if (away == null && next == home) Quietly(() => sky = first.Id, placePart);
        }
        // After another time of day a paused animation stays where it is, or where someone put it while the place was loading.
        if ((stays && how == null ? paused ? Frame.Value / 30 : null : how?.Moment) is { } moment)
        {
            ShowPaused(true);
            Send(FormattableString.Invariant($"moment {moment} 80"));        // hair and cloth get time to follow
        }
        if (how == null || how != resume || flow?.Now == UpdateFlow.Step.Restarting) return true;
        resume = saved.Resume = null;       // not before: an engine that stops meanwhile can be started again
        Save();
        return true;
    }

    void OnWeather(object sender, SelectionChangedEventArgs e)
    {
        if (fillingWeather || Weathers.SelectedItem is not Weather weather) return;
        Send($"weather {weather.Id}");
        if (away != null) return;       // that of the place where a check shows something
        sky = weather.Id;
        Track();
    }

    void OnHour(object? sender = null, RoutedPropertyChangedEventArgs<double>? e = null)
    {
        saved.Hour = Hour.Value;
        HourLabel.Text = $"{(int)Hour.Value % 24}:{(int)(Hour.Value % 1 * 60):00}";
        SendHour();
        Track();
    }

    /// <summary>The game's main light comes from where it is at this hour. A place with times of day has its own light for each, made for the hour of all pictures.</summary>
    void SendHour() => Send(FormattableString.Invariant($"time {(place.Times.Length > 0 ? Scene.Noon : Hour.Value)}"));

    void OnTurn(object? sender = null, RoutedPropertyChangedEventArgs<double>? e = null)
    {
        TurnLabel.Text = $"{Turn.Value:0}°";
        Behind.Value = (int)Math.Round(Turn.Value) % 360;
        if (advancing && rotation.IsRunning) return;
        Send(FormattableString.Invariant($"turn {Turn.Value * Math.PI / 180}"));
        Track();
    }

    // ---- animation ----------------------------------------------------------------------

    public sealed record Pace(string Label, double Rate) { public override string ToString() => Label; }
    static readonly Pace[] Speeds = [new("1×", 1), new("½×", .5), new("¼×", .25), new("0.1×", .1)];

    void OnMotion(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        if (following || Motions.SelectedItem is not Motion motion) return;
        over.Ring("");
        Send(Lists.Play(motion.Id));
        ShowPaused(false);
        ShowMarks();
        Track();
        if (marked is { } view && settled is { } camera && camera.Follow != Sinks(ShotOf(view.Near))) ShowSide(view.Side, view.Near);
    }

    /// <summary>Plays the animation with this number, also when it is the one that is chosen already.</summary>
    void Play(int number)
    {
        var motion = Lists.Motions.FirstOrDefault(m => m.Id == number);
        if (motion != null && !motion.Equals(Motions.SelectedItem)) Motions.SelectedItem = motion; else OnMotion();
    }

    void OnSpeed(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        if (Speed.SelectedItem is not Pace chosen) return;
        speed = chosen.Rate;
        Send(FormattableString.Invariant($"speed {speed}"));
        Track();
    }

    bool asking;                // the engine still owes an answer. A slow scene must not build up a queue of questions
    int turns;                  // of the clock
    int seeks;                  // moments chosen on the timeline. An answer from before the last one would undo it

    /// <summary>Moves the timeline with the animation, and shows which one it is when the keys change it.</summary>
    async void Follow()
    {
        if (asking) return;
        asking = true;
        int start = starts, sought = seeks;
        try
        {
            if (rotation.IsRunning) await AdvanceSweep();
            string reply = await engine.Ask("moment");
            if (++turns % 8 == 0) await WatchView();
            if (start != starts || sought != seeks || !clock.IsEnabled || reply == "0 0 0" || reply.StartsWith("error")) return;
            MotionSample now;
            try { now = MotionSample.Parse(reply); }
            catch (InvalidDataException) { return; }
            following = true;
            Frame.Maximum = now.Count - 1;
            if (!paused || !Frame.IsMouseCaptureWithin) Frame.Value = now.Frame;
            FrameLabel.Text = $"Frame {Frame.Value:0} of {Frame.Maximum:0}";
            if (Lists.Motions.FirstOrDefault(m => m.Id == now.Motion) is { } motion && !motion.Equals(Motions.SelectedItem)) { Quietly(() => Motions.SelectedItem = motion); ShowMarks(); }
            following = false;
        }
        finally { asking = false; }
    }

    void ShowPaused(bool on)
    {
        if (!on) PauseSweep();
        paused = on;
        PauseSign.Data = (System.Windows.Media.Geometry)FindResource(on ? "IconPlay" : "IconPause");
        Pause.ToolTip = on ? "Play" : "Pause";
        System.Windows.Automation.AutomationProperties.SetName(Pause, on ? "Play" : "Pause");
    }

    void OnPause(object sender, RoutedEventArgs e)
    {
        ShowPaused(!paused);
        if (!paused) over.Ring("");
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
        seeks++;
        FrameLabel.Text = $"Frame {Frame.Value:0} of {Frame.Maximum:0}";
        ShowPaused(true);
        over.Ring("");
        Send(FormattableString.Invariant($"moment {Frame.Value / 30}"));
    }

    void OnRestart(object sender, RoutedEventArgs e) => Start();

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        checking?.Cancel();
        // The next start shows her as she was, but playing, in her real clothes and from the front
        if (flow?.Now != UpdateFlow.Step.Restarting && resume == null)
            saved.Resume = (away != null ? Before(away) : AsShe(null)) with { Materials = 0, Speed = 1, Moment = null, Camera = null };
        try { Save(); } finally { engine.Close(); over.Close(); }
    }
}
