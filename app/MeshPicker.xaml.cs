using System.ComponentModel;
using System.Windows;
using Part = AetherFrame.MeshParts.Part;

namespace AetherFrame;

internal partial class MeshPicker : Window
{
    readonly IReadOnlyList<Part> parts;
    Part[] matches = [];
    public HashSet<string> Hidden { get; }

    static string Slot(Part part)
    {
        string code = part.Id.Split('.')[0];
        int index = Array.IndexOf(GearTables.Parts, code);
        return index >= 0 ? GearTables.Names[index] : code;
    }

    sealed class Row(Part[] members, bool group, HashSet<string> hidden) : INotifyPropertyChanged
    {
        public Part[] Members => members;
        public bool IsGroup => group;
        public string Id => group ? members[0].Group : members[0].Id;
        public string Title => group ? $"{Slot(members[0])}  ·  {members[0].Material}"
            : members[0].Label;
        public string Count => group ? (members.Length == 1 ? "1 part" : $"{members.Length:N0} parts")
            : $"{members[0].Triangles:N0} tris";
        public string Detail => group ? $"{Id}  ·  {Title}  ·  {Count}"
            : $"{Id}  ·  {Slot(members[0])}  ·  {members[0].Material}\n{Title}  ·  {Count}";
        public string IsolateTip => group ? $"Show only the matching parts in {Id}" : $"Show only {Id}";
        public bool? Checked
        {
            get
            {
                int n = members.Count(p => hidden.Contains(p.Id));
                return n == 0 ? false : n == members.Length ? true : null;
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Checked)));
    }

    public MeshPicker(IReadOnlyList<Part> parts, IReadOnlySet<string> hidden)
    {
        this.parts = parts;
        Hidden = new(parts.Select(p => p.Id).Where(hidden.Contains), StringComparer.Ordinal);
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Filter.TextChanged += (_, _) => Rebuild();
        Loaded += (_, _) => Filter.Focus();
        Rebuild();
    }

    void Rebuild()
    {
        string[] words = Filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        matches = parts.Where(p =>
        {
            string text = $"{p.Id} {Slot(p)} {Sight.Called(p.Id.Split('.')[0])} {p.Material} {p.Region} {p.Label}";
            return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
        List<Row> rows = [];
        foreach (var group in matches.GroupBy(p => p.Group))
        {
            rows.Add(new(group.ToArray(), true, Hidden));
            foreach (var part in group) rows.Add(new([part], false, Hidden));
        }
        Rows.ItemsSource = rows;
        Actions.IsEnabled = rows.Count != 0;
        (HideLeft.IsEnabled, HideRight.IsEnabled) = (matches.Any(p => p.Side == "left"), matches.Any(p => p.Side == "right"));
        if (rows.Count != 0) Rows.ScrollIntoView(rows[0]);
        Empty.Text = parts.Count == 0 ? "No mesh parts in this preview." : "No parts match this filter.";
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MatchCount.Text = $"{matches.Length:N0} of {parts.Count:N0} parts";
        UpdateSummary();
    }

    void UpdateSummary() => Summary.Text = $"{Hidden.Count:N0} hidden  ·  {parts.Count - Hidden.Count:N0} visible";

    void Set(IEnumerable<Part> selection, bool hide, bool isolate = false)
    {
        if (isolate) Hidden.UnionWith(parts.Select(p => p.Id));
        foreach (var part in selection)
            if (hide) Hidden.Add(part.Id);
            else Hidden.Remove(part.Id);
        foreach (Row row in Rows.Items) row.Refresh();
        UpdateSummary();
    }

    void OnToggle(object sender, RoutedEventArgs e)
    {
        var row = (Row)((FrameworkElement)sender).DataContext;
        Set(row.Members, row.Checked != true);
    }

    void OnIsolate(object sender, RoutedEventArgs e) =>
        Set(((Row)((FrameworkElement)sender).DataContext).Members, false, isolate: true);

    void OnHideMatches(object sender, RoutedEventArgs e) => Set(matches, true);
    void OnShowMatches(object sender, RoutedEventArgs e) => Set(matches, false);
    void OnIsolateMatches(object sender, RoutedEventArgs e) => Set(matches, false, isolate: true);
    void OnHideSide(object sender, RoutedEventArgs e) => Set(matches.Where(p => p.Side == (string)((FrameworkElement)sender).Tag), true);
    void OnShowAll(object sender, RoutedEventArgs e) => Set(parts, false);
    void OnClear(object sender, RoutedEventArgs e) { Filter.Clear(); Filter.Focus(); }
    void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
}
