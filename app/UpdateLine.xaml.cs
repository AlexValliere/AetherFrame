using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static AetherFrame.UpdateFlow;
using static AetherFrame.UpdateParts;

namespace AetherFrame;

/// <summary>The line at the bottom left: which version this is, and all there is to say about the next one. Its panel opens beside it, over the picture.</summary>
public partial class UpdateLine : UserControl
{
    UpdateFlow? flow;
    string[] fresh = [];        // what is new since the version that ran before this one
    string arrived = "";        // what to say after an update
    bool broken;
    string shown = "";          // what the panel has now
    TextBlock? doing, got;      // in the panel: getting or checking it, and how much is here
    ProgressBar? bar;
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(100) };       // while the panel is open

    string meaning = "";        // what the line's button does now
    string? meant;              // and what it did when it was pressed
    string first = "";          // the first button of the panel
    long turned, filled;        // when those two last became something else

    /// <summary>Whether someone went on elsewhere, in another window or another program.</summary>
    public Func<bool> Left { get; set; } = () => false;

    public UpdateLine()
    {
        InitializeComponent();
        Bar.Background = Teal;
        Panel.PlacementTarget = Line;
        Panel.Placement = PlacementMode.Custom;
        Panel.CustomPopupPlacementCallback = (size, line, _) => [new(new(line.Width * (1 + 22 / Line.ActualWidth), line.Height - size.Height), PopupPrimaryAxis.None)];
        // The panel belongs to what is on screen now. A studio that someone works in, or leaves, never restarts by itself.
        watch.Tick += (_, _) => { if (Left()) ClosePanel(); };
        Guard(Line, () => turned);
        Guard(Panel.Child, () => filled);
        Line.MouseLeftButtonUp += (_, _) => { if (meant != null && !Act.IsMouseOver) Toggle(); meant = null; };
        Line.KeyDown += (_, e) => { if (e.Key == Key.Enter && e.OriginalSource == Line) { e.Handled = true; Toggle(); } };
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } window) return;
            window.LocationChanged += (_, _) => ClosePanel();
            window.SizeChanged += (_, _) => ClosePanel();
            window.PreviewMouseDown += (_, _) => { if (!Line.IsMouseOver && !Panel.Child.IsMouseOver) ClosePanel(); };
        };
    }

    /// <summary>A click is for what was there when someone aimed. When that has just changed, it does nothing, and so does the second one of a double-click, or a key held down.</summary>
    void Guard(UIElement part, Func<long> changed)
    {
        bool Early() => Environment.TickCount64 - changed() < 500;
        part.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = Early(); meant = e.Handled || part != Line ? null : meaning; };
        part.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = e.IsRepeat || Early();
            if (!e.IsRepeat) meant = e.Handled || part != Line ? null : meaning;
        };
    }

    /// <summary>Shows an update from now on.</summary>
    /// <param name="arrived">What to say when this version has just been put in place, or nothing.</param>
    /// <param name="fresh">What it brought.</param>
    public void Follow(UpdateFlow? next, string arrived = "", string[]? fresh = null)
    {
        if (flow != null) { flow.Changed -= Show; flow.Awaited = () => false; }
        (flow, this.arrived, this.fresh, broken) = (next, arrived, fresh ?? [], false);
        ClosePanel();
        Visibility = flow == null ? Visibility.Collapsed : Visibility.Visible;
        if (flow == null) { Calls = null; Said?.Invoke(); return; }
        flow.Changed += Show;
        flow.Awaited = () => Panel.IsOpen && !Left();
        Show();
    }

    /// <summary>Whether this version's engine doesn't start.</summary>
    public bool Broken { set { broken = value; Show(); } }

    /// <summary>What the folded panel says instead of the line: the version, and a dot when there is something to do.</summary>
    public string Short => flow == null ? "" : $"Version {flow.Current}";
    public Brush? Calls { get; private set; }
    public event Action? Said;

    public string[] News => fresh;
    public bool PanelIsOpen => Panel.IsOpen;

    public void ClosePanel()
    {
        if (!Panel.IsOpen) return;
        Panel.IsOpen = false;
        watch.Stop();
        Keyboard.ClearFocus();      // the character gets her keys back
    }

    void OpenPanel()
    {
        Show();
        if (Inside.Children.Count == 0) return;
        Panel.IsOpen = true;
        watch.Start();
        Panel.Child.MoveFocus(new(FocusNavigationDirection.First));
        if (flow!.Now == Step.Ready && flow.Busy) flow.Await();
    }

    // ---- the line -------------------------------------------------------------------

    enum Sign { None, Dot, Done, Warning }
    static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xF2, 0xC4, 0x6D));

    Action act = () => { };

    void Say(string main, string sub, Sign sign = Sign.None, double? done = null)
    {
        Sub.Text = sub;
        if (Main.Text != main)
        {
            Main.Text = main;
            UIElementAutomationPeer.FromElement(Main)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);        // for who can't see it
        }
        Mark.Visibility = sign == Sign.None ? Visibility.Collapsed : Visibility.Visible;
        (Mark.Text, Mark.Foreground, Mark.FontSize) = sign switch { Sign.Dot => ("\uE91F", Teal, 9), Sign.Done => ("\uE73E", Teal, 16), _ => ("\uE7BA", Amber, 16) };
        Track.Visibility = done == null ? Visibility.Collapsed : Visibility.Visible;
        Bar.Width = Math.Max(0, (done ?? 0) * Track.ActualWidth);
        Calls = sign is Sign.Dot or Sign.Warning ? Mark.Foreground : null;
        Said?.Invoke();
    }

    /// <param name="name">What a sign does, for the tooltip and for who can't see it. Nothing for a button with words.</param>
    void Offer(string text, Action what, bool accent = false, string name = "")
    {
        string says = name == "" ? text : name;
        if (says != meaning) (meaning, turned) = (says, Environment.TickCount64);
        act = what;
        Act.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        if (!Equals(Act.Content, text)) Act.Content = text;
        Act.ToolTip = name == "" ? null : name;
        System.Windows.Automation.AutomationProperties.SetName(Act, says);
        if (name == "") Act.ClearValue(FontFamilyProperty); else Act.FontFamily = Mark.FontFamily;
        Act.SetResourceReference(StyleProperty, accent ? "AccentButtonStyle" : typeof(Button));
    }

    void OnAct(object sender, RoutedEventArgs e)
    {
        bool another = meant != null && meant != meaning;       // it changed while the button was held down
        meant = null;
        if (!another) act();
    }

    void Toggle()
    {
        turned = Environment.TickCount64;
        if (Panel.IsOpen) ClosePanel(); else OpenPanel();
    }

    const string LookAgain = "\uE72C", Cross = "\uE711";

    string Much => flow!.Stopping ? "Stopping…" : flow.Now == Step.Trying ? "Almost ready" : Updates.Size((long)(flow.Done * flow.Bytes), flow.Bytes);
    string This => $"AetherFrame {flow!.Current}";
    string Files => flow!.Missing == 1 ? "1 file is missing" : $"{flow.Missing} files are missing";
    string Next => flow!.Release!.Version;
    string Doing => (flow!.Now == Step.Trying ? "Checking " : "Getting ") + (flow.Repairs ? "the files" : $"version {Next}");

    void Show()
    {
        if (flow == null) return;
        string size = Updates.Size(flow.Bytes);
        switch (flow.Now)
        {
            case Step.Found when flow.Repairs: Say(Files, $"{size} to download", Sign.Warning); Offer("Repair…", Toggle); break;
            case Step.Found when flow.LeftOut: Say(This, $"Version {Next} is left out"); Offer("Update…", Toggle); break;
            case Step.Found: Say($"Version {Next} is here", $"{size} to download", Sign.Dot); Offer("Update…", Toggle); break;
            case Step.Loading: Say(Doing, Much, done: flow.Done); Offer(Cross, flow.Cancel, name: "Cancel the update"); break;
            case Step.Trying: Say(Doing, Much, done: 1); Offer(Cross, flow.Cancel, name: "Cancel the update"); break;
            case Step.Ready when flow.Busy: Say(flow.Repairs ? "The files are ready" : $"Version {Next} is ready", "Pictures are being taken", Sign.Dot); Offer("Details…", Toggle); break;
            case Step.Ready: Say(flow.Repairs ? "The files are ready" : $"Version {Next} is ready", "Or next time you open it", Sign.Dot); Offer("Restart", () => _ = flow.Restart(), accent: true); break;
            case Step.Restarting: Say("Restarting…", "The studio opens again by itself"); Offer("", () => { }); break;
            case Step.Failed: Say("The update stopped", "Nothing has changed", Sign.Warning); Offer("Details…", Toggle); break;
            case var _ when broken: Say(This, "The engine doesn't start", Sign.Warning); Offer("", () => { }); break;
            case var _ when arrived != "": Say(arrived, flow.Now switch { Step.Newest => "The newest version", Step.Looking => "Looking further…", _ => "Couldn't look further" }, Sign.Done); Offer(fresh.Length > 0 ? "What's new" : "", Toggle); break;
            case Step.Looking: Say(This, "Looking for a new version…"); Offer("", () => { }); break;
            case Step.Unknown: Say(This, "Couldn't look for a new version"); Offer(LookAgain, () => _ = flow.Look(), name: "Look again"); break;
            default: Say(This, "You have the newest version"); Offer(LookAgain, () => _ = flow.Look(), name: "Look for a new version"); break;
        }
        ShowPanel(size);
    }

    // ---- the panel --------------------------------------------------------------------

    void ShowPanel(string size)
    {
        bool trying = flow!.Now == Step.Trying;       // looks as before, so that nobody misses Cancel when it begins
        string now = $"{(trying ? Step.Loading : flow.Now)} {flow.Busy} {flow.LeftOut} {flow.Release?.Version} {flow.Bytes} {broken}";
        if (now != shown)
        {
            shown = now;
            bool focused = Panel.Child.IsKeyboardFocusWithin;
            (doing, got, bar) = (null, null, null);
            Inside.Children.Clear();
            Fill(Inside, 14, Contents(size));
            string leading = Inside.Children.OfType<WrapPanel>().SelectMany(row => row.Children.OfType<Button>()).FirstOrDefault()?.Content as string ?? "";
            if (leading != first) (first, filled) = (leading, Environment.TickCount64);
            if (Inside.Children.Count == 0) ClosePanel();
            else if (focused) Dispatcher.BeginInvoke(() => Panel.Child.MoveFocus(new(FocusNavigationDirection.First)), DispatcherPriority.Input);
        }
        Line.Focusable = Inside.Children.Count > 0;
        Line.Cursor = Line.Focusable ? Cursors.Hand : null;
        if (doing == null) return;
        (doing.Text, got!.Text) = (Doing, Much);
        (bar!.Value, bar.IsIndeterminate) = (flow.Done, trying);
    }

    const string Stays = "Your outfits, saved looks and settings stay, and the character comes back with the same pose, light and view.";

    UIElement?[] Contents(string size)
    {
        var f = flow!;
        string have = $"You have {f.Current}", still = $"Nothing has changed. You still have {f.Current}";
        Button Later(string text = "Not now") => Button(text, ClosePanel);
        switch (f.Now)
        {
            case Step.Found when f.Repairs:
                return [Head(Files, This), Text($"A virus scanner may have removed {(f.Missing == 1 ? "it" : "them")}. AetherFrame can bring {(f.Missing == 1 ? "it" : "them")} back. It downloads {size}, then closes and opens again by itself."), Text(Stays),
                    Buttons(Button("Bring back", () => _ = f.Update(), true), Later())];
            case Step.Found:
                return [Head($"Version {Next} is here", have), Notes(f.News), Rule(), Text($"It downloads {size}. Then AetherFrame closes and opens again by itself, in about half a minute."), Text(Stays),
                    Buttons(Button("Update now", () => _ = f.Update(), true), Later(), f.LeftOut ? null : Quiet($"Skip {Next}", "Says nothing more of this version. AI agents won't ask about it either", () => { f.Skip(); ClosePanel(); }))];
            case Step.Loading or Step.Trying:
                var head = Head(Doing, " ");
                (doing, got, bar) = ((TextBlock)head.Children[0], (TextBlock)head.Children[1], new() { Maximum = 1 });
                return [head, bar, Text("AetherFrame restarts when this is done. If you go on working, it waits until you click Restart."),
                    Buttons(Later("Go on working"), Quiet("Cancel", null, f.Cancel))];
            case Step.Ready when f.Busy:
                return [Head("Waiting for pictures", f.Repairs ? "The files are ready" : $"Version {Next} is ready"), Text("An AI agent is taking pictures with AetherFrame. Keep this open, and the update goes on when they are done. Or go on working and restart later."),
                    Buttons(Later("Go on working"), Quiet("Don't install", "Throws away what was downloaded", () => _ = f.Discard()))];
            case Step.Ready:
                return [Head(f.Repairs ? "The files are ready" : $"Version {Next} is ready", have), Text("Click Restart, and AetherFrame closes and opens again by itself, in about half a minute. The character comes back with the same pose, light and view."),
                    Text("Or go on working: it is put in place the next time you open AetherFrame. Your outfits, saved looks and settings stay either way."),
                    Buttons(Button("Restart", () => _ = f.Restart(), true), Later("Later"), Quiet("Don't install", "Throws away what was downloaded", () => _ = f.Discard()))];
            case Step.Restarting:
                return [Head("Restarting…", "The studio opens again by itself"), Moving()];
            case Step.Failed when f.Trouble is { } trouble:
                return [Head(trouble.Title, still), Text(trouble.Text),
                    Buttons(trouble.Help is { } page ? Button("Open Microsoft's page", () => Browse(page), true) : null, Button("Try again", () => _ = f.Update(), trouble.Help == null), Later(), trouble.Help == null ? Quiet("Copy details", "For whoever you ask for help", () => Copy($"{This} to {f.Release?.Version}", trouble)) : null)];
            case var _ when broken || fresh.Length == 0: return [];
            default:
                return [Head($"What's new in {f.Current}", arrived), Notes(fresh), Buttons(Button("Close", ClosePanel))];
        }
    }
}
