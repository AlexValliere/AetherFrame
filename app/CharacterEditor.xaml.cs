using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Lumina.Excel;
using Microsoft.Win32;

namespace AetherFrame;

/// <summary>A character in the list of saved ones.</summary>
public sealed record SavedCharacter(string Name, string Path, CharacterFile File)
{
    public string Detail => $"{System.IO.Path.GetFileNameWithoutExtension(Path)}, {File.Saved:g}" + (File.IsFemaleMiqote ? "" : ", not a female Miqo'te");
    public double Shade => File.IsFemaleMiqote ? 1 : 0.45;
}

/// <summary>
/// Changes the studio character as the game's character creator does, with every haircut the game has, and loads and saves her
/// as it does. Also poses her and makes her wet, to see how outfits and hair behave.
/// </summary>
public partial class CharacterEditor : Window
{
    readonly MainWindow studio;
    byte[] look;
    int voice;
    bool filling;           // the controls are being set from her look, not by hand
    readonly List<Action> showLook = [];        // each sets a control from her look
    readonly DispatcherTimer later = new() { Interval = TimeSpan.FromMilliseconds(70) };
    bool lookChanged, poseChanged;
    readonly Dictionary<string, (double X, double Y, double Z)> turns = [];

    static readonly int[] BodyFields = [3, 23, 8, 22, 21, 0], HairFields = [6, 10];
    static readonly Dictionary<uint, ImageSource?> Pictures = [];

    /// <param name="inside">The picture of her, on whose right side this opens.</param>
    public CharacterEditor(MainWindow owner, FrameworkElement inside, byte[] current, string name, int hers, string pose, string wet)
    {
        InitializeComponent();
        studio = owner;
        Owner = owner;
        look = [.. current];
        // Where the picture shows now: a maximized window keeps its earlier place in Left and Top
        var area = PresentationSource.FromVisual(owner)?.CompositionTarget is { } target
            ? new Rect(target.TransformFromDevice.Transform(inside.PointToScreen(new Point(0, 0))), new Size(inside.ActualWidth, inside.ActualHeight))
            : new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight);
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height - 24));
        Left = Math.Clamp(area.Right - Width - 12, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width);
        Top = Math.Clamp(area.Top + 12, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height);
        later.Tick += (_, _) => Apply();
        Clan.ItemsSource = new[] { CharaMake.Seekers, CharaMake.Keepers }.Select(t => new ComboBoxItem { Content = ClanName(t), Tag = t }).ToList();
        ReadyPoses.ItemsSource = Poses.All.Where(p => p.Turns.Length > 0).ToList();
        ReadyWet.ItemsSource = Wetness.All;
        BoneGroups.ItemsSource = Poses.Bones.Select(b => b.Group).Distinct().ToList();
        BoneGroups.SelectedIndex = 0;
        ShowWet(wet);
        foreach (var turn in ParseTurns(pose)) turns[turn.Bone] = (turn.X, turn.Y, turn.Z);
        ShowBones();
        FillSaves();
        ShowLook(current, name, hers);
        Closed += (_, _) => Finish();
    }

    // ---- her look ----------------------------------------------------------------------

    /// <summary>Shows one of its tabs.</summary>
    public void Open(string tab) => Tabs.SelectedItem = Tabs.Items.OfType<TabItem>().First(t => (string)t.Header == tab);

    int Tribe => look[4] == CharaMake.Keepers ? CharaMake.Keepers : CharaMake.Seekers;

    /// <summary>Shows a character, as loaded or chosen in the studio. Only a female Miqo'te can be shown.</summary>
    public void ShowLook(byte[] bytes, string name, int hers)
    {
        int before = Tribe;
        look = [.. bytes];
        different = look[15] != look[9];
        filling = true;
        Named.Text = name;
        voice = CharaMake.Voices(Tribe).Contains(hers) ? hers : CharaMake.Voices(Tribe)[0];        // when unknown, her clan's first
        Clan.SelectedItem = Clan.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == Tribe);
        if (showLook.Count == 0 || before != Tribe) Build();
        foreach (var show in showLook) show();
        filling = false;
    }

    /// <summary>A change made by hand. Haircuts and clans need the studio to gather new files and draw her anew.</summary>
    void Changed(bool anew = false)
    {
        if (filling) return;
        foreach (var show in showLook) { filling = true; show(); filling = false; }
        if (anew) { lookChanged = false; studio.ShowEdited(look, Named.Text.Trim(), voice, true); }
        else { lookChanged = true; later.Start(); }
    }

    /// <summary>Shows at once what still waits for the slider.</summary>
    internal void Finish() { if (later.IsEnabled) Apply(); }

    void Apply()
    {
        later.Stop();
        if (lookChanged) studio.ShowEdited(look, Named.Text.Trim(), voice, false);
        if (poseChanged) studio.SetPose(Pose.Command(turns.Select(t => new BoneTurn(t.Key, t.Value.X, t.Value.Y, t.Value.Z))));
        lookChanged = poseChanged = false;
    }

    void OnNamed(object sender, TextChangedEventArgs e) { if (!filling) { lookChanged = true; later.Start(); } }

    static string ClanName(int tribe)
    {
        try
        {
            var row = GameFiles.Game.Excel.GetSheet<RawRow>(GameFiles.Names, "Tribe").GetRow((uint)tribe);
            if (row.ReadStringColumn(1).ExtractText() is { Length: > 0 } name) return name;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { }
        return tribe == CharaMake.Keepers ? "Keeper of the Moon" : "Seeker of the Sun";
    }

    void OnClan(object sender, SelectionChangedEventArgs e)
    {
        if (filling || Clan.SelectedItem is not ComboBoxItem { Tag: int tribe } || tribe == Tribe) return;
        look[4] = (byte)tribe;
        voice = CharaMake.Voices(tribe)[0];
        Build();
        Changed(true);
    }

    // ---- menus ------------------------------------------------------------------------------

    /// <summary>Lays out the creator's menus for her clan.</summary>
    void Build()
    {
        showLook.Clear();
        foreach (var panel in new[] { HairMenus, FaceMenus, BodyMenus }) panel.Children.Clear();
        var menus = CharaMake.Menus(Tribe);
        foreach (var menu in menus)
        {
            var panel = BodyFields.Contains(menu.Field) ? BodyMenus : HairFields.Contains(menu.Field) ? HairMenus : FaceMenus;
            panel.Children.Add(new TextBlock { Text = menu.Name, Style = (Style)Resources["Label"] });
            panel.Children.Add(Control(menu));
            if (menu.Field == 10) AddHighlights(panel);
        }
    }

    UIElement Control(CharaMenu menu) => menu.Field switch
    {
        0 => Voices(menu),
        6 => Haircuts(),
        24 => FacePaints(),
        12 => Toggles(menu),
        _ => menu.Type switch
        {
            CharaMake.Slider => Slider(menu.Field),
            CharaMake.Icons => Icons(menu),
            CharaMake.Colours or CharaMake.EyeColours => Colours(menu.Field),
            _ => List(menu),
        },
    };

    /// <summary>Where a menu's value is kept: its byte, and which bits of it.</summary>
    static (int Byte, int Mask, int Shift) PlaceOf(int field) => field switch
    {
        15 => (16, 0x80, 7),            // iris size
        16 or 19 => (field, 0x7F, 0),   // eye shape, mouth: the top bit is something else
        24 => (24, 0x7F, 0),            // face paint: the top bit turns it around
        _ => (field, 0xFF, 0),
    };

    int Get(int field) { var (b, mask, shift) = PlaceOf(field); return (look[b] & mask) >> shift; }
    void Set(int field, int value) { var (b, mask, shift) = PlaceOf(field); look[b] = (byte)(look[b] & ~mask | value << shift & mask); }

    UIElement Slider(int field)
    {
        var row = new DockPanel();
        var shown = new TextBlock { Width = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        var slider = new Slider { Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(shown, Dock.Right);
        row.Children.Add(shown); row.Children.Add(slider);
        slider.ValueChanged += (_, _) => { shown.Text = $"{slider.Value:0}"; if (!filling) { Set(field, (int)slider.Value); Changed(); } };
        showLook.Add(() => slider.Value = Math.Min(Get(field), 100));
        return row;
    }

    UIElement List(CharaMenu menu)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = menu.Params.Select((p, i) => CharaMake.Text(p) is { Length: > 0 } t ? t : $"{i + 1}").ToList() };
        box.SelectionChanged += (_, _) => { if (!filling && box.SelectedIndex >= 0) { Set(menu.Field, box.SelectedIndex); Changed(); } };
        showLook.Add(() => box.SelectedIndex = Get(menu.Field) < menu.Params.Length ? Get(menu.Field) : -1);
        return box;
    }

    UIElement Voices(CharaMenu menu)
    {
        int[] voices = CharaMake.Voices(Tribe);
        var box = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, ToolTip = "Kept in the saved file. The studio doesn't play it",
            ItemsSource = menu.Params.Select((p, i) => CharaMake.Text(p) is { Length: > 0 } t ? t : $"Voice {i + 1}").Take(voices.Length).ToList(),
        };
        box.SelectionChanged += (_, _) => { if (!filling && box.SelectedIndex >= 0) { voice = voices[box.SelectedIndex]; lookChanged = true; later.Start(); } };
        showLook.Add(() => box.SelectedIndex = Array.IndexOf(voices, voice));
        return box;
    }

    static ImageSource? PictureOf(uint icon)
    {
        if (!Pictures.TryGetValue(icon, out var picture))
        {
            picture = GameFiles.Icon((int)icon);
            picture?.Freeze();
            Pictures[icon] = picture;
        }
        return picture;
    }

    /// <summary>A list of pictures to choose one from: its value is what goes in her look.</summary>
    ListBox Pictured(IEnumerable<(int Value, uint Icon, string Hint)> choices, int size, Func<int> get, Action<int> set, bool anew = false)
    {
        var list = new ListBox
        {
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))), Padding = new Thickness(0),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        foreach (var (value, icon, hint) in choices)
            list.Items.Add(new ListBoxItem
            {
                Tag = value, ToolTip = hint, Padding = new Thickness(2), Margin = new Thickness(0, 0, 2, 2),
                Content = PictureOf(icon) is { } picture ? new Image { Source = picture, Width = size, Height = size } : new TextBlock { Text = hint, Width = size, TextWrapping = TextWrapping.Wrap, FontSize = 10 },
            });
        list.SelectionChanged += (_, _) => { if (!filling && list.SelectedItem is ListBoxItem { Tag: int value }) { set(value); Changed(anew); } };
        // a wheel turned over the pictures scrolls the page
        list.PreviewMouseWheel += (_, e) => { e.Handled = true; ((UIElement)list.Parent).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent }); };
        showLook.Add(() => list.SelectedItem = list.Items.Cast<ListBoxItem>().FirstOrDefault(i => (int)i.Tag == get()));
        return list;
    }

    UIElement Icons(CharaMenu menu) =>       // faces and tails: the first is 1
        Pictured(menu.Params.Select((icon, i) => (i + 1, icon, $"{menu.Name} {i + 1}")), 52, () => Get(menu.Field), v => Set(menu.Field, v), menu.Field == 5 || menu.Field == 22);

    UIElement Haircuts()
    {
        var all = CharaMake.Choices(Tribe, 6);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = $"All {all.Count} haircuts the game has. The first {all.Count(c => c.Creation)} are offered when creating a character, the others are unlocked by items.", Style = (Style)Resources["Hint"], Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(Pictured(all.Select(c => (c.Value, c.Icon, c.Hint)), 48, () => look[6], v => look[6] = (byte)v, true));
        return panel;
    }

    UIElement FacePaints()
    {
        var panel = new StackPanel();
        var paints = CharaMake.Choices(Tribe, 24).Select(c => (c.Value, c.Icon, Hint: c.Value == 0 ? "None" : $"Face paint {c.Value}" + (c.Item == "" ? "" : $", {c.Item}"))).ToList();
        if (!paints.Any(p => p.Value == 0)) paints.Insert(0, (0, 0u, "None"));
        panel.Children.Add(Pictured(paints, 48, () => Get(24), v => Set(24, v)));
        panel.Children.Add(Check("Turned around", "The face paint on the other side of the face", () => look[24] >= 128, on => look[24] = (byte)(look[24] & 0x7F | (on ? 0x80 : 0))));
        return panel;
    }

    CheckBox Check(string text, string hint, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = text, ToolTip = hint, Margin = new Thickness(0, 4, 0, 0) };
        box.Click += (_, _) => { set(box.IsChecked == true); Changed(); };
        showLook.Add(() => box.IsChecked = get());
        return box;
    }

    /// <summary>Facial features (bits 0 to 4 of byte 12), and tattoos or ear clasps (bits 5 and 6): toggles with the pictures of her face.</summary>
    UIElement Toggles(CharaMenu menu)
    {
        int first = menu.Count == 2 ? 5 : 0;
        var icons = CharaMake.FeatureIcons(Tribe);
        var panel = new WrapPanel();
        for (int each = first; each < first + menu.Count; each++)
        {
            int bit = each, mask = 1 << bit;        // each turn of the loop keeps its own
            var image = new Image { Width = 44, Height = 44 };
            var box = new ToggleButton { Content = image, Padding = new Thickness(2), Margin = new Thickness(0, 0, 4, 4), ToolTip = $"{menu.Name} {bit - first + 1}" };
            box.Click += (_, _) => { look[12] = (byte)(box.IsChecked == true ? look[12] | mask : look[12] & ~mask); Changed(); };
            showLook.Add(() => { box.IsChecked = (look[12] & mask) != 0; image.Source = look[5] is >= 1 and <= 4 ? PictureOf(icons[look[5] - 1, bit]) : null; });
            panel.Children.Add(box);
        }
        return panel;
    }

    /// <summary>A grid of colours. Lips and face paint have dark ones, then light ones from 128.</summary>
    UIElement Colours(int field)
    {
        var tribe = Tribe;
        var (palette, light) = field switch
        {
            8 => (CharaMake.Palette.Skin, (CharaMake.Palette?)null),
            10 => (CharaMake.Palette.Hair, null),
            11 => (CharaMake.Palette.Highlights, null),
            13 => (CharaMake.Palette.Features, null),
            20 => (CharaMake.Palette.LipsDark, CharaMake.Palette.LipsLight),
            25 => (CharaMake.Palette.FacePaintDark, CharaMake.Palette.FacePaintLight),
            _ => (CharaMake.Palette.Eyes, null),
        };
        var colours = CharaMake.Colors(palette, tribe).Select((c, i) => (Value: i, Colour: c))
            .Concat(light is { } l ? CharaMake.Colors(l, tribe).Select((c, i) => (Value: 128 + i, Colour: c)) : []).ToList();
        var panel = new StackPanel();
        Grid(panel, colours, () => look[field], v => { look[field] = (byte)v; if (field == 9 && !different) look[15] = (byte)v; });
        if (field == 20) panel.Children.Add(Check("Lipstick", "Lips coloured as chosen", () => look[19] >= 128, on => look[19] = (byte)(look[19] & 0x7F | (on ? 0x80 : 0))));
        if (field == 9)
        {
            var other = new StackPanel();
            panel.Children.Add(Check("A different colour for the left eye", "Heterochromia", () => different, on => { different = on; if (!on) look[15] = look[9]; }));
            panel.Children.Add(other);
            Grid(other, colours, () => look[15], v => look[15] = (byte)v);
            showLook.Add(() => other.Visibility = different ? Visibility.Visible : Visibility.Collapsed);
        }
        return panel;
    }
    bool different;         // her eyes have two colours

    void Grid(Panel panel, List<(int Value, uint Colour)> colours, Func<int> get, Action<int> set)
    {
        var grid = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0) };
        var cells = new FrameworkElementFactory(typeof(UniformGrid));
        cells.SetValue(UniformGrid.ColumnsProperty, 16);
        grid.ItemsPanel = new ItemsPanelTemplate(cells);
        foreach (var (value, colour) in colours)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour));
            brush.Freeze();
            grid.Items.Add(new ListBoxItem { Tag = value, Padding = new Thickness(1), Margin = new Thickness(0), MinHeight = 0, MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new Border { Background = brush, Height = 20, CornerRadius = new CornerRadius(2) }, ToolTip = $"{value}" });
        }
        grid.SelectionChanged += (_, _) => { if (!filling && grid.SelectedItem is ListBoxItem { Tag: int value }) { set(value); Changed(); } };
        grid.PreviewMouseWheel += (_, e) => { e.Handled = true; panel.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent }); };
        showLook.Add(() => grid.SelectedItem = grid.Items.Cast<ListBoxItem>().FirstOrDefault(i => (int)i.Tag == get()));
        panel.Children.Add(grid);
    }

    /// <summary>The creator has no menu for highlights: the top bit of byte 7 turns them on, byte 11 is their colour.</summary>
    void AddHighlights(Panel panel)
    {
        var colours = new StackPanel();
        panel.Children.Add(Check("Highlights", "Strands of another colour", () => look[7] >= 128, on => look[7] = (byte)(look[7] & 0x7F | (on ? 0x80 : 0))));
        panel.Children.Add(colours);
        colours.Children.Add(Colours(11));
        showLook.Add(() => colours.Visibility = look[7] >= 128 ? Visibility.Visible : Visibility.Collapsed);
    }

    // ---- saved characters --------------------------------------------------------------------

    void FillSaves() => Saves.ItemsSource = Lists.Saves().Select(s => new SavedCharacter(s.Name, s.Path, s.File)).ToList();

    void Load(CharacterFile file, string name)
    {
        if (!file.IsFemaleMiqote)
        {
            MessageBox.Show(this, "The studio only shows female Miqo'te.", "AetherFrame");
            return;
        }
        ShowLook(file.Bytes, name, file.Voice);
        studio.ShowEdited(look, name, voice, true);
    }

    void OnLoad(object sender, RoutedEventArgs e)
    {
        if (Saves.SelectedItem is SavedCharacter chosen) Load(chosen.File, chosen.Name);
    }

    void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Saved characters|FFXIV_CHARA_*.dat;*.dat", InitialDirectory = Directory.Exists(CharacterFile.GameFolder) ? CharacterFile.GameFolder : "" };
        if (dialog.ShowDialog(this) != true) return;
        if (CharacterFile.Read(dialog.FileName) is { } file) Load(file, file.Name.Length > 1 ? file.Name : Path.GetFileNameWithoutExtension(dialog.FileName));
        else MessageBox.Show(this, "That isn't a character saved by the game, or it is damaged.", "AetherFrame");
    }

    CharacterFile Current => new() { Bytes = [.. look], Voice = voice, Name = Named.Text.Trim() };

    void AfterSaving(string path)
    {
        FillSaves();
        var entry = Saves.Items.Cast<SavedCharacter>().FirstOrDefault(s => s.Path == path);
        Saves.SelectedItem = entry;
        studio.ShowEdited(look, entry?.Name ?? Named.Text.Trim(), voice, false, kept: true);        // as the list names her, then and after a restart
    }

    void OnSaveNew(object sender, RoutedEventArgs e)
    {
        Apply();
        string folder = Directory.CreateDirectory(CharacterFile.GameFolder).FullName;
        // the game's creator offers 40 places
        string? free = Enumerable.Range(1, 40).Select(i => Path.Combine(folder, $"FFXIV_CHARA_{i:d2}.dat")).FirstOrDefault(p => !File.Exists(p));
        if (free == null)
        {
            MessageBox.Show(this, "The game's 40 places for characters are taken. Choose one in the list to replace.", "AetherFrame");
            return;
        }
        Current.Write(free);
        AfterSaving(free);
    }

    void OnReplace(object sender, RoutedEventArgs e)
    {
        if (Saves.SelectedItem is not SavedCharacter chosen)
        {
            MessageBox.Show(this, "Choose the character to replace in the list first.", "AetherFrame");
            return;
        }
        // An earlier backup, the game's or ours, is never written over
        string backup = chosen.Path + ".old";
        for (int n = 2; File.Exists(backup); n++) backup = $"{chosen.Path}.{n}.old";
        if (MessageBox.Show(this, $"Replace {chosen.Name} ({Path.GetFileName(chosen.Path)}) with this character?\nThe old one is kept as {Path.GetFileName(backup)}.", "AetherFrame", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Apply();
        File.Copy(chosen.Path, backup);
        Current.Write(chosen.Path);
        AfterSaving(chosen.Path);
    }

    // ---- pose -------------------------------------------------------------------------------

    static IEnumerable<BoneTurn> ParseTurns(string line)
    {
        string[] w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 2; i + 3 < w.Length; i += 4)       // pose clear <bone> <x> <y> <z>...
            yield return new(w[i], double.Parse(w[i + 1], CultureInfo.InvariantCulture), double.Parse(w[i + 2], CultureInfo.InvariantCulture), double.Parse(w[i + 3], CultureInfo.InvariantCulture));
    }

    void PoseChanged()
    {
        poseChanged = true;
        later.Start();
    }

    void OnReadyPose(object sender, RoutedEventArgs e)
    {
        ShowPose((Pose)((FrameworkElement)sender).DataContext);
        PoseChanged();
    }

    internal void ShowPose(Pose pose) => ShowPose(Pose.Command(pose.Turns));

    internal void ShowPose(string line)
    {
        turns.Clear();
        foreach (var t in ParseTurns(line)) turns[t.Bone] = (t.X, t.Y, t.Z);
        ShowBones();
    }

    void OnClearPose(object sender, RoutedEventArgs e)
    {
        turns.Clear();
        ShowBones();
        PoseChanged();
    }

    void OnBoneGroup(object sender, SelectionChangedEventArgs e) => ShowBones();

    static readonly (string Name, string Hint)[] Axes =
    [
        ("Tip forward or back", "About the line across the hips: what hangs down swings forward with less, what points up tips forward with more"),
        ("Turn left or right", "About the upright line: more turns to the character's left"),
        ("Tip to a side", "About the line from back to front: what hangs down swings to the character's left with more"),
    ];

    /// <summary>Three sliders for each bone of the chosen part of her body.</summary>
    void ShowBones()
    {
        BoneSliders.Children.Clear();
        if (BoneGroups.SelectedItem is not string group) return;
        foreach (var bone in Poses.Bones.Where(b => b.Group == group))
        {
            var title = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var reset = new Button { Content = "Free", Padding = new Thickness(8, 1, 8, 1), ToolTip = "Takes its turn away" };
            DockPanel.SetDock(reset, Dock.Right);
            title.Children.Add(reset);
            title.Children.Add(new TextBlock { Text = bone.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            BoneSliders.Children.Add(title);
            var sliders = new List<Slider>();
            var now = turns.GetValueOrDefault(bone.Bone);
            double[] values = [now.X, now.Y, now.Z];
            for (int axis = 0; axis < 3; axis++)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
                var shown = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
                var name = new TextBlock { Text = Axes[axis].Name, Width = 150, Opacity = 0.75, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, ToolTip = Axes[axis].Hint };
                var slider = new Slider { Minimum = -180, Maximum = 180, SmallChange = 1, LargeChange = 15, Value = values[axis], VerticalAlignment = VerticalAlignment.Center, ToolTip = Axes[axis].Hint };
                DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(shown, Dock.Right);
                row.Children.Add(name); row.Children.Add(shown); row.Children.Add(slider);
                shown.Text = $"{slider.Value:0}°";
                slider.ValueChanged += (_, _) =>
                {
                    shown.Text = $"{slider.Value:0}°";
                    var (x, y, z) = (Math.Round(sliders[0].Value), Math.Round(sliders[1].Value), Math.Round(sliders[2].Value));
                    if (x == 0 && y == 0 && z == 0) turns.Remove(bone.Bone); else turns[bone.Bone] = (x, y, z);
                    PoseChanged();
                };
                sliders.Add(slider);
                BoneSliders.Children.Add(row);
            }
            reset.Click += (_, _) => { foreach (var s in sliders) s.Value = 0; };
        }
    }

    // ---- wetness -------------------------------------------------------------------------------

    internal void ShowWet(string line)
    {
        filling = true;
        string[] w = line.Split(' ');
        WetOn.IsChecked = w.Length == 4;
        if (w.Length == 4) (Rain.Value, Depth.Value) = (double.Parse(w[1], CultureInfo.InvariantCulture), double.Parse(w[3], CultureInfo.InvariantCulture));
        filling = false;
        ShowWetLabels();
    }

    void ShowWetLabels()
    {
        RainLabel.Text = $"From rain  {Rain.Value:0%}";
        DepthLabel.Text = Depth.Value > 0 ? FormattableString.Invariant($"Soaked up to  {Depth.Value:0.00} m") : "Soaked up to  nowhere";
    }

    void OnReadyWet(object sender, RoutedEventArgs e)
    {
        var wet = (Wetness)((FrameworkElement)sender).DataContext;
        filling = true;
        WetOn.IsChecked = wet.Rain >= 0;
        if (wet.Rain >= 0) (Rain.Value, Depth.Value) = (wet.Rain, wet.Depth);
        filling = false;
        OnWet();
    }

    void OnWet(object? sender = null, RoutedEventArgs? e = null)
    {
        if (RainLabel == null || DepthLabel == null) return;
        ShowWetLabels();
        if (filling) return;
        if (sender is Slider) WetOn.IsChecked = true;
        studio.SetWet(WetOn.IsChecked == true ? new Wetness("", "", Rain.Value, Depth.Value).Command : Wetness.Dry.Command);
    }
}
