using System.Text;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A row of the Find copies results. Not found rows can be ticked to back them up into Path B.</summary>
public sealed class FindRow : Observable
{
    /// <summary>The Path A folder the file came from.</summary>
    public string ARoot { get; init; } = "";
    /// <summary>Path B, relative to the target root ("" = the whole target).</summary>
    public string BRel { get; init; } = "";
    /// <summary>Called when the tick changes (the totals and the Back up button follow).</summary>
    public Action? Changed { get; init; }

    public bool CanTick => Item.Status == FindStatus.NotFound && !BackedUp;
    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (value && !CanTick) value = false;
            if (_checked == value) return;
            _checked = value;
            Raise();
            Changed?.Invoke();
        }
    }

    string? _backedUpTo;
    /// <summary>Where it was backed up to (relative to the target root), once it has been.</summary>
    public string? BackedUpTo
    {
        get => _backedUpTo;
        set
        {
            _backedUpTo = value;
            if (value != null) { _checked = false; Raise(nameof(IsChecked)); }
            foreach (var n in new[] { nameof(BackedUpTo), nameof(BackedUp), nameof(CanTick), nameof(StatusText), nameof(FoundAt), nameof(IsFound), nameof(IsMissingOrSimilar) }) Raise(n);
        }
    }
    public bool BackedUp => _backedUpTo != null;

    public FindItem Item { get; init; } = null!;
    public string BRoot { get; init; } = "";
    /// <summary>The folder pair it came from (pair groups only).</summary>
    public string PairName { get; init; } = "";
    /// <summary>Whose Ignore in A/B lists this row's search used (Custom or its folder pair).</summary>
    public string IgnoreKey { get; init; } = "";
    /// <summary>Section header for pair groups: the folder pair's name and its counts.</summary>
    public string Group { get; set; } = "";
    public string StatusText => BackedUp ? "Backed up ✓" : Item.Status switch
    {
        FindStatus.NotFound => "Not found",
        FindStatus.Similar => "Similar",
        FindStatus.FoundElsewhere => "Found elsewhere",
        FindStatus.FoundRenamed => "Found (renamed)",
        _ => "Same place",
    };
    public bool IsFound => BackedUp || Item.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed;
    public bool IsSamePlace => Item.Status == FindStatus.SamePlace;
    public bool IsMissingOrSimilar => !BackedUp && Item.Status is FindStatus.NotFound or FindStatus.Similar;
    public string PathText => Item.Query.RelPath;
    public string SizeText => PathUtil.FormatBytes(Item.Query.Size);
    public string FoundAt => BackedUp ? "backed up to " + BackedUpTo : Item.Locations.Count == 0 ? (Item.Status == FindStatus.NotFound ? "not in Path B" : "")
        : Item.Locations[0] + (Item.Locations.Count > 1 ? $"   (+{Item.Locations.Count - 1} more)" : "")
          + (Item.Status == FindStatus.Similar ? "   · same name, different size" : "");
    public string? AllLocations => Item.Locations.Count == 0 ? null : string.Join("\n", Item.Locations);
}

public partial class TargetView
{
    List<FindRow> _findRows = new();
    bool _findGrouped;
    /// <summary>The searched lists' keys and their folder pairs (null = Custom), for updating the results.</summary>
    readonly Dictionary<string, string?> _findKeyRecord = new();
    readonly PairFilter _findPairs = new();
    readonly HashSet<string> _findCollapsed = new();
    bool FindPairShown(FindRow r) => !_findGrouped || _findPairs.Has(r.PairName);
    HeaderTicks _findTicks = null!;
    public HeaderTicks FindHeaderTicks => _findTicks;
    List<FindRow> FindSectionRows(string groupKey) => _findView.Where(r => r.Group == groupKey).ToList();
    bool _refreshingFindSources;

    void InitFind()
    {
        FindTypeBox.ItemsSource = new[] { "All types" }.Concat(FileTypes.Groups.Select(g => g.Name)).Append("Other").ToList();
        FindTypeBox.SelectedIndex = 0;
        FindGrid.SelectionChanged += (_, _) => FindMenuOpening(null, new System.ComponentModel.CancelEventArgs());
        TrackCollapsedGroups(FindGrid, _findCollapsed);
        GridFit.Attach(FindGrid, "find", new() { ["Status"] = "StatusText", ["File in Path A"] = "PathText", ["Size"] = "SizeText", ["Found at (in Path B)"] = "FoundAt" });
        // the tickbox on a pair's section header ticks the Not found files of that pair that are shown;
        // clicked again it unticks all of that pair's files
        _findTicks = new HeaderTicks
        {
            ToolTip = "Tick the Not found files of this folder pair that are shown (untick: all of its files)",
            State = key =>
            {
                var rows = FindSectionRows(key).Where(r => r.CanTick).ToList();
                int on = rows.Count(r => r.IsChecked);
                return on == 0 ? false : on == rows.Count ? true : null;
            },
            Enabled = key => FindSectionRows(key).Any(r => r.CanTick),
            Toggle = key =>
            {
                var rows = FindSectionRows(key).Where(r => r.CanTick).ToList();
                if (rows.Count > 0 && rows.All(r => r.IsChecked))
                {
                    var pair = rows[0].PairName;
                    foreach (var r in _findRows.Where(r => r.PairName == pair)) r.IsChecked = false;
                }
                else foreach (var r in rows) r.IsChecked = true;
                UpdateFindTicked();
            },
        };
        _findTicks.Attach(FindGrid);
        FindA.Text = _t.DownloadPath;
        RefreshFindSources();
    }

    /// <summary>"Custom", every folder pair and every pair group.</summary>
    void RefreshFindSources()
    {
        if (FindSourceBox == null) return;
        _refreshingFindSources = true;
        var keep = FindSourceBox.SelectedItem as SourceOption;
        var list = new List<SourceOption> { new() { Kind = "custom", Display = "Custom (Path A / Path B below)" } };
        foreach (var r in _t.Records) list.Add(new SourceOption { Kind = "record", Id = r.Id, Display = $"Folder pair: {r.Name}" });
        foreach (var p in _t.Presets) list.Add(new SourceOption { Kind = "preset", Id = p.Id, Display = $"Pair group: {p.Name}  ({Ui.N(p.RecordIds.Count, "folder pair", "folder pairs")})" });
        FindSourceBox.ItemsSource = list;
        FindSourceBox.SelectedItem = list.FirstOrDefault(o => keep != null && o.Kind == keep.Kind && o.Id == keep.Id) ?? list[0];
        _refreshingFindSources = false;
        ApplyFindSource();
    }

    void FindSourceChanged(object? s, SelectionChangedEventArgs e)
    {
        if (!_refreshingFindSources) ApplyFindSource();
    }

    SourceOption FindSource => FindSourceBox.SelectedItem as SourceOption ?? new SourceOption { Kind = "custom" };

    List<Record> FindRecords(SourceOption o) => o.Kind == "record"
        ? _t.Records.Where(r => r.Id == o.Id).ToList()
        : o.Kind == "preset"
            ? (_t.Presets.FirstOrDefault(p => p.Id == o.Id)?.RecordIds ?? new()).Select(id => _t.Records.FirstOrDefault(r => r.Id == id)).Where(r => r != null).Cast<Record>().ToList()
            : new();

    /// <summary>Fills Path A / Path B from the chosen folder pair (read-only), or lets them be typed for Custom.</summary>
    void ApplyFindSource()
    {
        var o = FindSource;
        bool custom = o.Kind == "custom";
        FindA.IsReadOnly = FindB.IsReadOnly = !custom;
        FindBrowseABtn.IsEnabled = FindBrowseBBtn.IsEnabled = custom;
        ShowIgnoreBoxes(o);
        if (custom)
        {
            if (FindA.Text?.StartsWith("(") == true) { FindA.Text = _t.DownloadPath; FindB.Text = ""; }
            return;
        }
        var recs = FindRecords(o);
        if (o.Kind == "record" && recs.Count == 1)
        {
            FindA.Text = recs[0].PcFolder;
            FindB.Text = recs[0].TargetSubPath;
        }
        else
        {
            FindA.Text = $"(each folder pair's PC folder: {Ui.N(recs.Count, "folder pair", "folder pairs")})";
            FindB.Text = "(each folder pair's folder in the target, with all its subfolders)";
        }
    }

    // ---------- ignore lists: per folder pair (and one for Custom), kept only while the app is open ----------

    static readonly Dictionary<string, (string A, string B)> SessionIgnores = new();
    /// <summary>Ignored files, same keys: "Ignore files in A / B".</summary>
    static readonly Dictionary<string, (string A, string B)> SessionFileIgnores = new();

    string IgnoreKey(string? recordId) => $"{_t.Id}:{recordId ?? "custom"}";
    static (string A, string B) GetIgnores(string key) => SessionIgnores.TryGetValue(key, out var v) ? v : ("", "");
    static void SetIgnores(string key, string? a, string? b)
    {
        var cur = GetIgnores(key);
        SessionIgnores[key] = (a ?? cur.A, b ?? cur.B);
    }
    static (string A, string B) GetFileIgnores(string key) => SessionFileIgnores.TryGetValue(key, out var v) ? v : ("", "");
    static void SetFileIgnores(string key, string? a, string? b)
    {
        var cur = GetFileIgnores(key);
        SessionFileIgnores[key] = (a ?? cur.A, b ?? cur.B);
    }

    /// <summary>"Temp; Projects\old" → rules, or null with an error when one can't be used.</summary>
    static List<string>? ParseIgnores(string text, out string? error)
    {
        error = null;
        var list = new List<string>();
        foreach (var raw in (text ?? "").Split(';'))
        {
            var r = raw.Trim();
            if (r.Length == 0) continue;
            if (IgnoreRules.Validate(r) is string e) { error = $"\"{r}\": {e}"; return null; }
            list.Add(IgnoreRules.Clean(r));
        }
        return list;
    }

    /// <summary>Whose ignore lists a search uses: Custom, or each folder pair, with the folders a Browse… starts in.</summary>
    sealed record IgnorePair(string Key, string Name, string? BaseA, string? BaseB, string? RecordId = null);

    List<IgnorePair> IgnorePairsFor(SourceOption o)
    {
        string? InTarget(string sub) => _root == null ? null : sub.Length == 0 ? _root : Path.Combine(_root, sub);
        if (o.Kind == "custom")
            return new() { new(IgnoreKey(null), "Custom", (FindA.Text ?? "").Trim(), InTarget(PathUtil.CleanRel(FindB.Text ?? ""))) };
        return FindRecords(o).Select(r => new IgnorePair(IgnoreKey(r.Id), r.Name, r.PcFolder, InTarget(PathUtil.CleanRel(r.TargetSubPath)), r.Id)).ToList();
    }

    /// <summary>A folder pair's (or Custom's) four lists, for tests and the summary.</summary>
    public (List<string> A, List<string> B, List<string> FileA, List<string> FileB) FindIgnores(string? recordId)
    {
        var k = IgnoreKey(recordId);
        return (IgnoreList(k, true), IgnoreList(k, false), IgnoreList(k, true, true), IgnoreList(k, false, true));
    }

    /// <summary>The one line on the tab: a button that opens the ignore lists, and what's ignored.</summary>
    void ShowIgnoreBoxes(SourceOption o)
    {
        FindIgnoreGroup.Children.Clear();
        var pairs = IgnorePairsFor(o);
        int Count(string k) => IgnoreList(k, true).Count + IgnoreList(k, false).Count + IgnoreList(k, true, true).Count + IgnoreList(k, false, true).Count + FindRefsFor(k).Count;
        int n = pairs.Sum(p => Count(p.Key));
        string Side(string k, bool a) => string.Join(", ", IgnoreList(k, a).Concat(IgnoreList(k, a, true)).Concat(FindRefsFor(k).Where(r => a ? r.A : r.B).Select(RefLabel)));
        string Rules(string k)
        {
            var a = Side(k, true); var b = Side(k, false);
            return string.Join(" · ", new[] { a.Length > 0 ? "A: " + a : "", b.Length > 0 ? "B: " + b : "" }.Where(x => x.Length > 0));
        }
        string Counts(string k)
        {
            int a = IgnoreList(k, true).Count + IgnoreList(k, true, true).Count + FindRefsFor(k).Count(r => r.A), b = IgnoreList(k, false).Count + IgnoreList(k, false, true).Count + FindRefsFor(k).Count(r => r.B);
            return $"{a} in A, {b} in B";
        }
        var withAny = pairs.Where(p => Count(p.Key) > 0).ToList();
        string summary = "";
        if (withAny.Count > 0)
        {
            bool many = pairs.Count > 1;
            summary = string.Join("  ·  ", withAny.Select(p => (many ? p.Name + ": " : "") + Rules(p.Key)));
            if (summary.Length > 110) summary = string.Join("  ·  ", withAny.Select(p => (many ? p.Name + ": " : "") + Counts(p.Key)));
        }
        // what comes from Settings (rules and groups ticked for Find copies, groups linked to the pairs)
        var fromSettings = FindSettingsSummary(pairs);
        summary = string.Join("  ·  ", new[] { fromSettings, summary }.Where(x => x.Length > 0));
        if (summary.Length == 0) summary = pairs.Count > 1 ? "Nothing ignored for this pair group's folder pairs." : "Nothing ignored.";
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var btn = Ui.Button($"Ignored folders and files… ({n})", "ghost", async (_, _) =>
        {
            var pairs = IgnorePairsFor(FindSource);
            var change = await IgnoreDialog(pairs);
            ShowIgnoreBoxes(FindSource);
            await AfterFindIgnoreChange(change, pairs.Select(p => p.Key));
        });
        btn.Name = "FindIgnoreDialogBtn";
        ToolTip.SetTip(btn, "Folders and files left out of Path A or Path B in this search, until the app closes");
        row.Children.Add(btn);
        var sumText = Ui.Text(summary, "muted", "small");
        sumText.Name = "FindIgnoreSummary";
        sumText.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        sumText.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        sumText.MaxWidth = 900;
        sumText.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        if (withAny.Count > 0)
            ToolTip.SetTip(sumText, string.Join("\n", withAny.Select(p => (pairs.Count > 1 ? p.Name + "\n" : "")
                + string.Join("\n", IgnoreList(p.Key, true).Select(x => "  A folder: " + x).Concat(IgnoreList(p.Key, true, true).Select(x => "  A file:   " + x))
                    .Concat(IgnoreList(p.Key, false).Select(x => "  B folder: " + x)).Concat(IgnoreList(p.Key, false, true).Select(x => "  B file:   " + x))))));
        row.Children.Add(sumText);
        FindIgnoreGroup.Children.Add(row);
        ShowCmpIgnoreBox(); // Compare's line shows what the folder pairs use too
    }

    /// <summary>What comes from Settings for Custom ("From Settings: Dev junk + 2 rules"), or what each folder pair uses
    /// ("Uses: Photos: Dev junk · Docs: 3 rules"); "" when nothing does.</summary>
    string FindSettingsSummary(List<IgnorePair> pairs)
    {
        if (pairs.Count == 1 && pairs[0].RecordId == null)
            return IgnoreSets.Describe(_t, null, find: true) is { Length: > 0 } d ? "From Settings: " + d : "";
        var parts = pairs.Select(p => (p.Name, What: IgnoreSets.Describe(_t, _t.Records.FirstOrDefault(r => r.Id == p.RecordId), find: true)))
            .Where(x => x.What.Length > 0).Select(x => pairs.Count > 1 ? $"{x.Name}: {x.What}" : x.What).ToList();
        return parts.Count == 0 ? "" : "Uses: " + string.Join(" · ", parts);
    }

    List<string> IgnoreList(string key, bool a, bool files = false)
    {
        var v = files ? GetFileIgnores(key) : GetIgnores(key);
        return (a ? v.A : v.B).Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
    }

    void SetIgnoreList(string key, bool a, List<string> list, bool files = false)
    {
        var text = string.Join("; ", list);
        if (files) SetFileIgnores(key, a ? text : null, a ? null : text);
        else SetIgnores(key, a ? text : null, a ? null : text);
    }

    /// <summary>The ignore lists for this search: a table of every rule (with ✕), and a form to add one: the folder
    /// pair (pair groups only), A or B, folder or file, then a typed name/path or Browse….</summary>
    /// <summary>What an ignore dialog changed: additions to Path A / Path B, and removals.</summary>
    public sealed record IgnoreChange(bool AddedA, bool AddedB, bool Removed)
    {
        public bool Any => AddedA || AddedB || Removed;
    }

    async Task<IgnoreChange> IgnoreDialog(List<IgnorePair> pairs)
    {
        bool addedA = false, addedB = false, removed = false;
        bool many = pairs.Count > 1;
        var d = new DialogWindow("Ignored folders and files for Find copies", 760);
        if (FindSettingsSummary(pairs) is { Length: > 0 } fromSettings)
        {
            var info = Ui.Text(fromSettings + "   (on both Path A and Path B; Custom: Settings › Ignored folders and files; a folder pair: Folder pairs › Edit)", "small");
            info.Name = "FindIgnFromSettings";
            d.Body.Children.Add(info);
        }
        d.Body.Children.Add(Ui.Text((many ? "Left out of this search, per folder pair. " : "Left out of this search. ")
            + "Kept until the app closes. The rules a folder pair uses (Folder pairs › Edit), or for Custom the ones ticked in Settings, are used too (above). "
            + "A name (Temp, notes.txt) skips every folder or file with that name; a path with \\ (Projects\\old) is that one, counted from Path A or B, "
            + "and a leading \\ (\\notes.txt) means right inside it. * and ? are wildcards.", "muted"));
        var table = new Border { BorderThickness = new Avalonia.Thickness(1), CornerRadius = new Avalonia.CornerRadius(8), ClipToBounds = true,
                                 HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Name = "FindIgnTable" };
        table.Bind(Border.BorderBrushProperty, table.GetResourceObservable("Line"));
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 380, Content = table });
        var cols = many ? ColumnSet.For("find-ignores-pairs", new double[] { 150, 110, 70, 300, 44 }, 3) : ColumnSet.For("find-ignores", new double[] { 110, 70, 300, 44 }, 2);

        Control Row(int? i, string? pair, string side, string type, string rule, Action? remove)
        {
            var g = i == null ? cols.Header(30) : cols.Row(30);
            int c = 0;
            void Cell(string text, params string[] cls)
            {
                var t = Ui.Text(text, cls);
                t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                t.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                t.Margin = new Avalonia.Thickness(10, 0, 6, 0);
                if (i == null) t.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                ToolTip.SetTip(t, text);
                Grid.SetColumn(t, c++);
                g.Children.Add(t);
            }
            if (many) Cell(pair ?? "", i == null ? new[] { "small" } : Array.Empty<string>());
            Cell(side, i == null ? new[] { "small" } : Array.Empty<string>());
            Cell(type, i == null ? new[] { "small" } : Array.Empty<string>());
            Cell(rule, i == null ? new[] { "small" } : new[] { "mono" });
            if (remove != null)
            {
                var rm = Ui.Button("✕", "plain small danger", (_, _) => remove());
                rm.Tag = $"find-ign-remove:{side[0]}:{type}:{rule}";
                rm.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                rm.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                ToolTip.SetTip(rm, $"Stop ignoring {rule}");
                Grid.SetColumn(rm, c);
                g.Children.Add(rm);
            }
            var border = new Border { Child = g };
            var key = i == null ? "Panel2" : i % 2 == 1 ? "Panel2" : "Panel";
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable(key));
            if (i != null)
            {
                border.PointerEntered += (_, _) => border.Bind(Border.BackgroundProperty, border.GetResourceObservable("AccentSoft"));
                border.PointerExited += (_, _) => border.Bind(Border.BackgroundProperty, border.GetResourceObservable(key));
            }
            return border;
        }

        Action refreshPicker = () => { };
        void Rebuild()
        {
            cols.Begin();
            var rows = new StackPanel();
            rows.Children.Add(Row(null, "Folder pair", "Side", "Type", "Rule", null));
            int i = 0;
            foreach (var p in pairs)
                foreach (var files in new[] { false, true })
                {
                    var listA = IgnoreList(p.Key, true, files);
                    var listB = IgnoreList(p.Key, false, files);
                    foreach (var item in listA.Concat(listB.Where(b => !listA.Contains(b, PathUtil.Cmp))))
                    {
                        bool inA = listA.Contains(item, PathUtil.Cmp), inB = listB.Contains(item, PathUtil.Cmp);
                        var (k, f, it) = (p.Key, files, item);
                        rows.Children.Add(Row(i++, p.Name, inA && inB ? "A + B" : inA ? "A (PC)" : "B (target)", f ? "File" : "Folder", it, () =>
                        {
                            foreach (var side in new[] { true, false })
                            {
                                var cur = IgnoreList(k, side, f);
                                if (cur.RemoveAll(x => PathUtil.Cmp.Equals(x, it)) > 0) SetIgnoreList(k, side, cur, f);
                            }
                            removed = true;
                            Rebuild();
                        }));
                    }
                }
            foreach (var p in pairs)
                foreach (var r in FindRefsFor(p.Key).ToList())
                {
                    var (k, rr) = (p.Key, r);
                    rows.Children.Add(Row(i++, p.Name, r.A && r.B ? "A + B" : r.A ? "A (PC)" : "B (target)", r.Group ? "Group" : "Rule", RefLabel(r), () =>
                    {
                        FindRefsFor(k).Remove(rr);
                        removed = true;
                        Rebuild();
                        refreshPicker();
                    }));
                }
            if (i == 0)
            {
                var none = Ui.Text("Nothing ignored yet. Add a folder or file below.", "muted");
                none.Margin = new Avalonia.Thickness(10, 8);
                rows.Children.Add(none);
            }
            table.Child = cols.Wrap(rows);
        }
        Rebuild();

        // + Add: (folder pair), side, folder or file, name
        var add = new Border { Padding = new Avalonia.Thickness(10), CornerRadius = new Avalonia.CornerRadius(8) };
        add.Bind(Border.BackgroundProperty, add.GetResourceObservable("Panel2"));
        var form = new StackPanel { Spacing = 8 };
        form.Children.Add(Ui.Text("+ Add ignored folder or file", "h"));
        var pairBox = new ComboBox { ItemsSource = pairs.Select(p => p.Name).ToList(), SelectedIndex = 0, MinWidth = 220, Name = "IgnPair", IsVisible = many };
        var sideBoth = new RadioButton { GroupName = "ignside", Content = "Both", Name = "IgnSideBoth" };
        var sideA = new RadioButton { GroupName = "ignside", Content = "A (PC side)", IsChecked = true, Name = "IgnSideA" };
        var sideB = new RadioButton { GroupName = "ignside", Content = "B (target side)", Name = "IgnSideB" };
        var kindFolder = new RadioButton { GroupName = "ignkind", Content = "Folder", IsChecked = true, Name = "IgnKindFolder" };
        var kindFile = new RadioButton { GroupName = "ignkind", Content = "File", Name = "IgnKindFile" };
        var sep = Ui.Text("|", "muted");
        sep.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        form.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { pairBox, sideA, sideB, sideBoth, sep, kindFolder, kindFile } });
        var nameBox = new TextBox { Watermark = "Name or path, e.g. Temp, Projects\\old, *.tmp or \\notes.txt", Name = "IgnName" };
        nameBox.Classes.Add("mono");
        var err = Ui.Err("");
        err.IsVisible = false;
        IgnorePair Pair() => pairs[Math.Max(0, pairBox.SelectedIndex)];
        var browse = Ui.Button("Browse…", "ghost", async (_, _) =>
        {
            var p = Pair();
            bool isA = sideB.IsChecked != true; // Both browses Path A
            var baseDir = isA ? p.BaseA : p.BaseB;
            var where = isA ? "Path A" : "Path B";
            var rel = kindFile.IsChecked == true
                ? await PickFileInside(baseDir, (many ? p.Name + ": " : "") + $"file inside {where} to skip")
                : await PickSubfolder(baseDir, (many ? p.Name + ": " : "") + $"folder inside {where} to skip");
            if (rel != null) nameBox.Text = rel;
        });
        void AddNow()
        {
            var value = (nameBox.Text ?? "").Trim();
            if (ParseIgnores(value, out var e) is not { Count: > 0 } parsed)
            {
                ((TextBlock)err.Child!).Text = e ?? "Enter a folder or file name or path, or use Browse…";
                err.IsVisible = true;
                return;
            }
            err.IsVisible = false;
            var key = Pair().Key;
            bool files = kindFile.IsChecked == true;
            foreach (var side in new[] { true, false })
            {
                if (side ? sideB.IsChecked == true : sideA.IsChecked == true) continue; // A only / B only
                var cur = IgnoreList(key, side, files);
                foreach (var p in parsed) if (!cur.Contains(p, PathUtil.Cmp)) cur.Add(p);
                SetIgnoreList(key, side, cur, files);
                if (side) addedA = true; else addedB = true;
            }
            nameBox.Text = "";
            Rebuild();
        }
        nameBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; AddNow(); } };
        var addBtn = Ui.Button("Add", "accent", (_, _) => AddNow());
        addBtn.Name = "IgnAdd";
        var r2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        r2.Children.Add(nameBox);
        Grid.SetColumn(browse, 1); r2.Children.Add(browse);
        Grid.SetColumn(addBtn, 2); r2.Children.Add(addBtn);
        form.Children.Add(r2);
        form.Children.Add(err);
        add.Child = form;
        d.Body.Children.Add(add);
        var (pickerView, pickerRefresh) = SettingsPicker((group, key) =>
        {
            var p = Pair();
            var rec = _t.Records.FirstOrDefault(r => r.Id == p.RecordId);
            if (FindRefsFor(p.Key).Any(r => r.Group == group && r.Key == key)) return "already added";
            if (rec == null)
            {
                // Custom: greyed when it's ticked Find copies (Custom) in Settings
                bool on = group ? _t.IgnoreGroups.FirstOrDefault(g => g.Id == key)?.Find == true
                                : IgnoreSets.UseOf(_t, key[(key.StartsWith("file:") ? 5 : 7)..], key.StartsWith("file:")).Find;
                return on ? "ticked Find copies (Custom) in Settings" : null;
            }
            return IgnoreSets.LinkOf(rec, group, key) is { Find: true } ? "this folder pair already uses it" : null;
        }, (chosen, a, b) =>
        {
            var refs = FindRefsFor(Pair().Key);
            foreach (var (group, key) in chosen) refs.Add(new SessionRef { Group = group, Key = key, A = a, B = b });
            addedA |= a;
            addedB |= b;
            Rebuild();
        }, sides: true);
        refreshPicker = pickerRefresh;
        pairBox.SelectionChanged += (_, _) => pickerRefresh();
        d.Body.Children.Add(pickerView);
        d.AddButton("Close", "accent", () => d.Close(), isCancel: true);
        await d.ShowDialog(Win);
        return new IgnoreChange(addedA, addedB, removed);
    }

    /// <summary>Picks a folder inside <paramref name="baseDir"/> and returns its path relative to it.</summary>
    async Task<string?> PickSubfolder(string? baseDir, string title)
    {
        if (baseDir == null || !Directory.Exists(baseDir)) { Win.ShowToast("That folder isn't available (is the target connected?).", error: true); return null; }
        var p = await Dialogs.PickFolder(Win, title, baseDir);
        if (p == null) return null;
        if (!PathUtil.IsSameOrInside(p, baseDir) || PathUtil.Cmp.Equals(PathUtil.Normalize(p), PathUtil.Normalize(baseDir)))
        {
            Win.ShowToast("Pick a folder inside it.", error: true);
            return null;
        }
        return Path.GetRelativePath(PathUtil.Normalize(baseDir), PathUtil.Normalize(p));
    }

    /// <summary>Picks a file inside <paramref name="baseDir"/> and returns its "this file only" rule.</summary>
    async Task<string?> PickFileInside(string? baseDir, string title)
    {
        if (baseDir == null || !Directory.Exists(baseDir)) { Win.ShowToast("That folder isn't available (is the target connected?).", error: true); return null; }
        var p = await Dialogs.PickFile(Win, title, baseDir);
        if (p == null) return null;
        if (!PathUtil.IsSameOrInside(p, baseDir)) { Win.ShowToast("Pick a file inside it.", error: true); return null; }
        return IgnoreRules.PathRule(Path.GetRelativePath(PathUtil.Normalize(baseDir), PathUtil.Normalize(p)));
    }

    async void FindRecordClick(object? s, RoutedEventArgs e)
    {
        if (SelectedRecord is not Record r) { Win.ShowToast("Select a folder pair first.", error: true); return; }
        await FindWith("record", r.Id);
    }

    async void FindPresetClick(object? s, RoutedEventArgs e)
    {
        if (SelectedPreset is not Preset p) { Win.ShowToast("Select a pair group first.", error: true); return; }
        await FindWith("preset", p.Id);
    }

    async Task FindWith(string kind, string id)
    {
        var opt = (FindSourceBox.ItemsSource as List<SourceOption>)?.FirstOrDefault(o => o.Kind == kind && o.Id == id);
        if (opt == null) return;
        FindSourceBox.SelectedItem = opt;
        SelectTab(TabFind);
        await RunFind();
    }

    async void FindBrowseA(object? s, RoutedEventArgs e)
    {
        var p = await Dialogs.PickFolder(Win, "Path A: folder on the PC", string.IsNullOrWhiteSpace(FindA.Text) ? _t.DownloadPath : FindA.Text);
        if (p != null) FindA.Text = PathUtil.Normalize(p);
    }

    async void FindBrowseB(object? s, RoutedEventArgs e)
    {
        if (_root == null) { Win.ShowToast("Connect the target to browse it; you can type the folder instead.", error: true); return; }
        var start = Path.Combine(_root, FindB.Text ?? "");
        var p = await Dialogs.PickFolder(Win, "Path B: folder in the target", Directory.Exists(start) ? start : _root);
        if (p == null) return;
        if (!PathUtil.IsSameOrInside(p, _root)) { Win.ShowToast("Pick a folder inside the target.", error: true); return; }
        var rel = Path.GetRelativePath(_root, PathUtil.Normalize(p));
        FindB.Text = rel == "." ? "" : rel;
    }

    /// <summary>One search: a PC folder (A) against a folder in the target (B, with all its subfolders).</summary>
    sealed record FindJob(string Name, string A, string BRel, string IgnA, string IgnB, string Key, string FileA = "", string FileB = "", string? RecordId = null);

    async void FindClick(object? s, RoutedEventArgs? e) => await RunFind();

    /// <summary>One side's rules for a search: the Settings rules and groups for Find copies (each on its Find side), the
    /// typed session lists and the session's Settings references.</summary>
    IgnoreRules FindRules(string key, string? recordId, bool a)
    {
        var pair = _t.Records.FirstOrDefault(r => r.Id == recordId);
        var (folders, files) = (a ? GetIgnores(key).A : GetIgnores(key).B, a ? GetFileIgnores(key).A : GetFileIgnores(key).B);
        return new(IgnoreSets.CollectFind(_t, pair, a)
            .Concat((ParseIgnores(folders, out _) ?? new()).Select(r => new IgnoreSpec(r, false)))
            .Concat((ParseIgnores(files, out _) ?? new()).Select(r => new IgnoreSpec(r, true)))
            .Concat(FindRefsFor(key).Where(r => a ? r.A : r.B).SelectMany(RefSpecs)));
    }

    /// <summary>After the ignore lists of the shown results changed: rules added to Path A only take the rows out at once;
    /// anything else (Path B, or removed) searches again, keeping the ticks.</summary>
    async Task AfterFindIgnoreChange(IgnoreChange c, IEnumerable<string> keys)
    {
        if (!c.Any || _findRows.Count == 0 || !keys.Any(_findKeyRecord.ContainsKey)) return;
        if (c.Removed || c.AddedB) { await RunFind(keep: true); return; }
        int before = _findRows.Count;
        var rules = new Dictionary<string, IgnoreRules>();
        _findRows = _findRows.Where(r =>
        {
            if (!rules.TryGetValue(r.IgnoreKey, out var rr))
                rules[r.IgnoreKey] = rr = FindRules(r.IgnoreKey, _findKeyRecord.GetValueOrDefault(r.IgnoreKey), true).WithRoot(r.ARoot);
            return !rr.IsUnderIgnored(r.Item.Query.RelPath, false);
        }).ToList();
        RebuildFind();
        if (before > _findRows.Count) Win.ShowToast($"{Ui.N(before - _findRows.Count, "file", "files")} left out of the results");
    }

    static string Counts(IEnumerable<FindItem> items)
    {
        var l = items.ToList();
        return $"{l.Count(f => f.Status == FindStatus.NotFound):N0} not found · {l.Count(f => f.Status == FindStatus.Similar):N0} similar · {l.Count(f => f.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed):N0} found elsewhere · {l.Count(f => f.Status == FindStatus.SamePlace):N0} same place";
    }

    async Task RunFind(bool keep = false)
    {
        if (_busy) return;
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        var o = FindSource;
        var jobs = new List<FindJob>();
        if (o.Kind == "custom")
        {
            var ci = GetIgnores(IgnoreKey(null));
            var cf = GetFileIgnores(IgnoreKey(null));
            jobs.Add(new FindJob("", (FindA.Text ?? "").Trim(), PathUtil.CleanRel(FindB.Text ?? ""), ci.A, ci.B, IgnoreKey(null), cf.A, cf.B));
        }
        else
        {
            foreach (var r in FindRecords(o)) { var ri = GetIgnores(IgnoreKey(r.Id)); var rf = GetFileIgnores(IgnoreKey(r.Id)); jobs.Add(new FindJob(r.Name, r.PcFolder, PathUtil.CleanRel(r.TargetSubPath), ri.A, ri.B, IgnoreKey(r.Id), rf.A, rf.B, r.Id)); }
            if (jobs.Count == 0) { await Dialogs.Message(Win, "Nothing to search", o.Kind == "preset" ? "This pair group has no folder pairs." : "This folder pair no longer exists.", error: true); return; }
        }
        foreach (var j in jobs)
        {
            var who = j.Name.Length > 0 ? $"\"{j.Name}\": " : "";
            if (j.A.Length == 0 || !Path.IsPathFullyQualified(j.A) || !Directory.Exists(j.A)) { await Dialogs.Message(Win, "Path A", $"{who}Path A must be an existing folder on the PC.\n{j.A}", error: true); return; }
            if (j.BRel.Length > 0 && TargetLocator.CheckSubPath(j.BRel) is string bad) { await Dialogs.Message(Win, "Path B", who + bad, error: true); return; }
            if (TargetLocator.CheckNotInside(j.A, _root) is string nested) { await Dialogs.Message(Win, "Path A", who + nested, error: true); return; }
            var b = j.BRel.Length == 0 ? _root : Path.Combine(_root, j.BRel);
            // a custom Path B must exist; a folder pair's folder may not be backed up yet (then nothing is found)
            if (o.Kind == "custom" && !Directory.Exists(b)) { await Dialogs.Message(Win, "Path B", $"This folder isn't in the target:\n{b}", error: true); return; }
            if (ParseIgnores(j.IgnA, out var errA) == null) { await Dialogs.Message(Win, "Ignore in A", who + errA, error: true); return; }
            if (ParseIgnores(j.IgnB, out var errB) == null) { await Dialogs.Message(Win, "Ignore in B", who + errB, error: true); return; }
            if (ParseIgnores(j.FileA, out var errFA) == null) { await Dialogs.Message(Win, "Ignore files in A", who + errFA, error: true); return; }
            if (ParseIgnores(j.FileB, out var errFB) == null) { await Dialogs.Message(Win, "Ignore files in B", who + errFB, error: true); return; }
        }

        bool content = FindContent.IsChecked == true;
        var root = _root;
        var ct = BeginWork("Searching for copies…");
        var results = new List<(FindJob Job, string B, List<FindItem> Found)>();
        try
        {
            foreach (var j in jobs)
            {
                var a = PathUtil.Normalize(j.A);
                var b = j.BRel.Length == 0 ? root : Path.Combine(root, j.BRel);
                // the rules for Find copies from Settings, the groups linked to the folder pair, and this session's own lists
                var rulesA = FindRules(j.Key, j.RecordId, true);
                var rulesB = FindRules(j.Key, j.RecordId, false);
                var found = await Task.Run(() =>
                {
                    SetProgressText($"Scanning {a}…");
                    // a Path A that contains the target: the target is skipped, so the backup isn't taken for PC files
                    var src = Scanner.Scan(a, new ScanOptions { Rules = rulesA.WithRoot(a), SkipFolders = TargetLocator.SkipFor(a, root) }, ct, n => SetProgressText($"Scanning {a}… {n:N0} files"));
                    SetProgressText($"Scanning {b}…");
                    var dst = Scanner.Scan(b, new ScanOptions { Rules = rulesB.WithRoot(b), IgnoreAppFoldersAtRoot = j.BRel.Length == 0 }, ct, n => SetProgressText($"Scanning {b}… {n:N0} files"));
                    return CopyFinder.Find(CopyFinder.QueriesFor(src), dst, content, ct, SetProgressText);
                }, ct);
                results.Add((j, b, found));
            }
        }
        catch (OperationCanceledException) { EndWork(); Win.ShowToast("Search cancelled"); return; }
        catch (Exception ex) { EndWork(); await Dialogs.Message(Win, "Search failed", ex.Message, error: true); return; }
        var took = EndWork();

        var ticked = keep ? _findRows.Where(r => r.IsChecked).Select(r => (r.IgnoreKey, r.Item.Query.RelPath.ToLowerInvariant())).ToHashSet() : new();
        _findKeyRecord.Clear();
        foreach (var j in jobs) _findKeyRecord[j.Key] = j.RecordId;
        _findGrouped = o.Kind == "preset";
        _findPairs.Shown.Clear();
        _findCollapsed.Clear();
        _findRows = results.SelectMany(r =>
        {
            var used = IgnoreSets.Describe(_t, _t.Records.FirstOrDefault(x => x.Id == r.Job.RecordId), find: true);
            var header = $"{r.Job.Name}   —   {Counts(r.Found)}" + (Directory.Exists(r.B) ? "" : "   (its folder isn't in the target yet)")
                + (used.Length > 0 ? "   · ignores: " + used : "");
            return r.Found.Select(f => new FindRow { Item = f, BRoot = r.B, PairName = r.Job.Name, Group = header, IgnoreKey = r.Job.Key,
                ARoot = PathUtil.Normalize(r.Job.A), BRel = r.Job.BRel, Changed = QueueFindTotals });
        }).ToList();
        foreach (var r in _findRows)
            if (r.CanTick && ticked.Contains((r.IgnoreKey, r.Item.Query.RelPath.ToLowerInvariant()))) r.IsChecked = true;
        var skipped = jobs.Where(j => TargetLocator.Contains(PathUtil.Normalize(j.A), root)).Select(j => (j.Name.Length > 0 ? j.Name + ": " : "") + PathUtil.Normalize(j.A)).ToList();
        FindNote.Text = skipped.Count == 0 ? "" : $"Path A contains the target: {root} was skipped in Path A ({string.Join("; ", skipped)}).";
        FindNote.IsVisible = skipped.Count > 0;
        BuildPairChips(FindPairChips, _findGrouped ? results.Select(r => (r.Job.Name, r.Found.Count)).ToList() : new List<(string, int)>(), _findPairs, RebuildFind, "FindPair");
        RebuildFind();
        if (keep) { Win.ShowToast("Searched again with the changed ignore lists"); return; }
        var all = results.SelectMany(r => r.Found).ToList();
        var summary = Counts(all);
        var title = o.Kind == "custom" ? $"Find copies · {jobs[0].A} in {(jobs[0].BRel.Length == 0 ? root : Path.Combine(root, jobs[0].BRel))}" : $"Find copies · {o.Display}";
        AddHistory(HistoryKind.Compare, title, summary, all.Count, 0, 0, false, null, null);
        NotifyIfLong(took, "Find copies finished", $"{_t.Label}: {summary}");
    }

    void FindFilterClick(object? s, RoutedEventArgs e) => RebuildFind();
    void FindTypeChanged(object? s, SelectionChangedEventArgs e) { if (IsInitialized && FindTypeBox.ItemsSource != null) RebuildFind(); }

    DispatcherTimer? _findSearchTimer;
    void FindSearchChanged(object? s, TextChangedEventArgs e)
    {
        _findSearchTimer?.Stop();
        _findSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _findSearchTimer.Tick += (_, _) => { _findSearchTimer!.Stop(); RebuildFind(); };
        _findSearchTimer.Start();
    }

    bool FindShown(FindRow r)
    {
        bool status = r.Item.Status switch
        {
            FindStatus.NotFound => FfMissing.IsChecked == true,
            FindStatus.Similar => FfSimilar.IsChecked == true,
            FindStatus.SamePlace => FfSame.IsChecked == true,
            _ => FfElsewhere.IsChecked == true,
        };
        var q = (FindSearch.Text ?? "").Trim();
        var type = FindTypeBox.SelectedIndex > 0 ? FindTypeBox.SelectedItem as string : null;
        if (type != null && FileTypes.GroupOf(r.Item.Query.RelPath) != type) return false;
        return status && FindPairShown(r) && (q.Length == 0 || r.PathText.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Item.Locations.Any(l => l.Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    void RebuildFind()
    {
        var anchor = AnchorRow(FindGrid);
        var view = _findRows.Where(FindShown).ToList();
        _findView = view;
        if (_findGrouped)
        {
            // pair groups: one collapsible section per folder pair; collapsed ones stay collapsed
            var cv = new DataGridCollectionView(view);
            cv.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(FindRow.Group)));
            FindGrid.ItemsSource = cv;
            RestoreCollapsedGroups(FindGrid, cv, _findCollapsed);
        }
        else FindGrid.ItemsSource = view;
        KeepInView(FindGrid, anchor, view);
        UpdateFindTicked();
        var pairRows = _findRows.Where(FindPairShown).ToList(); // counts and totals for the folder pairs shown
        int Count(params FindStatus[] st) => pairRows.Count(r => st.Contains(r.Item.Status));
        FfMissing.Content = $"Not found {Count(FindStatus.NotFound):N0}";
        FfSimilar.Content = $"Similar {Count(FindStatus.Similar):N0}";
        FfElsewhere.Content = $"Found elsewhere {Count(FindStatus.FoundElsewhere, FindStatus.FoundRenamed):N0}";
        FfSame.Content = $"Same place {Count(FindStatus.SamePlace):N0}";
        FindEmpty.IsVisible = view.Count == 0;
        if (_findRows.Count > 0 && view.Count == 0)
            FindEmpty.Text = Count(FindStatus.NotFound, FindStatus.Similar) == 0 ? "Every file in Path A is already in Path B ✓" : "Nothing matches the filters.";
        long missingBytes = pairRows.Where(r => r.Item.Status == FindStatus.NotFound).Sum(r => r.Item.Query.Size);
        string pairsPart = _findGrouped && !_findPairs.All ? $" (in {_findPairs.Shown.Count} of {_findRows.Select(r => r.PairName).Distinct().Count()} folder pairs)" : "";
        FindTotals.Text = _findRows.Count == 0 ? "Search first."
            : $"{pairRows.Count:N0} files in Path A{pairsPart} · not found anywhere in Path B: {Count(FindStatus.NotFound):N0} ({PathUtil.FormatBytes(missingBytes)}) · similar (same name, different size): {Count(FindStatus.Similar):N0} · found in another folder: {Count(FindStatus.FoundElsewhere, FindStatus.FoundRenamed):N0} · same place: {Count(FindStatus.SamePlace):N0}";
    }

    /// <summary>The rows shown now (after filters), in order.</summary>
    public List<FindRow> FindView => _findView;
    List<FindRow> _findView = new();

    FindRow? SelectedFind => FindGrid.SelectedItem as FindRow;

    /// <summary>The copy in the target a row points to: the file it was just backed up to, else the first one found.</summary>
    string? FoundCopyPath(FindRow r) =>
        r.BackedUp && _root != null ? Path.Combine(_root, r.BackedUpTo!)
        : r.Item.Locations.Count > 0 ? Path.Combine(r.BRoot, r.Item.Locations[0]) : null;

    void FindCtxOpenPc(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is FindRow r) MainWindow.OpenInExplorer(r.Item.Query.SourcePath, select: true);
    }

    void FindCtxOpenFound(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is FindRow r && FoundCopyPath(r) is string p) MainWindow.OpenInExplorer(p, select: true);
        else Win.ShowToast("No copy found for this file.", error: true);
    }

    async void FindCtxCopy(object? s, RoutedEventArgs e)
    {
        var rows = FindGrid.SelectedItems.OfType<FindRow>().ToList();
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (rows.Count == 0 || clip == null) return;
        await clip.SetTextAsync(string.Join(Environment.NewLine, rows.Select(r => r.Item.Query.SourcePath)));
        Win.ShowToast("Path copied");
    }

    async void FindExportClick(object? s, RoutedEventArgs e)
    {
        if (_findRows.Count == 0) { Win.ShowToast("Search first, then export.", error: true); return; }
        var file = await Win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Find copies results",
            SuggestedFileName = $"{Sanitize(_t.Label)}_find-copies_{DateTime.Now:yyyy-MM-dd_HHmm}.csv",
            DefaultExtension = "csv",
            FileTypeChoices = new[] { new FilePickerFileType("CSV") { Patterns = new[] { "*.csv" } } },
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return;
        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Folder pair,Status,File in Path A,Size (bytes),Found at (in Path B)\n");
        foreach (var r in _findRows.Where(FindShown))
            sb.AppendLine(string.Join(",", Q(r.PairName), Q(r.StatusText), Q(r.PathText), r.Item.Query.Size, Q(string.Join(" | ", r.Item.Locations))));
        try
        {
            await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
            Win.ShowToast("Exported to " + Path.GetFileName(path));
        }
        catch (Exception ex) { await Dialogs.Message(Win, "Export failed", ex.Message, error: true); }
    }

    // ---------- from the Compare tab: look for the New files anywhere in the target ----------

    async void SearchWholeClick(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_results.Count == 0) { Win.ShowToast("Compare first (F5).", error: true); return; }
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        var newRows = _rows.SelectMany(r => r.Leaves).Where(l => l.Item.Status == ItemStatus.New).ToList();
        if (newRows.Count == 0) { await Dialogs.Message(Win, "No new files", "There are no new files to look for."); return; }

        var d = new DialogWindow("Search whole backup", 560);
        d.Body.Children.Add(Ui.Text($"Look for the {Ui.N(newRows.Count, "new file", "new files")} anywhere in \"{_t.Label}\", in every folder. Files already backed up in another folder are unticked, so they aren't backed up twice. You can tick them again."));
        var content = new CheckBox { Content = "Also find renamed copies (compare contents: slower)", IsChecked = FindContent.IsChecked == true };
        d.Body.Children.Add(content);
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Search", "accent", () => { go = true; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;

        var root = _root;
        var rules = Rules;
        bool byContent = content.IsChecked == true;
        var queries = newRows.Select(r => new FindQuery(r.SourcePath, PathUtil.JoinRel(r.Result.Session.TargetSubPath, r.Item.RelPath), r.Item.Size, r.Item.SourceTimeUtc ?? default)).ToList();
        var ct = BeginWork("Searching the whole backup…");
        List<FindItem> found;
        try
        {
            found = await Task.Run(() =>
            {
                SetProgressText($"Scanning {root}…");
                var dst = Scanner.Scan(root, new ScanOptions { Rules = rules.WithRoot(root), IgnoreAppFoldersAtRoot = true }, ct, n => SetProgressText($"Scanning {root}… {n:N0} files"));
                return CopyFinder.Find(queries, dst, byContent, ct, SetProgressText);
            }, ct);
        }
        catch (OperationCanceledException) { EndWork(); Win.ShowToast("Search cancelled"); return; }
        catch (Exception ex) { EndWork(); await Dialogs.Message(Win, "Search failed", ex.Message, error: true); return; }
        EndWork();

        int unticked = 0, similar = 0;
        for (int i = 0; i < newRows.Count; i++)
        {
            var f = found[i];
            var row = newRows[i];
            if (f.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed or FindStatus.SamePlace)
            {
                row.FoundElsewhere = $"already in backup: {f.Locations[0]}{(f.Locations.Count > 1 ? $" (+{f.Locations.Count - 1})" : "")}{(f.Status == FindStatus.FoundRenamed ? " (renamed)" : "")}";
                if (row.IsChecked == true) { row.IsChecked = false; unticked++; }
            }
            else if (f.Status == FindStatus.Similar)
            {
                row.FoundElsewhere = $"same name, other size in backup: {f.Locations[0]}";
                similar++;
            }
            else row.FoundElsewhere = null;
        }
        RebuildView();
        int foundCount = found.Count(f => f.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed or FindStatus.SamePlace);
        await Dialogs.Message(Win, "Search finished",
            $"{Ui.N(foundCount, "new file is", "new files are")} already in the backup in another folder ({unticked:N0} unticked).\n" +
            $"{Ui.N(similar, "file has", "files have")} a file with the same name but another size (still ticked).\n" +
            $"{Ui.N(found.Count - foundCount - similar, "file isn't", "files aren't")} in the backup anywhere.\n\nSee the Note column for where each one is.");
    }

    // ---------- ticking Not found files ----------

    bool _findTotalsQueued;
    void QueueFindTotals()
    {
        if (_findTotalsQueued) return;
        _findTotalsQueued = true;
        Dispatcher.UIThread.Post(() => { _findTotalsQueued = false; UpdateFindTicked(); }, DispatcherPriority.Background);
    }

    /// <summary>What Back up copies: the ticked Not found files, in the folder pairs shown.</summary>
    List<FindRow> FindTicked => _findRows.Where(r => r.IsChecked && r.CanTick && FindPairShown(r)).ToList();

    void UpdateFindTicked()
    {
        var ticked = FindTicked;
        int hidden = _findGrouped && !_findPairs.All ? _findRows.Count(r => r.IsChecked && r.CanTick && !FindPairShown(r)) : 0;
        int done = _findRows.Count(r => r.BackedUp);
        FindTickedText.Text = _findRows.Count == 0 ? "Tick Not found files to back them up into Path B"
            : $"Ticked: {Ui.N(ticked.Count, "file", "files")} · {PathUtil.FormatBytes(ticked.Sum(r => r.Item.Query.Size))}"
              + (hidden > 0 ? $" · {hidden:N0} more ticked in hidden pairs (not backed up)" : "")
              + (done > 0 ? $" · {done:N0} backed up already" : "");
        FindBackupBtn.Content = ticked.Count > 0 ? "Back up " + Ui.N(ticked.Count, "file", "files") + "…" : "Back up ticked…";
        _findTicks?.RefreshAll();
    }

    void FindTickAllClick(object? s, RoutedEventArgs e)
    {
        foreach (var r in _findView.Where(r => r.CanTick)) r.IsChecked = true;
        UpdateFindTicked();
    }

    void FindUntickAllClick(object? s, RoutedEventArgs e)
    {
        foreach (var r in _findRows) r.IsChecked = false;
        UpdateFindTicked();
    }
}
