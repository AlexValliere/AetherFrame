using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AetherFrame;

/// <summary>
/// What lies on the picture: a hint, a notice, a name, a ring around a fault. The picture is the engine's own window, on which WPF
/// can't draw, so this is a see-through window that stays exactly on top of it. It belongs to the studio's window, so other programs
/// cover both, and it never takes the keyboard. Where it shows nothing, the mouse goes through to the picture.
/// </summary>
sealed class Over : Window
{
    readonly Window studio;
    readonly FrameworkElement place;
    readonly Border hint, notice, name;
    readonly Grid ring;
    readonly TextBlock ringText;
    readonly DispatcherTimer goes = new();
    Rect shown;

    /// <param name="place">Where the picture is.</param>
    public Over(Window studio, FrameworkElement place)
    {
        (this.studio, this.place) = (studio, place);
        (Title, WindowStyle, AllowsTransparency, Background, ShowInTaskbar, ShowActivated, ResizeMode) = ("", WindowStyle.None, true, null, false, false, ResizeMode.NoResize);
        (Width, Height, WindowStartupLocation, Focusable) = (10, 10, WindowStartupLocation.Manual, false);
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        Border Sheet(HorizontalAlignment side, Thickness inside) => new()
        {
            HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, Margin = new(16, 14, 16, 0), Padding = inside, CornerRadius = new(8),
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)), BorderThickness = new(1), Visibility = Visibility.Collapsed,
        };
        hint = Sheet(HorizontalAlignment.Center, new(20, 12, 12, 12));
        notice = Sheet(HorizontalAlignment.Right, new(14, 10, 10, 10));
        name = Sheet(HorizontalAlignment.Left, new(12, 7, 12, 7));
        System.Windows.Automation.AutomationProperties.SetLiveSetting(notice, System.Windows.Automation.AutomationLiveSetting.Polite);

        var orange = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x67));
        ringText = new() { FontSize = 14, Foreground = Brushes.White };
        ring = new()
        {
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Children =
            {
                new Ellipse { Width = 72, Height = 72, Stroke = Brushes.Black, StrokeThickness = 5, Opacity = .5 },
                new Ellipse { Width = 70, Height = 70, Stroke = orange, StrokeThickness = 3 },
                new Border { Child = ringText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 122, 0, 0), Padding = new(10, 5, 10, 6), CornerRadius = new(6), Background = hint.Background },
            },
        };
        Content = new Grid { Children = { ring, name, notice, hint } };

        goes.Tick += (_, _) => { if (on && !notice.IsMouseOver) Notice(null); };
        studio.LocationChanged += (_, _) => Follow();
        studio.StateChanged += (_, _) => Refresh();
        place.LayoutUpdated += (_, _) => Follow();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr me = new WindowInteropHelper(this).Handle;
        SetWindowLongPtrW(me, -20, GetWindowLongPtrW(me, -20) | 0x08000080);       // never active, and not among the windows that Alt+Tab shows
    }

    /// <summary>On a screen with another scale, Windows gives this window a size of its own.</summary>
    protected override void OnDpiChanged(DpiScale before, DpiScale now)
    {
        base.OnDpiChanged(before, now);
        Dispatcher.BeginInvoke(() => { shown = default; Follow(); });
    }

    /// <summary>Whether the picture is there. Without it, nothing lies on it.</summary>
    public bool On
    {
        get => on;
        set
        {
            on = value;
            if (on && notice.Visibility == Visibility.Visible) goes.Start();        // nobody could read it before
            Refresh();
        }
    }
    bool on;

    /// <summary>Another window of the studio that stays in front of this one.</summary>
    public Window? Behind { get; set { field = value; shown = default; Follow(); } }

    void Refresh()
    {
        bool any = on && studio.WindowState != WindowState.Minimized && new UIElement[] { hint, notice, name, ring }.Any(p => p.Visibility == Visibility.Visible);
        if (any == IsVisible) { if (any) Follow(); return; }
        if (!any) { Hide(); return; }
        Owner ??= studio;
        shown = default;
        Show();
        Follow();
    }

    /// <summary>Lies exactly on the picture, in the screen's own dots, so that it fits on every screen.</summary>
    void Follow()
    {
        if (!IsVisible || studio.WindowState == WindowState.Minimized || PresentationSource.FromVisual(place) is not { CompositionTarget: { } target }) return;
        var corner = place.PointToScreen(new());
        var size = (Vector)target.TransformToDevice.Transform(new Point(place.ActualWidth, place.ActualHeight));
        Rect now = new(Math.Round(corner.X), Math.Round(corner.Y), Math.Round(size.X), Math.Round(size.Y));
        if (now == shown || now.Width < 1 || now.Height < 1) return;
        shown = now;
        IntPtr front = Behind is { IsVisible: true } window ? new WindowInteropHelper(window).Handle : 0;
        SetWindowPos(new WindowInteropHelper(this).Handle, front, (int)now.X, (int)now.Y, (int)now.Width, (int)now.Height, front == 0 ? 0x14u : 0x10u);
        hint.MaxWidth = Math.Max(120, place.ActualWidth - 32);
    }

    static void Put(Border sheet, UIElement? what) => (sheet.Child, sheet.Visibility) = (what, what == null ? Visibility.Collapsed : Visibility.Visible);

    public bool HintShown => hint.Visibility == Visibility.Visible;
    public void Hint(UIElement? what) { Put(hint, what); Refresh(); }

    /// <summary>Says that something is done. It goes away by itself, but not from under the mouse.</summary>
    public void Notice(string? text, string button = "", Action? act = null, double seconds = 8)
    {
        goes.Stop();
        Offers = button is "Undo" or "Redo";
        if (text == null) { Put(notice, null); Refresh(); return; }
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "\uE73E", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = UpdateParts.Teal, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        row.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 6, 6, 6), MaxWidth = 340, TextWrapping = TextWrapping.Wrap });
        if (button != "")
        {
            var open = new Button { Content = button, Style = (Style)studio.FindResource("Framed"), Padding = new(12, 0, 12, 0), Margin = new(8, 0, 0, 0) };
            open.Click += (_, _) => { Notice(null); act?.Invoke(); };
            row.Children.Add(open);
            if (Offers) open.ToolTip = button == "Undo" ? "Ctrl+Z" : "Ctrl+Y";
        }
        Put(notice, row);
        Refresh();
        goes.Interval = TimeSpan.FromSeconds(seconds);
        if (on) goes.Start();
    }

    /// <summary>Whether the notice offers to take the last change back, or to do it again.</summary>
    public bool Offers { get; private set; }

    /// <summary>What the picture shows, when that isn't what everyone expects.</summary>
    public void Named(string text)
    {
        Put(name, text == "" ? null : new TextBlock { Text = text, FontSize = 14, Foreground = Brushes.White });
        Refresh();
    }

    /// <summary>A ring in the middle of the picture, where a fault has just been brought.</summary>
    public void Ring(string text)
    {
        ringText.Text = text;
        ring.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    [DllImport("user32")] static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32")] static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
}
