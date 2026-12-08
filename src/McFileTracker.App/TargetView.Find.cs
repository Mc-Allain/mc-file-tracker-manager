using System.Text;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A row of the Find copies results.</summary>
public sealed class FindRow
{
    public FindItem Item { get; init; } = null!;
    public string BRoot { get; init; } = "";
    /// <summary>The folder pair it came from (pair groups only).</summary>
    public string PairName { get; init; } = "";
    /// <summary>Whose Ignore in A/B lists this row's search used (Custom or its folder pair).</summary>
    public string IgnoreKey { get; init; } = "";
    /// <summary>Section header for pair groups: the folder pair's name and its counts.</summary>
    public string Group { get; set; } = "";
    public string StatusText => Item.Status switch
    {
        FindStatus.NotFound => "Not found",
        FindStatus.Similar => "Similar",
        FindStatus.FoundElsewhere => "Found elsewhere",
        FindStatus.FoundRenamed => "Found (renamed)",
        _ => "Same place",
    };
    public bool IsFound => Item.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed;
    public bool IsSamePlace => Item.Status == FindStatus.SamePlace;
    public bool IsMissingOrSimilar => Item.Status is FindStatus.NotFound or FindStatus.Similar;
    public string PathText => Item.Query.RelPath;
    public string SizeText => PathUtil.FormatBytes(Item.Query.Size);
    public string FoundAt => Item.Locations.Count == 0 ? (Item.Status == FindStatus.NotFound ? "not in Path B" : "")
        : Item.Locations[0] + (Item.Locations.Count > 1 ? $"   (+{Item.Locations.Count - 1} more)" : "")
          + (Item.Status == FindStatus.Similar ? "   · same name, different size" : "");
    public string? AllLocations => Item.Locations.Count == 0 ? null : string.Join("\n", Item.Locations);
}

public partial class TargetView
{
    List<FindRow> _findRows = new();
    bool _findGrouped;
    bool _refreshingFindSources;

    void InitFind()
    {
        FindA.Text = _t.DownloadPath;
        InitIgnoreBoxes();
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
    bool _loadingIgnores;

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

    void InitIgnoreBoxes()
    {
        FindIgnA.TextChanged += (_, _) => { if (!_loadingIgnores) SetIgnores(SingleIgnoreKey(), FindIgnA.Text, null); };
        FindIgnB.TextChanged += (_, _) => { if (!_loadingIgnores) SetIgnores(SingleIgnoreKey(), null, FindIgnB.Text); };
        FindIgnFA.TextChanged += (_, _) => { if (!_loadingIgnores) SetFileIgnores(SingleIgnoreKey(), FindIgnFA.Text, null); };
        FindIgnFB.TextChanged += (_, _) => { if (!_loadingIgnores) SetFileIgnores(SingleIgnoreKey(), null, FindIgnFB.Text); };
    }

    /// <summary>Whose lists the two boxes on the tab show: Custom, the folder pair, or a pair group's only folder pair.</summary>
    string SingleIgnoreKey()
    {
        var o = FindSource;
        if (o.Kind == "custom") return IgnoreKey(null);
        var recs = FindRecords(o);
        return IgnoreKey(recs.Count > 0 ? recs[0].Id : null);
    }

    /// <summary>Custom and a single folder pair: two boxes on the tab. A pair group with 2+ folder pairs: a button
    /// that opens the ignored-folders dialog.</summary>
    void ShowIgnoreBoxes(SourceOption o)
    {
        bool group = o.Kind == "preset" && FindRecords(o).Count >= 2;
        foreach (var c in new Control[] { FindIgnA, FindIgnB, FindIgnABtn, FindIgnBBtn, FindIgnALabel, FindIgnBLabel,
                     FindIgnFA, FindIgnFB, FindIgnFABtn, FindIgnFBBtn, FindIgnFALabel, FindIgnFBLabel }) c.IsVisible = !group;
        FindIgnoreGroup.IsVisible = group;
        FindIgnoreGroup.Children.Clear();
        if (!group)
        {
            _loadingIgnores = true;
            var (a, b) = GetIgnores(SingleIgnoreKey());
            FindIgnA.Text = a;
            FindIgnB.Text = b;
            var (fa, fb) = GetFileIgnores(SingleIgnoreKey());
            FindIgnFA.Text = fa;
            FindIgnFB.Text = fb;
            _loadingIgnores = false;
            return;
        }
        var recs = FindRecords(o);
        int Total(string k) => IgnoreList(k, true).Count + IgnoreList(k, false).Count + IgnoreList(k, true, true).Count + IgnoreList(k, false, true).Count;
        int n = recs.Sum(r => Total(IgnoreKey(r.Id)));
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var btn = Ui.Button($"Ignored folders… ({n})", "ghost", async (_, _) => { await IgnoreDialog(recs); ShowIgnoreBoxes(FindSource); });
        btn.Name = "FindIgnoreDialogBtn";
        row.Children.Add(btn);
        var summary = string.Join("  ·  ", recs
            .Select(r => (r.Name, A: IgnoreList(IgnoreKey(r.Id), true).Count + IgnoreList(IgnoreKey(r.Id), true, true).Count,
                                  B: IgnoreList(IgnoreKey(r.Id), false).Count + IgnoreList(IgnoreKey(r.Id), false, true).Count))
            .Where(x => x.A + x.B > 0)
            .Select(x => $"{x.Name}: {x.A} in A, {x.B} in B"));
        var sumText = Ui.Text(summary.Length > 0 ? summary : "No ignored folders for this pair group's folder pairs.", "muted", "small");
        sumText.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        row.Children.Add(sumText);
        FindIgnoreGroup.Children.Add(row);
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

    /// <summary>Ignored folders of a pair group's folder pairs: shows only the pairs that have some, each entry with ✕;
    /// "+ Add" picks the folder pair, then A or B, then a folder (picker) or a typed name.</summary>
    async Task IgnoreDialog(List<Record> recs)
    {
        var d = new DialogWindow("Ignored folders for Find copies", 680);
        d.Body.Children.Add(Ui.Text("Folders skipped in this search, per folder pair. Kept until the app closes. A name (Temp) skips that folder at any depth; a path with \\ counts from the folder pair's folder; * and ? are wildcards.", "muted"));
        var list = new StackPanel { Spacing = 10 };
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 300, Content = list });

        void Rebuild()
        {
            list.Children.Clear();
            bool any = false;
            foreach (var r in recs)
            {
                var key = IgnoreKey(r.Id);
                var a = IgnoreList(key, true);
                var b = IgnoreList(key, false);
                var fa = IgnoreList(key, true, true);
                var fb = IgnoreList(key, false, true);
                if (a.Count + b.Count + fa.Count + fb.Count == 0) continue;
                any = true;
                var box = new StackPanel { Spacing = 3 };
                box.Children.Add(Ui.Text(r.Name, "h"));
                void Entries(List<string> items, bool isA, bool files = false)
                {
                    foreach (var item in items)
                    {
                        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto"), ColumnSpacing = 8 };
                        var side = Ui.Text((isA ? "A (PC side)" : "B (target side)") + (files ? " · file" : " · folder"), "muted", "small");
                        side.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                        g.Children.Add(side);
                        var t = Ui.Text(item, "mono");
                        t.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                        Grid.SetColumn(t, 1);
                        g.Children.Add(t);
                        var rm = Ui.Button("✕", "plain small danger", (_, _) =>
                        {
                            var cur = IgnoreList(key, isA, files);
                            cur.RemoveAll(x => PathUtil.Cmp.Equals(x, item));
                            SetIgnoreList(key, isA, cur, files);
                            Rebuild();
                        });
                        ToolTip.SetTip(rm, "Stop ignoring it");
                        Grid.SetColumn(rm, 2);
                        g.Children.Add(rm);
                        box.Children.Add(g);
                    }
                }
                Entries(a, true);
                Entries(b, false);
                Entries(fa, true, true);
                Entries(fb, false, true);
                list.Children.Add(box);
            }
            if (!any) list.Children.Add(Ui.Text("Nothing ignored yet. Add a folder or file below.", "muted"));
        }
        Rebuild();

        // + Add: folder pair, side, folder
        var add = new Border { Padding = new Avalonia.Thickness(10), CornerRadius = new Avalonia.CornerRadius(8), Background = Ui.Brush("Panel2") };
        var form = new StackPanel { Spacing = 8 };
        form.Children.Add(Ui.Text("+ Add ignored folder or file", "h"));
        var pairBox = new ComboBox { ItemsSource = recs.Select(r => r.Name).ToList(), SelectedIndex = 0, MinWidth = 220, Name = "IgnPair" };
        var sideA = new RadioButton { GroupName = "ignside", Content = "A (PC side)", IsChecked = true, Name = "IgnSideA" };
        var sideB = new RadioButton { GroupName = "ignside", Content = "B (target side)", Name = "IgnSideB" };
        var r1 = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
        r1.Children.Add(pairBox); r1.Children.Add(sideA); r1.Children.Add(sideB);
        form.Children.Add(r1);
        var kindFolder = new RadioButton { GroupName = "ignkind", Content = "Folder", IsChecked = true, Name = "IgnKindFolder" };
        var kindFile = new RadioButton { GroupName = "ignkind", Content = "File", Name = "IgnKindFile" };
        form.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { kindFolder, kindFile } });
        var nameBox = new TextBox { Watermark = "Name or path, e.g. Temp, Projects\\old, *.tmp or \\notes.txt", Name = "IgnName" };
        nameBox.Classes.Add("mono");
        var err = Ui.Err("");
        err.IsVisible = false;
        Record Pair() => recs[Math.Max(0, pairBox.SelectedIndex)];
        var browse = Ui.Button("Browse…", "ghost", async (_, _) =>
        {
            var r = Pair();
            bool isA = sideA.IsChecked == true;
            var baseDir = isA ? r.PcFolder : (_root == null ? null : Path.Combine(_root, r.TargetSubPath));
            var rel = kindFile.IsChecked == true
                ? await PickFileInside(baseDir, isA ? $"{r.Name}: file inside its PC folder to skip" : $"{r.Name}: file inside its target folder to skip")
                : await PickSubfolder(baseDir, isA ? $"{r.Name}: folder inside its PC folder to skip" : $"{r.Name}: folder inside its target folder to skip");
            if (rel != null) nameBox.Text = rel;
        });
        var addBtn = Ui.Button("Add", "accent", (_, _) =>
        {
            var value = (nameBox.Text ?? "").Trim();
            if (ParseIgnores(value, out var e) is not { Count: > 0 } parsed)
            {
                ((TextBlock)err.Child!).Text = e ?? "Enter a folder name or path, or use Browse…";
                err.IsVisible = true;
                return;
            }
            err.IsVisible = false;
            var key = IgnoreKey(Pair().Id);
            bool isA = sideA.IsChecked == true;
            bool files = kindFile.IsChecked == true;
            var cur = IgnoreList(key, isA, files);
            foreach (var p in parsed) if (!cur.Contains(p, PathUtil.Cmp)) cur.Add(p);
            SetIgnoreList(key, isA, cur, files);
            nameBox.Text = "";
            Rebuild();
        });
        addBtn.Name = "IgnAdd";
        var r2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        r2.Children.Add(nameBox);
        Grid.SetColumn(browse, 1); r2.Children.Add(browse);
        Grid.SetColumn(addBtn, 2); r2.Children.Add(addBtn);
        form.Children.Add(r2);
        form.Children.Add(err);
        add.Child = form;
        d.Body.Children.Add(add);
        d.AddButton("Close", "accent", () => d.Close(), isDefault: true, isCancel: true);
        await d.ShowDialog(Win);
    }

    static string AppendIgnore(string? current, string rel)
    {
        var parts = (current ?? "").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (!parts.Contains(rel, PathUtil.Cmp)) parts.Add(rel);
        return string.Join("; ", parts);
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

    string? FindBaseA() => FindSource.Kind == "custom" ? (FindA.Text ?? "").Trim() : FindRecords(FindSource).FirstOrDefault()?.PcFolder;

    string? FindBaseB()
    {
        var sub = FindSource.Kind == "custom" ? PathUtil.CleanRel(FindB.Text ?? "") : FindRecords(FindSource).FirstOrDefault()?.TargetSubPath ?? "";
        return _root == null ? null : sub.Length == 0 ? _root : Path.Combine(_root, sub);
    }

    async void FindIgnAddFA(object? s, RoutedEventArgs e)
    {
        var rel = await PickFileInside(FindBaseA(), "File inside Path A to skip");
        if (rel != null) FindIgnFA.Text = AppendIgnore(FindIgnFA.Text, rel);
    }

    async void FindIgnAddFB(object? s, RoutedEventArgs e)
    {
        var rel = await PickFileInside(FindBaseB(), "File inside Path B to skip");
        if (rel != null) FindIgnFB.Text = AppendIgnore(FindIgnFB.Text, rel);
    }

    async void FindIgnAddA(object? s, RoutedEventArgs e)
    {
        var baseDir = FindSource.Kind == "custom" ? (FindA.Text ?? "").Trim() : FindRecords(FindSource).FirstOrDefault()?.PcFolder;
        var rel = await PickSubfolder(baseDir, "Folder inside Path A to skip");
        if (rel != null) FindIgnA.Text = AppendIgnore(FindIgnA.Text, rel);
    }

    async void FindIgnAddB(object? s, RoutedEventArgs e)
    {
        var sub = FindSource.Kind == "custom" ? PathUtil.CleanRel(FindB.Text ?? "") : FindRecords(FindSource).FirstOrDefault()?.TargetSubPath ?? "";
        var baseDir = _root == null ? null : sub.Length == 0 ? _root : Path.Combine(_root, sub);
        var rel = await PickSubfolder(baseDir, "Folder inside Path B to skip");
        if (rel != null) FindIgnB.Text = AppendIgnore(FindIgnB.Text, rel);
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
    sealed record FindJob(string Name, string A, string BRel, string IgnA, string IgnB, string Key, string FileA = "", string FileB = "");

    async void FindClick(object? s, RoutedEventArgs? e) => await RunFind();

    static string Counts(IEnumerable<FindItem> items)
    {
        var l = items.ToList();
        return $"{l.Count(f => f.Status == FindStatus.NotFound):N0} not found · {l.Count(f => f.Status == FindStatus.Similar):N0} similar · {l.Count(f => f.Status is FindStatus.FoundElsewhere or FindStatus.FoundRenamed):N0} found elsewhere · {l.Count(f => f.Status == FindStatus.SamePlace):N0} same place";
    }

    async Task RunFind()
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
            foreach (var r in FindRecords(o)) { var ri = GetIgnores(IgnoreKey(r.Id)); var rf = GetFileIgnores(IgnoreKey(r.Id)); jobs.Add(new FindJob(r.Name, r.PcFolder, PathUtil.CleanRel(r.TargetSubPath), ri.A, ri.B, IgnoreKey(r.Id), rf.A, rf.B)); }
            if (jobs.Count == 0) { await Dialogs.Message(Win, "Nothing to search", o.Kind == "preset" ? "This pair group has no folder pairs." : "This folder pair no longer exists.", error: true); return; }
        }
        foreach (var j in jobs)
        {
            var who = j.Name.Length > 0 ? $"\"{j.Name}\": " : "";
            if (j.A.Length == 0 || !Path.IsPathFullyQualified(j.A) || !Directory.Exists(j.A)) { await Dialogs.Message(Win, "Path A", $"{who}Path A must be an existing folder on the PC.\n{j.A}", error: true); return; }
            if (j.BRel.Length > 0 && TargetLocator.CheckSubPath(j.BRel) is string bad) { await Dialogs.Message(Win, "Path B", who + bad, error: true); return; }
            if (TargetLocator.CheckNotNested(j.A, _root) is string nested) { await Dialogs.Message(Win, "Path A", who + nested, error: true); return; }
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
                // only the built-in rules and this search's own lists (not the target's Ignored folders)
                var rulesA = new IgnoreRules(ParseIgnores(j.IgnA, out _), ParseIgnores(j.FileA, out _));
                var rulesB = new IgnoreRules(ParseIgnores(j.IgnB, out _), ParseIgnores(j.FileB, out _));
                var found = await Task.Run(() =>
                {
                    SetProgressText($"Scanning {a}…");
                    var src = Scanner.Scan(a, new ScanOptions { Rules = rulesA }, ct, n => SetProgressText($"Scanning {a}… {n:N0} files"));
                    SetProgressText($"Scanning {b}…");
                    var dst = Scanner.Scan(b, new ScanOptions { Rules = rulesB, IgnoreAppFoldersAtRoot = j.BRel.Length == 0 }, ct, n => SetProgressText($"Scanning {b}… {n:N0} files"));
                    return CopyFinder.Find(CopyFinder.QueriesFor(src), dst, content, ct, SetProgressText);
                }, ct);
                results.Add((j, b, found));
            }
        }
        catch (OperationCanceledException) { EndWork(); Win.ShowToast("Search cancelled"); return; }
        catch (Exception ex) { EndWork(); await Dialogs.Message(Win, "Search failed", ex.Message, error: true); return; }
        var took = EndWork();

        _findGrouped = o.Kind == "preset";
        _findRows = results.SelectMany(r =>
        {
            var header = $"{r.Job.Name}   —   {Counts(r.Found)}" + (Directory.Exists(r.B) ? "" : "   (its folder isn't in the target yet)");
            return r.Found.Select(f => new FindRow { Item = f, BRoot = r.B, PairName = r.Job.Name, Group = header, IgnoreKey = r.Job.Key });
        }).ToList();
        RebuildFind();
        var all = results.SelectMany(r => r.Found).ToList();
        var summary = Counts(all);
        var title = o.Kind == "custom" ? $"Find copies · {jobs[0].A} in {(jobs[0].BRel.Length == 0 ? root : Path.Combine(root, jobs[0].BRel))}" : $"Find copies · {o.Display}";
        AddHistory(HistoryKind.Compare, title, summary, all.Count, 0, 0, false, null, null);
        NotifyIfLong(took, "Find copies finished", $"{_t.Label}: {summary}");
    }

    void FindFilterClick(object? s, RoutedEventArgs e) => RebuildFind();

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
        return status && (q.Length == 0 || r.PathText.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Item.Locations.Any(l => l.Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    void RebuildFind()
    {
        var view = _findRows.Where(FindShown).ToList();
        _findView = view;
        if (_findGrouped)
        {
            // pair groups: one collapsible section per folder pair
            var cv = new DataGridCollectionView(view);
            cv.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(FindRow.Group)));
            FindGrid.ItemsSource = cv;
        }
        else FindGrid.ItemsSource = view;
        int Count(params FindStatus[] st) => _findRows.Count(r => st.Contains(r.Item.Status));
        FfMissing.Content = $"Not found {Count(FindStatus.NotFound):N0}";
        FfSimilar.Content = $"Similar {Count(FindStatus.Similar):N0}";
        FfElsewhere.Content = $"Found elsewhere {Count(FindStatus.FoundElsewhere, FindStatus.FoundRenamed):N0}";
        FfSame.Content = $"Same place {Count(FindStatus.SamePlace):N0}";
        FindEmpty.IsVisible = view.Count == 0;
        if (_findRows.Count > 0 && view.Count == 0)
            FindEmpty.Text = Count(FindStatus.NotFound, FindStatus.Similar) == 0 ? "Every file in Path A is already in Path B ✓" : "Nothing matches the filters.";
        long missingBytes = _findRows.Where(r => r.Item.Status == FindStatus.NotFound).Sum(r => r.Item.Query.Size);
        FindTotals.Text = _findRows.Count == 0 ? "Search first."
            : $"{_findRows.Count:N0} files in Path A · not found anywhere in Path B: {Count(FindStatus.NotFound):N0} ({PathUtil.FormatBytes(missingBytes)}) · similar (same name, different size): {Count(FindStatus.Similar):N0} · found in another folder: {Count(FindStatus.FoundElsewhere, FindStatus.FoundRenamed):N0} · same place: {Count(FindStatus.SamePlace):N0}";
    }

    /// <summary>The rows shown now (after filters), in order.</summary>
    public List<FindRow> FindView => _findView;
    List<FindRow> _findView = new();

    FindRow? SelectedFind => FindGrid.SelectedItem as FindRow;

    void FindCtxOpenPc(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is FindRow r) MainWindow.OpenInExplorer(r.Item.Query.SourcePath, select: true);
    }

    void FindCtxOpenFound(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is FindRow r && r.Item.Locations.Count > 0) MainWindow.OpenInExplorer(Path.Combine(r.BRoot, r.Item.Locations[0]), select: true);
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
                var dst = Scanner.Scan(root, new ScanOptions { Rules = rules, IgnoreAppFoldersAtRoot = true }, ct, n => SetProgressText($"Scanning {root}… {n:N0} files"));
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
}
