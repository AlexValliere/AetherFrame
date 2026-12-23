using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AetherFrame;

/// <summary>One of several choices. The value is the caller's own number for it.</summary>
public sealed record Pick(int Value, string Label, string Hint = "") { public override string ToString() => Label; }

public enum PicksLook { Pills, Segments, Tiles }

/// <summary>A few choices, all of them in sight, of which one is on. Only someone's own choice is told, never one that the program shows.</summary>
public sealed class Picks : Decorator
{
    readonly string group = $"{Guid.NewGuid():N}";
    readonly List<(Pick Pick, RadioButton Button)> buttons = [];
    Pick[] picks = [];
    Pick? extra;                // one that isn't among them, for as long as it is on
    string more = "";
    Action? open;
    Panel? row;
    ComboBox? list;             // in place of the row, with what they are about while none of them is on
    TextBlock? about;
    int? value;
    bool narrow;

    public PicksLook Look { get; set; }
    /// <summary>What all of them are about, for who can't see the label.</summary>
    public string Topic { get; set; } = "";
    public event Action<int>? Picked;

    /// <param name="more">What the button says that opens the rest of them.</param>
    public void Fill(IEnumerable<Pick> all, string more = "", Action? open = null)
    {
        (picks, this.more, this.open) = ([.. all], more, open);
        Build();
    }

    /// <summary>What one of them is called.</summary>
    public string LabelOf(int number) => picks.FirstOrDefault(p => p.Value == number)?.Label ?? "";

    /// <summary>Which one is on, or none.</summary>
    public int? Value { get => value; set => Show(value); }

    /// <summary>Shows which one is on. One that isn't among them is added under a name, and goes again with the next.</summary>
    public void Show(int? next, string name = "")
    {
        value = next;
        var other = next is { } number && name != "" && !picks.Any(p => p.Value == number) ? new Pick(number, name) : null;
        if (other != extra) { extra = other; Build(); return; }
        Mark();
    }

    /// <summary>Segments as a list that drops down, where there is no room for a row.</summary>
    public bool Narrow
    {
        get => narrow;
        set { if (narrow != value) { narrow = value; Build(); } }
    }

    /// <summary>The picture of a tile, which may come later than the tile.</summary>
    public void Give(int number, ImageSource? picture)
    {
        foreach (var (pick, button) in buttons) if (pick.Value == number) button.Tag = picture;
    }

    IEnumerable<Pick> All => extra == null ? picks : picks.Append(extra);
    bool showing;

    void Mark()
    {
        showing = true;
        if (list != null)
        {
            list.SelectedItem = All.FirstOrDefault(p => p.Value == value);
            about!.Visibility = list.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (pick, button) in buttons) button.IsChecked = pick.Value == value;
        showing = false;
    }

    void Choose(Pick pick)
    {
        if (showing) return;
        value = pick.Value;
        Picked?.Invoke(pick.Value);
    }

    void Build()
    {
        buttons.Clear();
        (list, about) = (null, null);
        if (narrow)
        {
            var box = list = new ComboBox { ItemsSource = All.ToList(), DisplayMemberPath = nameof(Pick.Label), Width = extra == null ? 88 : 116 };       // an added name is longer
            about = new() { Text = Topic, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0), Opacity = .7 };
            System.Windows.Automation.AutomationProperties.SetName(box, Topic);
            box.SelectionChanged += (_, _) => { if (box.SelectedItem is Pick pick) Choose(pick); };
            Child = new Grid { Children = { box, about } };
            Mark();
            return;
        }
        row = Look switch { PicksLook.Tiles => new UniformGrid { Columns = 3, Margin = new(-4, 0, -4, 0) }, PicksLook.Segments => new StackPanel { Orientation = Orientation.Horizontal }, _ => new WrapPanel { Margin = new(0, 0, -6, -6) } };
        KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(row, KeyboardNavigationMode.Contained);
        foreach (var pick in All)
        {
            var button = new RadioButton { Content = pick.Label, GroupName = group, ToolTip = pick.Hint == "" ? null : pick.Hint };
            button.SetResourceReference(StyleProperty, Look switch { PicksLook.Tiles => "Tile", PicksLook.Segments => "Segment", _ => "Pill" });
            System.Windows.Automation.AutomationProperties.SetName(button, Topic == "" ? pick.Label : $"{Topic}: {pick.Label}");
            // a click on the one that is on counts too: it brings back what was changed since, such as a view that was turned
            button.Click += (_, _) => Choose(pick);
            row.Children.Add(button);
            buttons.Add((pick, button));
        }
        if (more != "")
        {
            var button = new Button { Content = more };
            button.SetResourceReference(StyleProperty, "PillMore");
            button.Click += (_, _) => open?.Invoke();
            row.Children.Add(button);
        }
        if (Look == PicksLook.Segments)
        {
            var trough = new Border { CornerRadius = new(6), Padding = new(2), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
            trough.SetResourceReference(Border.BackgroundProperty, "Trough");
            Child = trough;
        }
        else Child = row;
        Mark();
    }
}
