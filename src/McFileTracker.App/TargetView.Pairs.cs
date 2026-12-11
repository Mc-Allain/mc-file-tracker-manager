using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace McFileTracker.App;

/// <summary>Which folder pairs of a pair group's results are shown (none chosen = all).</summary>
public sealed class PairFilter
{
    public HashSet<string> Shown { get; } = new(StringComparer.Ordinal);
    public bool All => Shown.Count == 0;
    public bool Has(string pair) => All || Shown.Contains(pair);
}

/// <summary>A tickbox on each pair section's header (pair groups). <see cref="State"/> says how it should look for a
/// section (true / false / null = some), <see cref="Enabled"/> whether it can be used, and <see cref="Toggle"/> runs
/// when it's clicked. Section headers are reused by the grid, so the box is updated each time one is shown.</summary>
public sealed class HeaderTicks
{
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridRowGroupHeader, CheckBox> _boxes = new();
    readonly List<WeakReference<DataGridRowGroupHeader>> _headers = new();
    public Func<string, bool?> State { get; init; } = _ => false;
    public Func<string, bool> Enabled { get; init; } = _ => true;
    public Action<string> Toggle { get; init; } = _ => { };
    public string ToolTip { get; init; } = "";

    public void Attach(DataGrid grid)
    {
        grid.LoadingRowGroup += (_, e) =>
        {
            var h = e.RowGroupHeader;
            if (!_boxes.TryGetValue(h, out CheckBox? _))
            {
                if (!Insert(h)) h.TemplateApplied += (_, _) => { if (!_boxes.TryGetValue(h, out CheckBox? _)) Insert(h); Refresh(h); };
                _headers.Add(new WeakReference<DataGridRowGroupHeader>(h));
            }
            Refresh(h);
        };
    }

    static string? KeyOf(DataGridRowGroupHeader h) => (h.DataContext as DataGridCollectionViewGroup)?.Key?.ToString();

    bool Insert(DataGridRowGroupHeader h)
    {
        var name = h.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "PART_PropertyNameElement");
        if (name?.Parent is not StackPanel panel) return false;
        var box = new CheckBox { Name = "PairTick", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), MinWidth = 0, Padding = new Thickness(0) };
        Avalonia.Controls.ToolTip.SetTip(box, ToolTip);
        box.Click += (_, _) => { if (KeyOf(h) is string key) Toggle(key); RefreshAll(); };
        panel.Children.Insert(0, box);
        _boxes.Add(h, box);
        return true;
    }

    void Refresh(DataGridRowGroupHeader h)
    {
        if (!_boxes.TryGetValue(h, out var box) || KeyOf(h) is not string key) return;
        box.IsThreeState = true;
        box.IsChecked = State(key);
        box.IsEnabled = Enabled(key);
    }

    /// <summary>Updates every section's box (after ticks or the selection changed).</summary>
    public void RefreshAll()
    {
        _headers.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var w in _headers) if (w.TryGetTarget(out var h)) Refresh(h);
    }

    /// <summary>The boxes on screen now, by section (for tests).</summary>
    public IEnumerable<(string Key, CheckBox Box)> Boxes() =>
        _headers.Select(w => w.TryGetTarget(out var h) && h.IsVisible && h.GetVisualRoot() != null && _boxes.TryGetValue(h, out var b) && KeyOf(h) is string k ? (k, b) : (null!, null!))
            .Where(x => x.Item1 != null).GroupBy(x => x.Item1).Select(g => g.Last());
}

/// <summary>Shared by Compare and Find copies for pair groups: the folder pair chips, remembering which pair sections
/// are collapsed, and keeping the grid's place when its rows are rebuilt.</summary>
public partial class TargetView
{
    /// <summary>"All · Photos 124 · Docs 18": clicking a pair shows only the chosen pairs; All shows every pair.</summary>
    static void BuildPairChips(WrapPanel host, IReadOnlyList<(string Name, int Count)> pairs, PairFilter filter, Action changed, string namePrefix)
    {
        host.Children.Clear();
        host.IsVisible = pairs.Count > 1;
        if (pairs.Count <= 1) return;
        var label = Ui.Text("Folder pairs:", "muted", "small");
        label.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 8, 6);
        host.Children.Add(label);
        var chips = new List<(string? Pair, ToggleButton Button)>();
        void Sync()
        {
            foreach (var (pair, b) in chips) b.IsChecked = pair == null ? filter.All : filter.Shown.Contains(pair);
        }
        ToggleButton Chip(string? pair, string text, string name)
        {
            var b = new ToggleButton { Content = text, Name = name, Margin = new Thickness(0, 0, 6, 6) };
            b.Classes.Add("filter");
            b.Click += (_, _) =>
            {
                if (pair == null) filter.Shown.Clear();
                else if (!filter.Shown.Remove(pair))
                {
                    filter.Shown.Add(pair);
                    if (pairs.All(p => filter.Shown.Contains(p.Name))) filter.Shown.Clear(); // every pair chosen = all
                }
                Sync();
                changed();
            };
            chips.Add((pair, b));
            host.Children.Add(b);
            return b;
        }
        Chip(null, "All", namePrefix + "All");
        for (int i = 0; i < pairs.Count; i++) Chip(pairs[i].Name, $"{pairs[i].Name} {pairs[i].Count:N0}", namePrefix + i);
        Sync();
    }

    /// <summary>Remembers which pair sections the user collapsed (by group key), so a rebuild keeps them collapsed.</summary>
    static void TrackCollapsedGroups(DataGrid grid, HashSet<string> collapsed)
    {
        grid.LoadingRowGroup += (_, e) =>
        {
            var header = e.RowGroupHeader;
            if (Equals(header.Tag, "tracked")) return;
            header.Tag = "tracked";
            void Hook(ToggleButton? tb)
            {
                if (tb == null) return;
                tb.IsCheckedChanged += (_, _) =>
                {
                    if (header.DataContext is not DataGridCollectionViewGroup g || g.Key?.ToString() is not string key) return;
                    if (tb.IsChecked == false) collapsed.Add(key); else collapsed.Remove(key);
                };
            }
            header.TemplateApplied += (_, a) => Hook(a.NameScope.Find<ToggleButton>("PART_ExpanderButton"));
            Hook(header.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(t => t.Name == "PART_ExpanderButton"));
        };
    }

    /// <summary>After a rebuild: collapse the sections that were collapsed before.</summary>
    static void RestoreCollapsedGroups(DataGrid grid, DataGridCollectionView view, HashSet<string> collapsed)
    {
        if (collapsed.Count == 0 || view.Groups == null) return;
        var keep = collapsed.ToList();
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var g in view.Groups.OfType<DataGridCollectionViewGroup>())
                if (g.Key?.ToString() is string k && keep.Contains(k)) grid.CollapseRowGroup(g, false);
        }, DispatcherPriority.Background);
    }

    /// <summary>The row to keep in view across a rebuild: the selected one, else the topmost one on screen.</summary>
    static object? AnchorRow(DataGrid grid)
    {
        if (grid.SelectedItem != null) return grid.SelectedItem;
        object? best = null;
        double bestY = double.MaxValue;
        foreach (var row in grid.GetVisualDescendants().OfType<DataGridRow>())
        {
            if (!row.IsVisible || row.DataContext == null) continue;
            var p = row.TranslatePoint(new Point(0, 0), grid);
            if (p is { } pt && pt.Y >= 0 && pt.Y < bestY && pt.Y < grid.Bounds.Height) { bestY = pt.Y; best = row.DataContext; }
        }
        return best;
    }

    static void KeepInView(DataGrid grid, object? anchor, IEnumerable<object> items)
    {
        if (anchor == null || !items.Contains(anchor)) return;
        Dispatcher.UIThread.Post(() => { try { grid.ScrollIntoView(anchor, null); } catch { } }, DispatcherPriority.Background);
    }
}
