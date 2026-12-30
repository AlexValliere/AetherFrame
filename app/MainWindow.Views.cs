using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AetherFrame;

/// <summary>The panel's tabs, the bars around the picture, the views, saved pictures and full screen.</summary>
public partial class MainWindow
{
    Over over = null!;          // what lies on the picture
    bool there;                 // the picture is
    WindowState before;         // full screen

    void StartViews()
    {
        SidePicks.Fill([new(0, "Front"), new(1, "Left", "The character's left side"), new(2, "Back"), new(3, "Right", "The character's right side")]);
        SidePicks.Picked += value => ShowSide(value, near);
        NearPicks.Fill([new(0, "Whole"), new(1, "Face"), new(2, "Chest"), new(3, "Hips"), new(4, "Feet", "Both feet. One foot, in any pose, is in My views")]);
        NearPicks.Picked += value => ShowSide(side, value);
        ShapePicks.Fill([new((int)PictureShape.Window, "As the window"), new((int)PictureShape.Portrait, "Portrait 4:5"), new((int)PictureShape.Square, "Square"), new((int)PictureShape.Wide, "Wide 16:9")]);
        ShapePicks.Value = (int)saved.Shape;
        ShapePicks.Picked += value => { saved.Shape = (PictureShape)value; OnStage(); Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowSize); Save(); };       // once the picture has it
        TimesPicks.Fill([new(1, "As shown"), new(2, "2×"), new(3, "3×")]);
        TimesPicks.Value = saved.Times;
        TimesPicks.Picked += value => { saved.Times = value; ShowSize(); Save(); };
        ShapePanel.Opened += (_, _) => Dispatcher.BeginInvoke(ShowSize);
        // its right side below that of the button, so that it stays inside the window
        ShapePanel.CustomPopupPlacementCallback = (panel, button, away) => [new(new(button.Width - panel.Width, button.Height + away.Y), PopupPrimaryAxis.Horizontal)];

        var tabs = TabRow.Children.OfType<RadioButton>().ToList();
        foreach (var page in Sections.Children.OfType<ScrollViewer>()) KeepWheel(page);
        tabs[Math.Clamp(saved.Tab, 0, tabs.Count - 1)].IsChecked = true;
        SetFolded(saved.Folded);
        Line.Said += ShowVersion;
        ShowVersion();

        TopBar.SizeChanged += (_, e) => { if (e.WidthChanged) FitTop(); };
        BottomBar.SizeChanged += (_, e) => { if (e.WidthChanged) FitBottom(); };
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) => { history.LetGo(DateTime.UtcNow); GiveBack(); }), true);
        foreach (var panel in new[] { Chooser, PlacesPanel, Naming, ShapePanel }) panel.Closed += (_, _) =>
        {
            if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) panel.PlacementTarget?.Focus(); else GiveBack();
        };
        // the choices of an outfit wait for the list to close. With the arrow keys and with letters it never opens
        Side.KeyUp += (_, e) =>
        {
            if (e.OriginalSource is ComboBox { IsDropDownOpen: false, DataContext: Dyeing or Group } && Outfitted() != dressed) Dress();
        };
        // a list of looks would wear one after the other
        Designs.PreviewKeyDown += (_, e) =>
        {
            if (Designs.IsDropDownOpen || e.Key is Key.Tab or Key.Escape or Key.LeftShift or Key.RightShift) return;
            e.Handled = true;
            Designs.IsDropDownOpen = e.Key is Key.Up or Key.Down or Key.Enter or Key.Space or Key.F4 or Key.System;
        };
    }

    // ---- focus ------------------------------------------------------------------------

    /// <summary>After a click the character gets her keys back. Who goes through the window with the Tab key keeps the place.</summary>
    void GiveBack() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) return;
        // an open menu has the keyboard itself, and closes without it
        if (Keyboard.FocusedElement is null or Window or ComboBoxItem or ListBoxItem or MenuItem or MenuBase or ComboBox { IsDropDownOpen: true } or TextBox { IsMouseOver: true }) return;
        if (Naming.IsOpen || Chooser.IsOpen) return;
        Keyboard.ClearFocus();
    });

    /// <summary>A wheel turned over a closed list scrolls the page, and changes nothing.</summary>
    static void KeepWheel(ScrollViewer page) => page.PreviewMouseWheel += (_, e) =>
    {
        for (var at = e.OriginalSource as DependencyObject; at != null && at != page; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is not ComboBox box) continue;
            if (box.IsDropDownOpen) return;
            e.Handled = true;
            page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta / 2.5);
            return;
        }
    };

    // ---- menus --------------------------------------------------------------------------

    static MenuItem Item(string text, Action act, string hint = "", bool on = false, bool can = true)
    {
        var item = new MenuItem { Header = text.Replace("_", "__"), ToolTip = hint == "" ? null : hint, IsChecked = on, IsEnabled = can };
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += (_, _) => act();
        return item;
    }

    void Open(UIElement at, params object?[] items)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom, MaxHeight = 640 };
        foreach (object item in items.OfType<object>()) menu.Items.Add(item);
        menu.Closed += (_, _) => GiveBack();
        menu.IsOpen = true;
    }

    /// <summary>Opens a panel at a button. Who pressed that with a key goes on in the panel.</summary>
    static void OpenPanel(Popup panel, UIElement at)
    {
        panel.PlacementTarget = at;
        panel.IsOpen = true;
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) panel.Child.MoveFocus(new(FocusNavigationDirection.First));
    }

    Func<string, (string Says, string Button)> judge = _ => ("", "");
    Action<string> named = _ => { };

    /// <summary>Asks for a name, below what was clicked.</summary>
    /// <param name="says">What there is to say about a name, and the button's word. Without a word it can't be used.</param>
    void AskName(UIElement at, string title, string text, Func<string, (string Says, string Button)> says, Action<string> done) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        (judge, named) = (says, done);
        NamingTitle.Text = title;
        NamingDone.Content = "Save";
        NamingText.Text = text;
        OnNamingText();
        Naming.PlacementTarget = at;
        Naming.IsOpen = true;
        NamingText.Focus();
        NamingText.SelectAll();
    });

    void OnNamingText(object? sender = null, TextChangedEventArgs? e = null)
    {
        string name = NamingText.Text.Trim();
        var (says, button) = name == "" ? ("", "") : judge(name);
        NamingSays.Text = says;
        NamingDone.IsEnabled = button != "";
        if (button != "") NamingDone.Content = button;
    }

    void OnNamingKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Naming.IsOpen = false;
        else if (e.Key == Key.Enter && NamingDone.IsEnabled) OnNamed();
        else return;
        e.Handled = true;
    }

    void OnNamed(object? sender = null, RoutedEventArgs? e = null)
    {
        Naming.IsOpen = false;
        named(NamingText.Text.Trim());
    }

    // ---- the panel ---------------------------------------------------------------------

    void OnTab(object sender, RoutedEventArgs e)
    {
        int tab = TabRow.Children.IndexOf((UIElement)sender);
        for (int i = 0; i < Sections.Children.Count; i++) Sections.Children[i].Visibility = i == tab ? Visibility.Visible : Visibility.Collapsed;
        saved.Tab = tab;
        if (tab == 2) ShowPlaces();
    }

    void OpenTab(int tab) => ((RadioButton)TabRow.Children[tab]).IsChecked = true;

    void OnFold(object sender, RoutedEventArgs e) => SetFolded(!saved.Folded);

    void OnUnfold(object sender, RoutedEventArgs e)
    {
        OpenTab(((Panel)((FrameworkElement)sender).Parent).Children.IndexOf((UIElement)sender));
        SetFolded(false);
    }

    void OnShortVersion(object sender, RoutedEventArgs e) => SetFolded(false);

    /// <summary>In one step: with each new size of the picture the engine has to begin anew.</summary>
    void SetFolded(bool on)
    {
        Line.ClosePanel();
        saved.Folded = on;
        (Side.Visibility, Strip.Visibility) = on ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
        Fold.ToolTip = on ? "Unfold the panel" : "Fold the panel";
        System.Windows.Automation.AutomationProperties.SetName(Fold, (string)Fold.ToolTip);
    }

    void ShowVersion()
    {
        ShortVersion.Visibility = Line.Short == "" ? Visibility.Collapsed : Visibility.Visible;
        VersionText.Text = Line.Short;
        VersionDot.Visibility = Line.Calls == null ? Visibility.Collapsed : Visibility.Visible;
        VersionDot.Fill = Line.Calls;
        ShortVersion.ToolTip = Line.Calls == null ? null : "There is something to say about updates";
        System.Windows.Automation.AutomationProperties.SetName(ShortVersion, Line.Short + (Line.Calls == null ? "" : ", there is something to say about updates"));
    }

    // ---- what is on, whichever section is open ------------------------------------------------

    readonly record struct Change(string Text, string Short, Action Undo);
    List<Change> changes = [];

    /// <summary>Shows her pose, her wetness and all that is on and could be forgotten.</summary>
    void ShowState()
    {
        int posed = Array.FindIndex(Poses.All, p => Pose.Command(p.Turns) == pose), soaked = Array.FindIndex(Wetness.All, w => w.Command == wet);
        PosePicks.Show(posed, posed < 0 ? "Your own" : PoseName(Poses.All[posed]));
        WetPicks.Show(soaked, "Set by hand");
        Materials.Value = (int)display;
        Track();

        List<Change> now = [];
        if (away is { } gone) now.Add(new(gone.Why, place.Name == "Stripes" ? "Surface" : "Check", () => _ = ComeBack()));
        if (posed != 0) now.Add(new(posed < 0 ? "Your own pose" : PoseName(Poses.All[posed]), "Pose", () => TakePose(Poses.All[0])));
        if (soaked != 0) now.Add(new(soaked < 0 ? "Wet" : Wetness.All[soaked].Name, "Wet", () => TakeWet(Wetness.Dry)));
        if (preview != null) now.Add(new($"Body: {preview.Name}", "Body", () => Bodies.SelectedIndex = 0));
        if (display != Display.Real && away?.How.Materials is null or (int)Display.Mirror) now.Add(new(DisplayName(display), display == Display.Parts ? "Colours" : DisplayName(display), () => { display = Display.Real; Dress(); }));
        if (meshView?.Hidden.Count is > 0 and var hidden) now.Add(new(hidden == 1 ? "1 part hidden" : $"{hidden} parts hidden", "Hidden", () => { meshView = null; Dress(); }));
        if (!now.Select(c => c.Text).SequenceEqual(changes.Select(c => c.Text))) { changes = now; FitBottom(); }
        else changes = now;

        var old = Worn.Count == 0 ? null : outfits.FirstOrDefault(o => o.Worn && o.Earlier);
        over.Named(old?.Previous is { } shown ? $"Previous version, {shown.SourceTime.ToLocalTime():t}" : "");
        ShowCheck();
    }

    static string DisplayName(Display display) => display switch { Display.Parts => "Part colours", Display.Grey => "Plain grey", Display.Mirror => "Mirror", _ => "Real" };

    Button Chip(Change change, bool brief)
    {
        var chip = new Button { Content = brief ? change.Short : change.Text, Style = (Style)FindResource("Chip"), ToolTip = $"{change.Text}. Click to undo it" };
        System.Windows.Automation.AutomationProperties.SetName(chip, $"Undo: {change.Text}");
        chip.Click += (_, _) => changes.Find(c => c.Text == change.Text).Undo?.Invoke();
        return chip;
    }

    static double Wide(UIElement part)
    {
        part.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return part.DesiredSize.Width;
    }

    /// <summary>The bar below the picture says as much as it has room for, and always leaves some for the timeline.</summary>
    void FitBottom()
    {
        if (BottomBar.ActualWidth == 0) return;
        double room = BottomBar.ActualWidth - new FrameworkElement[] { Pause, Back, Next, Motions, Speed }.Sum(p => p.Width + p.Margin.Left + p.Margin.Right);
        for (int level = 0; ; level++)
        {
            Chips.Children.Clear();
            if (changes.Count == 0 || level < 2 || level < 3 && changes.Count == 1) foreach (var change in changes) Chips.Children.Add(Chip(change, level > 0));
            else
            {
                var all = new Button { Content = changes.Count == 1 ? "1 change" : $"{changes.Count} changes", Style = (Style)FindResource("Framed"), FontSize = 13, Padding = new(10, 0, 10, 0), Margin = new(0, 0, 6, 0), ToolTip = string.Join(", ", changes.Select(c => c.Text)) };
                all.Click += (_, _) => Open(all, [.. changes.Select(c => (object?)Item($"Undo: {c.Text}", c.Undo)), new Separator(), Item("Undo all", UndoAll)]);
                Chips.Children.Add(all);
            }
            FrameLabel.Visibility = level < 3 ? Visibility.Visible : Visibility.Collapsed;
            if (level == 3 || Wide(Chips) + (level < 3 ? 100 : 0) + new[] { 160, 120, 100, 60 }[level] <= room) return;
        }
    }

    /// <summary>Coming back from a check puts the rest back as it was before, so that goes first, and what is still on after it.</summary>
    async void UndoAll()
    {
        if (away != null) await ComeBack();
        foreach (var change in changes.ToList()) change.Undo();
    }

    /// <summary>The bar above the picture: with less room the words of the button go first, then the rows become lists.</summary>
    void FitTop()
    {
        if (TopBar.ActualWidth == 0) return;
        for (int level = 0; level < 4; level++)
        {
            SaveWords.Visibility = level == 0 ? Visibility.Visible : Visibility.Collapsed;
            (NearPicks.Narrow, SidePicks.Narrow) = (level > 1, level > 2);
            if (TopBar.Children.OfType<FrameworkElement>().Sum(Wide) + 8 <= TopBar.ActualWidth) return;
        }
    }

    // ---- views ------------------------------------------------------------------------

    // Those after the feet are in My views, and in the bar only while they are on
    const int Feet = 4;
    static readonly string[] Nears = ["Full", "Face", "Chest", "Hips", "Feet", "Left foot", "Right foot", "Wide", "Low"], Yaws = ["", "1.5708", "3.4", "4.7124"];
    int side, near, viewed;
    bool? longLens;                     // whether someone chose the long lens. Until then each view has its own
    (int Side, int Near)? marked;       // the view that was chosen, until someone turns the camera
    CameraPose? settled;                // where the camera is then

    /// <summary>Seated, all of the character is lower, and the camera goes along.</summary>
    bool Sinks(Shot shot) => !shot.Stays && Motions.SelectedItem is Motion { Kind: "Sitting" };

    static Shot ShotOf(int part) => Lists.Shots.First(s => s.Name == Nears[part]);
    double? LensOf(Shot shot) => shot.Stays ? shot.Lens : longLens switch { true => shot.Lens ?? Lens.Long, false => null, _ => shot.Lens };

    void ShowSide(int from, int part)
    {
        (side, near) = (from, part);
        var chosen = ShotOf(part);
        string[] shot = chosen.View.Split(' ');
        if (from > 0) shot[0] = Yaws[from];
        int wearer = preview == null ? 0 : GearTables.RaceCode(preview.Bytes);
        string view = wearer != 0 && part == 0 ? RacePreview.FullView(shot[0], wearer, desktop: true) : string.Join(' ', shot);
        string along = chosen.Along != "" ? $" follow {chosen.Along}" : Sinks(chosen) ? " follow" : "";
        string command = part == 1 && wearer is 1001 or 1601
            ? Pictures.FaceView("view " + view + " follow", wearer, null)
            : "view " + view + along;
        Send(Lens.Through(command, LensOf(chosen)));
        Mark((from, part));
    }

    /// <summary>The same view through the long lens or the usual one, from as far away as shows as much.</summary>
    void TakeLens(bool longer)
    {
        // Only the views of a foot have one that can be turned off. Without it they stay so, and elsewhere there is nothing to remember
        longLens = longer ? true : ShotOf(near) is { Lens: not null, Stays: false } ? false : null;
        Send(longer ? FormattableString.Invariant($"lens {Lens.Long * Math.PI / 180:R}") : "lens");
        settled = null;         // it is the same view, so the bar goes on naming it
        viewed++;
    }

    void Mark((int Side, int Near)? view)
    {
        viewed++;
        (marked, settled) = (view, null);
        SidePicks.Value = view?.Side;
        bool foot = NearPicks.Value > Feet;
        NearPicks.Show(view?.Near, view?.Near > Feet ? Nears[view.Value.Near] : "");
        if (foot != NearPicks.Value > Feet) FitTop();
        over.Ring("");
    }

    /// <summary>Once someone turned or moved the camera, she isn't seen from the front any more, and the bar shouldn't say so.</summary>
    async Task WatchView()
    {
        if (marked == null) return;
        int mine = viewed;
        CameraPose now;
        try { now = CameraPose.Read(await engine.Ask("camera")); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException) { return; }
        if (mine != viewed || !ready) return;
        if (settled == null) settled = now;
        else if (!Same(settled, now)) Mark(null);
    }

    static bool Same(CameraPose one, CameraPose other) => one.Follow == other.Follow && one.Foot == other.Foot && Math.Abs((one.Lens ?? Lens.Usual) - (other.Lens ?? Lens.Usual)) <= .05 && Math.Abs(one.Yaw - other.Yaw) + Math.Abs(one.Pitch - other.Pitch) <= .05 &&
        Math.Abs(one.Distance - other.Distance) + Math.Abs(one.X - other.X) + Math.Abs(one.Y - other.Y) + Math.Abs(one.Z - other.Z) <= 1;

    void ShowCamera(CameraPose view) { Send(view.Command()); Mark(null); }

    /// <summary>Someone clicked in the picture or turned the wheel.</summary>
    void Used()
    {
        over.Ring("");
        if (Keyboard.FocusedElement != null) Keyboard.ClearFocus();
        foreach (var panel in new[] { Chooser, PlacesPanel, Naming, ShapePanel }) panel.IsOpen = false;
    }

    async void OnMyViews(object sender, RoutedEventArgs e)
    {
        double lens;
        try { lens = CameraPose.Read(await Ask("camera")).Lens ?? Lens.Usual; }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or ArgumentException or FormatException) { return; }       // the engine is gone
        if (!ready || working) return;
        var shoulders = Lists.Shots.First(s => s.Name == "Shoulders");
        bool own = Lens.Stays(lens), longer = lens < Lens.Usual - 1 && !own;
        const string Foot = "Stays on this foot in every pose. Front, Left, Back and Right go around it";
        var items = new List<object?>
        {
            Item("Left foot", () => ShowSide(side, Feet + 1), Foot), Item("Right foot", () => ShowSide(side, Feet + 2), Foot),
            Item("Shoulders", () => { Send(Lens.Through("view " + shoulders.View, LensOf(shoulders))); Mark(null); }),
            Item("Wide", () => ShowSide(side, Feet + 3), "The whole character with much of the place around. Front, Left, Back and Right keep it"),
            Item("Low", () => ShowSide(side, Feet + 4), "The whole character from near the ground, as tall as in a fashion photo. A polished floor or a pool shows the place a second time"),
            new Separator(),
            Item("Long lens", () => TakeLens(!longer), own ? $"{(ShotOf(near).Stays ? Nears[near] : "This view")} has a lens of its own" : "Shows as much from further away. What is near the camera, such as the tip of a shoe, then isn't drawn larger than the rest", longer, !own),
        };
        if (saved.Cameras.Count > 0) items.Add(new Separator());
        foreach (var (name, view) in saved.Cameras.OrderBy(c => c.Key, StringComparer.CurrentCultureIgnoreCase)) items.Add(Item(name, () => ShowCamera(view)));
        items.AddRange([new Separator(), Item("Keep this view…", KeepView), Item("Set exactly…", SetExactly, "Angles and distances in numbers. Views are deleted there too")]);
        Open(MyViews, [.. items]);
    }

    void KeepView() => AskName(MyViews, "Keep this view", "", name =>
    {
        try { CameraPose.ValidateName(name); }
        catch (ArgumentException) { return ("At most 48 letters, without \\ / : * ? \" < > |, and no full stop at the end.", ""); }
        return saved.Cameras.ContainsKey(name) ? ("Takes the place of the one with this name.", "Replace") : ("", "Keep");
    }, async name =>
    {
        try { saved.Cameras[name] = CameraPose.Read(await Ask("camera")); Save(); }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or ArgumentException) { MessageBox.Show(this, ex.Message, "Keep this view"); return; }
        over.Notice($"{name} is in My views");
    });

    async void SetExactly()
    {
        if (!ready || working) return;
        PauseSweep();
        try
        {
            var current = CameraPose.Read(await Ask("camera"));
            var dialog = new CameraEditor(current, saved.Cameras, view => Send(view.Command())) { Owner = this };
            if (dialog.ShowDialog() != true) Send(current.Command());
            else { saved.Cameras = dialog.Presets; Mark(null); Save(); }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Set the view exactly"); }
    }

    // ---- the picture ------------------------------------------------------------------------

    double? Ratio => saved.Shape switch { PictureShape.Portrait => 4 / 5.0, PictureShape.Square => 1, PictureShape.Wide => 16 / 9.0, _ => null };

    /// <summary>The picture has the shape it is saved in, so that everybody sees what they get.</summary>
    void OnStage(object? sender = null, SizeChangedEventArgs? e = null)
    {
        double w = Stage.ActualWidth, h = Stage.ActualHeight, dot = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.M11 ?? 1;
        if (Ratio is { } ratio && h > 0) { if (w > h * ratio) w = h * ratio; else h = w / ratio; }
        (View.Width, View.Height) = there ? (Math.Round(w / dot) * dot, Math.Round(h / dot) * dot) : (0, 0);
    }

    void ShowPicture(bool on)
    {
        there = on;
        OnStage();
        TopBar.IsEnabled = BottomBar.IsEnabled = on && !working;
        over.On = on;
        if (on && !saved.KnowsKeys) ShowHint();
        ShowCheck();
    }

    /// <summary>More dots than this need more memory than many graphics cards have.</summary>
    const int MostDots = 33_300_000;

    /// <summary>The size of the saved picture, for as much larger as was chosen and as is possible.</summary>
    (int Width, int Height, int Times) Size()
    {
        var (w, h) = View.Dots;
        int times = saved.Times;
        while (times > 1 && ((long)w * h * times * times > (place.Set?.MostDots ?? MostDots) || Math.Max(w, h) * times > 16384)) times--;
        return (w * times, h * times, times);
    }

    void ShowSize()
    {
        var (w, h, times) = Size();
        SizeSays.Text = w == 0 ? "" : $"{w} × {h} dots" + (times < saved.Times ? $". More than {times}× is too large here" : "");
    }

    void OnSaveShape(object sender, RoutedEventArgs e)
    {
        OpenPanel(ShapePanel, SaveShape);
    }

    static string PictureFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AetherFrame");

    void OnOpenPictures(object sender, RoutedEventArgs e)
    {
        ShapePanel.IsOpen = false;
        Process.Start(new ProcessStartInfo(Directory.CreateDirectory(PictureFolder).FullName) { UseShellExecute = true });
    }

    void OnSavePicture(object sender, RoutedEventArgs e) => SavePictureNow();

    bool saving;

    /// <summary>Saves what the picture shows, without the hints that lie on it.</summary>
    async void SavePictureNow()
    {
        if (!ready || !there || working || saving) return;
        saving = true;
        SavePicture.IsEnabled = SaveShape.IsEnabled = false;
        ShapePanel.IsOpen = false;
        string temp = Path.Combine(Path.GetTempPath(), $"AetherFrame-{Guid.NewGuid():N}.bmp");
        bool held = !paused || rotation.IsRunning;
        var (w, h, times) = Size();
        try
        {
            if (rotation.IsRunning) { PauseSweep(); ShowCheck(); held = false; }
            if (held) await Ask("pause 1");
            if (times > 1)
            {
                View.Enlarge(w, h);
                await Sized(w, h);
            }
            await Ask("picture " + temp);
            Restore();
            string file = PictureFile();
            await Task.Run(() => WritePicture(temp, file));
            over.Notice("Saved in your Pictures folder, AetherFrame", "Show it", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException or ArgumentException or OutOfMemoryException)
        {
            Restore();
            MessageBox.Show(this, $"The picture can't be saved.\n\n{ex.Message}", "Save picture");
        }
        finally
        {
            File.Delete(temp);
            saving = false;
            SavePicture.IsEnabled = SaveShape.IsEnabled = true;
        }

        void Restore()
        {
            if (times > 1) View.Enlarge(0, 0);
            if (held && !paused) Send("pause 0");
            held = false;
            times = 1;
        }
    }

    /// <summary>Waits until the engine makes its pictures in this size. It begins anew with each, which takes a moment.</summary>
    async Task Sized(int w, int h)
    {
        for (int tries = 200; await Ask("size") != $"{w} {h}"; tries--)
        {
            if (tries == 0) throw new IOException("The graphics card doesn't make a picture that large. Choose a smaller size.");
            await Task.Delay(50);
        }
    }

    /// <summary>A name that says what she wears and when it was.</summary>
    string PictureFile()
    {
        string worn = Worn.LastOrDefault()?.Name ?? (Looks.SelectedItem as Appearance)?.Name ?? "";
        worn = string.Concat(worn.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c)).Trim(' ', '.');
        if (worn.Length > 60) worn = worn[..60].Trim(' ', '.');
        string name = $"{(worn == "" ? "AetherFrame" : worn)} {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
        Directory.CreateDirectory(PictureFolder);
        string file = Path.Combine(PictureFolder, name + ".png");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(PictureFolder, $"{name} {i}.png");
        return file;
    }

    static void WritePicture(string bitmap, string file)
    {
        BitmapSource picture;
        using (var from = File.OpenRead(bitmap)) picture = BitmapDecoder.Create(from, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (picture.Format != PixelFormats.Bgr24) picture = new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0);     // the fourth byte says nothing
        string half = file + ".part";
        using (var to = File.Create(half)) new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(to);
        File.Move(half, file);
    }

    // ---- full screen ------------------------------------------------------------------------

    void OnFullScreen(object sender, RoutedEventArgs e) => ShowFull(true);

    void ShowFull(bool on)
    {
        if (on == (WindowStyle == WindowStyle.None) || on && (!there || working)) return;
        Line.ClosePanel();
        if (on) before = WindowState;
        TopBar.Visibility = BottomBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) Side.Visibility = Strip.Visibility = Visibility.Collapsed; else SetFolded(saved.Folded);
        WindowState = WindowState.Normal;       // a window that is already maximised would leave room for the taskbar
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;        // with a border to drag, it would reach past the screen
        WindowState = on ? WindowState.Maximized : before;
        if (on) over.Notice("Escape leaves full screen", seconds: 4); else over.Notice(null);
    }

    // ---- hints --------------------------------------------------------------------------------

    [DllImport("user32")] static extern uint MapVirtualKeyW(uint code, uint how);

    /// <summary>What is printed on the key at a place, on the keyboard in use.</summary>
    static string KeyAt(int place) => MapVirtualKeyW(MapVirtualKeyW((uint)place, 3), 2) is > 32 and var letter ? $"{(char)(letter & 0x7FFF)}" : "?";
    static string Walking => string.Join(' ', new[] { 0x11, 0x1E, 0x1F, 0x20 }.Select(KeyAt));

    void ShowHint()
    {
        var text = new TextBlock { FontSize = 14, LineHeight = 22, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 18, 0) };
        foreach (var (what, does) in new[] { ("Drag", "turns the camera"), ("Right-drag", "moves the camera"), ("Wheel", "zooms"), (Walking, "moves the character") })
        {
            if (text.Inlines.Count > 0) text.Inlines.Add(new Run("   ·   ") { Foreground = (Brush)FindResource("Dim") });
            text.Inlines.Add(new Run(what) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new Run(" " + does));
        }
        var done = new Button { Content = "Got it", Style = (Style)FindResource("Framed"), Padding = new(14, 0, 14, 0) };
        done.Click += (_, _) => PutHintAway();
        DockPanel.SetDock(done, Dock.Right);
        over.Hint(new DockPanel { Children = { done, text } });
    }

    void PutHintAway()
    {
        over.Hint(null);
        if (saved.KnowsKeys) return;
        saved.KnowsKeys = true;
        Save();
    }

    /// <summary>All that the mouse and the keys do in the picture.</summary>
    void OnHelp(object sender, RoutedEventArgs e)
    {
        if (over.HintShown && saved.KnowsKeys) { over.Hint(null); return; }
        saved.KnowsKeys = true;
        var rows = new Grid { Margin = new(0, 4, 8, 0) };
        rows.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new());
        foreach (var (what, does) in new[]
        {
            ("Drag", "Turn the camera around the character"), ("Right-drag", "Move the camera"), ("Wheel", "Zoom in and out"),
            (Walking, "Move and turn the character"), ($"{KeyAt(0x10)} {KeyAt(0x12)}", "Step to the side"), ("Space", "Jump"), ("/ on the number pad", "Walk or run"),
            ("L", "Ray-traced light on or off"), ("Ctrl+S", "Save the picture"), ("Ctrl+Z", "Undo the last change, and those before it"), ("Ctrl+Y", "Do it again"), ("F11", "Full screen, and back"),
        })
        {
            int row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new());
            foreach (var (text, column) in new[] { (what, 0), (does, 1) })
            {
                var words = new TextBlock { Text = text, FontSize = 14, LineHeight = 24, Foreground = Brushes.White, FontWeight = column == 0 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(0, 0, column == 0 ? 24 : 0, 0) };
                Grid.SetRow(words, row);
                Grid.SetColumn(words, column);
                rows.Children.Add(words);
            }
        }
        var close = new Button { Content = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource("IconCross") }, Style = (Style)FindResource("Quiet"), VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => PutHintAway();
        DockPanel.SetDock(close, Dock.Right);
        over.Hint(new DockPanel { Children = { close, new StackPanel { Children = { new TextBlock { Text = "Mouse and keys", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }, rows } } } });
        Save();
    }
}
