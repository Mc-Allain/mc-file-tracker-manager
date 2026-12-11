using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>The columns of a hand-built table (rows of Grids): each can be resized by dragging the edge of its header and
/// fitted to its widest cell with a double-click there. "Fill" columns share the room the table has, so nothing is
/// hidden; a table made wider than its place scrolls sideways. Widths someone set are remembered in the app's settings.</summary>
public sealed class ColumnSet
{
    static readonly Dictionary<string, ColumnSet> All = new();
    /// <summary>Where widths are remembered (the app's settings); set by the app, null in tests that don't need it.</summary>
    public static AppSettings? Settings { get; set; }
    public static Action? Save { get; set; }
    const double MaxFit = 500, Handle = 7;

    readonly string _name;
    readonly double[] _defaults;
    readonly bool[] _fill;
    readonly double?[] _user;
    readonly List<Grid> _rows = new();
    double _room;

    ColumnSet(string name, double[] defaults, bool[] fill)
    {
        _name = name;
        _defaults = defaults;
        _fill = fill;
        _user = new double?[defaults.Length];
        for (int i = 0; i < defaults.Length; i++)
            if (Settings?.ColumnWidths.TryGetValue(Key(i), out var w) == true && w > 10) _user[i] = w;
    }

    /// <summary>The table's columns (kept between rebuilds); <paramref name="fill"/>: the ones that share the room left.</summary>
    public static ColumnSet For(string name, double[] defaults, params int[] fill)
    {
        if (All.TryGetValue(name, out var c) && c._defaults.Length == defaults.Length) return c;
        var f = new bool[defaults.Length];
        foreach (var i in fill) f[i] = true;
        return All[name] = new ColumnSet(name, defaults, f);
    }

    string Key(int i) => $"table:{_name}:{i}";
    public int Count => _defaults.Length;

    /// <summary>Starts a rebuild: the rows made before are forgotten.</summary>
    public ColumnSet Begin() { _rows.Clear(); return this; }

    /// <summary>A row with these columns (kept in step with the others).</summary>
    public Grid Row(double minHeight = 30)
    {
        var g = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto) { MinHeight = minHeight } } };
        var w = Widths();
        foreach (var x in w) g.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(x)));
        _rows.Add(g);
        return g;
    }

    /// <summary>The header row: a handle on the right edge of each column (drag to resize, double-click to fit) and a
    /// right-click "Reset column widths".</summary>
    public Grid Header(double minHeight = 30)
    {
        var g = Row(minHeight);
        for (int i = 0; i < Count; i++)
        {
            int col = i;
            var h = new Border { Width = Handle, Background = Avalonia.Media.Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
                                 Margin = new Thickness(0, 0, -Handle / 2, 0), Cursor = new Cursor(StandardCursorType.SizeWestEast), Name = $"ColEdge{i}", ZIndex = 5 };
            ToolTip.SetTip(h, "Drag to resize · double-click to fit");
            double startX = 0, startW = 0;
            bool dragging = false;
            h.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(h).Properties.IsLeftButtonPressed) return;
                if (e.ClickCount >= 2) { Fit(col); e.Handled = true; return; }
                dragging = true;
                startX = e.GetPosition(null).X;
                startW = Widths()[col];
                e.Pointer.Capture(h);
                e.Handled = true;
            };
            h.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                Set(col, Math.Max(Min(col), startW + e.GetPosition(null).X - startX), save: false);
            };
            h.PointerReleased += (_, e) =>
            {
                if (!dragging) return;
                dragging = false;
                e.Pointer.Capture(null);
                Remember();
            };
            Grid.SetColumn(h, i);
            g.Children.Add(h);
        }
        var reset = new MenuItem { Header = "Reset column widths" };
        reset.Click += (_, _) => Reset();
        g.ContextMenu = new ContextMenu { Items = { reset } };
        g.Background = Avalonia.Media.Brushes.Transparent; // the right-click works on the whole header
        return g;
    }

    /// <summary>Puts the rows in a sideways scroller that tells the columns how much room there is.</summary>
    public ScrollViewer Wrap(Control rows)
    {
        var sv = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows, Name = $"Cols:{_name}" };
        sv.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _room) > 0.5) { _room = e.NewSize.Width; Apply(); } };
        if (sv.Bounds.Width > 0) _room = sv.Bounds.Width;
        return sv;
    }

    double Min(int i) => Math.Min(_defaults[i], 40);

    /// <summary>The widths now: set ones, else defaults, with the fill columns sharing what's left of the room.</summary>
    public double[] Widths()
    {
        var w = new double[Count];
        double fixedSum = 0, fillDefaults = 0;
        for (int i = 0; i < Count; i++)
        {
            if (_user[i] is double u) { w[i] = u; fixedSum += u; }
            else if (_fill[i]) fillDefaults += _defaults[i];
            else { w[i] = _defaults[i]; fixedSum += _defaults[i]; }
        }
        double left = Math.Max(0, _room - fixedSum - 2);
        for (int i = 0; i < Count; i++)
            if (_user[i] == null && _fill[i])
                // no room known yet: the default; else a share of what's left (narrower than the default if need be, not below 90)
                w[i] = _room <= 0 ? _defaults[i] : Math.Max(Math.Min(90, _defaults[i]), fillDefaults > 0 ? left * _defaults[i] / fillDefaults : _defaults[i]);
        return w;
    }

    void Apply()
    {
        var w = Widths();
        foreach (var g in _rows)
            for (int i = 0; i < Count && i < g.ColumnDefinitions.Count; i++)
                if (Math.Abs(g.ColumnDefinitions[i].Width.Value - w[i]) > 0.1) g.ColumnDefinitions[i].Width = new GridLength(w[i]);
    }

    void Set(int col, double width, bool save)
    {
        _user[col] = Math.Round(width);
        Apply();
        if (save) Remember();
    }

    /// <summary>Fits a column to its widest cell (capped), header included.</summary>
    public void Fit(int col)
    {
        double max = Min(col);
        foreach (var g in _rows)
            foreach (var c in g.Children.OfType<Control>().Where(c => Grid.GetColumn(c) == col && Grid.GetColumnSpan(c) == 1 && c.Name?.StartsWith("ColEdge") != true && c.IsVisible))
            {
                c.Measure(Size.Infinity);
                max = Math.Max(max, c.DesiredSize.Width + 4);
                c.InvalidateMeasure();
            }
        Set(col, Math.Min(MaxFit, Math.Ceiling(max)), save: true);
    }

    void Remember()
    {
        if (Settings == null) return;
        for (int i = 0; i < Count; i++)
            if (_user[i] is double u) Settings.ColumnWidths[Key(i)] = u; else Settings.ColumnWidths.Remove(Key(i));
        try { Save?.Invoke(); } catch { }
    }

    public void Reset()
    {
        for (int i = 0; i < Count; i++) _user[i] = null;
        Apply();
        Remember();
    }

    /// <summary>The widths someone set (null = default), for tests.</summary>
    public double? UserWidth(int col) => _user[col];
}

/// <summary>Double-click the edge of a result table's column header: the column fits its widest value, over every row
/// (not only the ones on screen), capped. Each grid's widths are remembered in the app's settings.</summary>
public static class GridFit
{
    const double MaxFit = 500;
    static readonly Dictionary<(Type, string), PropertyInfo?> Props = new();

    /// <param name="name">the grid's key in the remembered widths ("" = remembered elsewhere)</param>
    /// <param name="texts">per column header: the row property its text comes from</param>
    /// <param name="fitted">called after a column was fitted</param>
    public static void Attach(DataGrid grid, string name, Dictionary<string, string> texts, Action? fitted = null)
    {
        if (name.Length > 0 && ColumnSet.Settings is AppSettings s)
            foreach (var col in grid.Columns)
                if (col.Header is string h && h.Length > 0 && s.ColumnWidths.TryGetValue($"grid:{name}:{h}", out var w) && w > 20) col.Width = new DataGridLength(w);
        grid.AddHandler(InputElement.DoubleTappedEvent, (object? _, TappedEventArgs e) =>
        {
            if (e.Source is not Visual v) return;
            var header = v as DataGridColumnHeader ?? v.FindAncestorOfType<DataGridColumnHeader>();
            if (header == null) return;
            var x = e.GetPosition(header).X;
            var cols = grid.Columns.Where(c => c.IsVisible).OrderBy(c => c.DisplayIndex).ToList();
            var at = cols.FirstOrDefault(c => Equals(c.Header, header.Content));
            if (at == null) return;
            int idx = cols.IndexOf(at);
            DataGridColumn? col = x >= header.Bounds.Width - 8 ? at : x <= 6 && idx > 0 ? cols[idx - 1] : null;
            if (col == null || !col.CanUserResize || col.Header is not string title || !texts.TryGetValue(title, out var prop)) return;
            col.Width = new DataGridLength(FitWidth(grid, title, prop));
            e.Handled = true;
            Remember(grid, name);
            fitted?.Invoke();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        if (name.Length > 0)
            grid.AddHandler(InputElement.PointerReleasedEvent, (object? _, PointerReleasedEventArgs e) =>
            {
                if (e.Source is Visual v && (v is DataGridColumnHeader || v.FindAncestorOfType<DataGridColumnHeader>() != null)) Remember(grid, name);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The width that shows a column's longest values whole (the 200 longest are measured), plus padding.</summary>
    public static double FitWidth(DataGrid grid, string header, string prop)
    {
        var texts = new List<string> { header };
        if (grid.ItemsSource is IEnumerable items)
            foreach (var it in items)
            {
                if (it == null) continue;
                var key = (it.GetType(), prop);
                if (!Props.TryGetValue(key, out var pi)) Props[key] = pi = it.GetType().GetProperty(prop);
                if (pi?.GetValue(it) is object o && o.ToString() is string t && t.Length > 0) texts.Add(t);
            }
        var tb = new TextBlock { FontFamily = grid.FontFamily, FontSize = grid.FontSize };
        double max = 0;
        foreach (var t in texts.OrderByDescending(t => t.Length).Take(200))
        {
            tb.Text = t;
            tb.Measure(Size.Infinity);
            max = Math.Max(max, tb.DesiredSize.Width);
        }
        return Math.Min(MaxFit, Math.Ceiling(max + 30)); // the cell's margins and the header's sort arrow
    }

    static void Remember(DataGrid grid, string name)
    {
        if (name.Length == 0 || ColumnSet.Settings is not AppSettings s) return;
        foreach (var col in grid.Columns)
            if (col.Header is string h && h.Length > 0 && col.ActualWidth > 20) s.ColumnWidths[$"grid:{name}:{h}"] = col.ActualWidth;
        try { ColumnSet.Save?.Invoke(); } catch { }
    }
}
