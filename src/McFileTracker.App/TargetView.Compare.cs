using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

public partial class TargetView
{
    readonly List<CompareResult> _results = new();
    readonly List<ResultRow> _rows = new();
    SourceOption? _currentSource;
    string _sortCol = "Path";
    bool _sortDesc;
    bool _totalsQueued;
    bool _refreshingSources;
    readonly PairFilter _cmpPairs = new();
    readonly HashSet<string> _cmpCollapsed = new();
    /// <summary>The rows in the grid now; expanding a folder inserts into it, so the grid keeps its place.</summary>
    ObservableCollection<ResultRow> _view = new();
    bool CmpGrouped => _results.Count > 1;
    bool PairShown(ResultRow r) => !CmpGrouped || _cmpPairs.Has(r.RecordName);
    /// <summary>Section header → its folder pair (pair groups).</summary>
    readonly Dictionary<string, string> _groupPair = new();
    HeaderTicks _cmpTicks = null!;
    /// <summary>For tests: the section header tickboxes.</summary>
    public HeaderTicks CompareHeaderTicks => _cmpTicks;
    IEnumerable<CompareResult> ShownResults => _results.Where(r => !CmpGrouped || _cmpPairs.Has(r.Session.Name));

    long VideoLimitBytes => (long)(_t.VideoLimitMb * 1024 * 1024);
    /// <summary>The rules ticked for Compare (the download path, the restore tree, Search whole backup).</summary>
    IgnoreRules Rules => IgnoreSets.ForCompare(_t);
    /// <summary>The rules for one compared folder pair: those ticked for Compare, plus the groups linked to the pair.</summary>
    IgnoreRules RulesFor(CompareSession s) =>
        new(IgnoreSets.Collect(_t, _t.Records.FirstOrDefault(r => r.Id == s.RecordId), find: false).Concat(CmpSessionSpecs(s.RecordId)));

    void InitCompare()
    {
        ResultsGrid.SelectionChanged += (_, _) => CmpMenuOpening(null, new System.ComponentModel.CancelEventArgs()); // Open … items follow the row
        TrackCollapsedGroups(ResultsGrid, _cmpCollapsed);
        // its widths are remembered with the sort (SaveGridState)
        GridFit.Attach(ResultsGrid, "", new() { ["Status"] = "StatusText", ["Path"] = "PathText", ["Size"] = "SizeText", ["PC modified"] = "PcDate",
            ["Backup modified"] = "BackupDate", ["Folder pair"] = "RecordName", ["Note"] = "Note" }, SaveGridState);
        // the tickbox on a pair's section header: ticks the files of that pair the filters show; unticks all of its files
        _cmpTicks = new HeaderTicks
        {
            ToolTip = "Tick the files of this folder pair that are shown (untick: all of its files)",
            State = key => PairTickState(key),
            Enabled = key => ShownTickable(key).Any(),
            Toggle = key => TogglePairTicks(key),
        };
        _cmpTicks.Attach(ResultsGrid);
        TypeBox.ItemsSource = new[] { "All types" }.Concat(FileTypes.Groups.Select(g => g.Name)).Append("Other").ToList();
        TypeBox.SelectedIndex = 0;
        _sortCol = Store.Settings.SortColumn;
        _sortDesc = Store.Settings.SortDescending;
        foreach (var col in ResultsGrid.Columns)
        {
            var key = ColumnKey(col);
            if (key.Length > 0 && Store.Settings.ColumnWidths.TryGetValue(key, out var w) && w > 20)
                col.Width = new DataGridLength(w);
        }
        UpdateSortHeaders();
        UpdateTotals();
    }

    static readonly Dictionary<string, double> DefaultWidths = new() { ["Status"] = 145, ["Path"] = 360, ["Size"] = 95, ["PcDate"] = 150, ["BackupDate"] = 155, ["Record"] = 130, ["Note"] = 270 };

    void CtxResetColumns(object? s, RoutedEventArgs e)
    {
        foreach (var col in ResultsGrid.Columns)
            if (DefaultWidths.TryGetValue(ColumnKey(col), out var w)) col.Width = new DataGridLength(w);
        Store.Settings.ColumnWidths.Clear();
        try { Store.SaveSettings(); } catch { }
    }

    static string ColumnKey(DataGridColumn c) => c.SortMemberPath ?? (c.Header as string ?? "");

    void SaveGridState()
    {
        foreach (var col in ResultsGrid.Columns)
        {
            var key = ColumnKey(col);
            if (key.Length > 0 && col.ActualWidth > 20) Store.Settings.ColumnWidths[key] = col.ActualWidth;
        }
        Store.Settings.SortColumn = _sortCol;
        Store.Settings.SortDescending = _sortDesc;
        try { Store.SaveSettings(); } catch { }
    }

    // ---------- what to compare ----------

    void RefreshSources()
    {
        _refreshingSources = true;
        var keep = SourceBox.SelectedItem as SourceOption ?? _currentSource;
        var list = new List<SourceOption>();
        list.Add(new SourceOption { Kind = "download", Display = string.IsNullOrEmpty(_t.DownloadPath) ? "Download path → target root   (pick a download path first)" : $"Download path → target root" });
        foreach (var r in _t.Records) list.Add(new SourceOption { Kind = "record", Id = r.Id, Display = $"Folder pair: {r.Name}" });
        foreach (var p in _t.Presets) list.Add(new SourceOption { Kind = "preset", Id = p.Id, Display = $"Pair group: {p.Name}  ({Ui.N(p.RecordIds.Count, "folder pair", "folder pairs")})" });
        SourceBox.ItemsSource = list;
        SourceBox.SelectedItem = list.FirstOrDefault(o => keep != null && o.Kind == keep.Kind && o.Id == keep.Id) ?? list[0];
        _refreshingSources = false;
        RefreshFindSources();
    }

    void SourceChanged(object? s, SelectionChangedEventArgs e)
    {
        if (_refreshingSources) return;
        ShowCmpIgnoreBox();
        var opt = SourceBox.SelectedItem as SourceOption;
        if (opt == null || _currentSource == null) return;
        if (opt.Kind != _currentSource.Kind || opt.Id != _currentSource.Id)
            ClearResults("Press Compare (F5) to compare this.");
    }

    /// <summary>The folder pairs to compare for a choice, or an error message.</summary>
    (List<CompareSession>? Sessions, string? Error) BuildSessions(SourceOption opt)
    {
        if (_root == null) return (null, "The target isn't connected.");
        var sessions = new List<CompareSession>();
        if (opt.Kind == "download")
        {
            if (string.IsNullOrEmpty(_t.DownloadPath)) return (null, "Pick a download path first.");
            sessions.Add(new CompareSession { Name = "Download path", SourceRoot = _t.DownloadPath, TargetRoot = _root, TargetSubPath = "" });
        }
        else
        {
            IEnumerable<Record> recs = opt.Kind == "record"
                ? _t.Records.Where(r => r.Id == opt.Id)
                : (_t.Presets.FirstOrDefault(p => p.Id == opt.Id)?.RecordIds ?? new()).Select(id => _t.Records.FirstOrDefault(r => r.Id == id)).Where(r => r != null).Cast<Record>();
            foreach (var r in recs)
                sessions.Add(new CompareSession { Name = r.Name, RecordId = r.Id, SourceRoot = r.PcFolder, TargetRoot = _root, TargetSubPath = PathUtil.CleanRel(r.TargetSubPath) });
            if (sessions.Count == 0) return (null, opt.Kind == "preset" ? "This pair group has no folder pairs." : "This folder pair no longer exists.");
        }
        foreach (var s in sessions)
        {
            if (!Directory.Exists(s.SourceRoot)) return (null, $"\"{s.Name}\": the PC folder doesn't exist:\n{s.SourceRoot}");
            // the download path may not contain the target; a folder pair may (the target is skipped)
            var nested = s.RecordId == null ? TargetLocator.CheckNotNested(s.SourceRoot, _root) : TargetLocator.CheckNotInside(s.SourceRoot, _root);
            if (nested != null) return (null, $"\"{s.Name}\": {nested}");
        }
        return (sessions, null);
    }

    async void CompareClick(object? s, RoutedEventArgs? e) => await RunCompare();

    async Task RunCompare(SourceOption? opt = null, bool keep = false)
    {
        if (_busy) return;
        opt ??= SourceBox.SelectedItem as SourceOption;
        if (opt == null) return;
        if (!Connected) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        var (sessions, error) = BuildSessions(opt);
        if (sessions == null)
        {
            if (opt.Kind == "download" && string.IsNullOrEmpty(_t.DownloadPath)) { await AskDownloadPath(firstTime: true); return; }
            await Dialogs.Message(Win, "Can't compare", error!, error: true);
            return;
        }

        var ct = BeginWork("Comparing…");
        var results = new List<CompareResult>();
        try
        {
            foreach (var session in sessions)
            {
                // each side's rules know which folder they scan ("Within" counts from there)
                var rules = RulesFor(session);
                bool atRoot = session.TargetSubPath.Length == 0;
                var srcOpts = new ScanOptions { Rules = rules.WithRoot(session.SourceRoot), IgnoreAppFoldersAtRoot = atRoot, SkipFolders = TargetLocator.SkipFor(session.SourceRoot, session.TargetRoot) };
                var dstOpts = new ScanOptions { Rules = rules.WithRoot(session.TargetCompareRoot), IgnoreAppFoldersAtRoot = atRoot };
                var r = await Task.Run(() => Comparer.Compare(session, srcOpts, dstOpts, ct, SetProgressText), ct);
                results.Add(r);
            }
        }
        catch (OperationCanceledException)
        {
            EndWork();
            Win.ShowToast("Compare cancelled");
            return;
        }
        catch (Exception ex)
        {
            EndWork();
            await Dialogs.Message(Win, "Compare failed", ex.Message, error: true);
            return;
        }
        var took = EndWork();

        var ticks = new Dictionary<(string, string), bool?>();
        if (keep)
            foreach (var leaf in _rows.SelectMany(r => r.Leaves))
                ticks[(leaf.Result.Session.RecordId ?? "", leaf.Item.RelPath.ToLowerInvariant())] = leaf.IsChecked;
        _currentSource = opt;
        _results.Clear();
        _results.AddRange(results);
        _rows.Clear();
        foreach (var r in results)
            foreach (var item in r.Items)
            {
                var row = new ResultRow(item, r, null, r.Session.Name, VideoLimitBytes, QueueTotals);
                if (keep)
                    foreach (var leaf in row.Leaves)
                        if (ticks.TryGetValue((r.Session.RecordId ?? "", leaf.Item.RelPath.ToLowerInvariant()), out var v)) leaf.IsChecked = v ?? false;
                _rows.Add(row);
            }
        // pair groups: one section per folder pair (its name is the section header, so no column for it)
        ResultsGrid.Columns.First(c => c.SortMemberPath == "Record").IsVisible = false;
        _cmpPairs.Shown.Clear();
        _cmpCollapsed.Clear();
        BuildPairChips(CmpPairChips, results.Select(r => (r.Session.Name, r.Items.Sum(i => i.FileCount))).ToList(), _cmpPairs, RebuildView, "CmpPair");
        // every comparison starts with New and Modified only; Unchanged and Only in backup are there to turn on
        if (!keep)
        {
            FNew.IsChecked = true;
            FMod.IsChecked = true;
            FSame.IsChecked = false;
            FGone.IsChecked = false;
        }
        ShowCompareInfo();
        RebuildView();
        UpdateButtons();
        if (keep) { Win.ShowToast("Compared again with the changed ignore lists"); return; }

        int toBackUp = results.Sum(r => r.Count(ItemStatus.New) + r.Count(ItemStatus.NewFolder) + r.Count(ItemStatus.Modified));
        long bytes = results.Sum(r => r.Bytes(ItemStatus.New) + r.Bytes(ItemStatus.NewFolder) + r.Bytes(ItemStatus.Modified));
        var summary = $"{toBackUp:N0} files to back up ({PathUtil.FormatBytes(bytes)})";
        AddHistory(HistoryKind.Compare, opt.Display, summary, toBackUp, bytes, results.Sum(r => r.Source.Errors.Count + r.Backup.Errors.Count), false, null, null);
        NotifyIfLong(took, "Compare finished", $"{_t.Label}: {summary}");
    }

    void ShowCompareInfo()
    {
        var sb = new StringBuilder();
        var warn = new List<string>();
        foreach (var r in _results)
        {
            sb.AppendLine($"{(_results.Count > 1 ? r.Session.Name + ":  " : "")}PC  {r.Session.SourceRoot}   →   backup  {r.Session.TargetCompareRoot}");
            if (!r.Backup.RootExists) warn.Add($"\"{r.Session.TargetCompareRoot}\" doesn't exist in the target yet: everything is new, the folder is created when you back up.");
            if (TargetLocator.Contains(r.Session.SourceRoot, r.Session.TargetRoot))
                sb.AppendLine($"   The PC folder contains the target: {r.Session.TargetRoot} was skipped on the PC side.");
            if (TargetLocator.SameDrive(r.Session.SourceRoot, r.Session.TargetRoot)) warn.Add($"{r.Session.Name}: the PC folder is on the same drive as the backup. If that drive fails, both copies are lost.");
            int errs = r.Source.Errors.Count + r.Backup.Errors.Count;
            if (errs > 0) warn.Add($"{r.Session.Name}: {errs} folders couldn't be read (no permission or in use) and were left out. First: {r.Source.Errors.Concat(r.Backup.Errors).First()}");
            if (r.Source.SkippedOnlineOnly > 0) warn.Add($"{r.Session.Name}: {r.Source.SkippedOnlineOnly:N0} OneDrive online-only files were skipped (they aren't on this PC). Make them \"Always keep on this device\" to back them up.");
            if (r.Source.SkippedLinks + r.Backup.SkippedLinks > 0) warn.Add($"{r.Session.Name}: {r.Source.SkippedLinks + r.Backup.SkippedLinks:N0} shortcuts (symlinks/junctions) were not followed.");
            if (r.FatTimes) sb.AppendLine("   FAT/exFAT drive: times within 2 seconds, or exactly 1 hour apart (daylight saving), count as the same.");
        }
        CompareInfo.Text = sb.ToString().TrimEnd();
        CompareWarn.IsVisible = warn.Count > 0;
        CompareWarnText.Text = string.Join("\n", warn);
    }

    void ClearResults(string message)
    {
        _results.Clear();
        _rows.Clear();
        _currentSource = null;
        CmpPairChips.IsVisible = false;
        CompareInfo.Text = "";
        CompareWarn.IsVisible = false;
        GridEmptyTitle.Text = "Nothing compared yet";
        GridEmptyText.Text = message;
        RebuildView();
        UpdateButtons();
    }

    // ---------- filtering, sorting and the grid ----------

    void FilterClick(object? s, RoutedEventArgs e) => RebuildView();
    void FilterChanged(object? s, SelectionChangedEventArgs e) { if (IsInitialized) RebuildView(); }

    DispatcherTimer? _searchTimer;
    void SearchChanged(object? s, TextChangedEventArgs e)
    {
        _searchTimer?.Stop();
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => { _searchTimer!.Stop(); RebuildView(); };
        _searchTimer.Start();
    }

    bool StatusShown(ItemStatus st) => st switch
    {
        ItemStatus.New or ItemStatus.NewFolder => FNew.IsChecked == true,
        ItemStatus.Modified => FMod.IsChecked == true,
        ItemStatus.Unchanged => FSame.IsChecked == true,
        _ => FGone.IsChecked == true,
    };

    bool LeafMatches(ResultRow r, string? type, string search)
    {
        if (type != null && FileTypes.GroupOf(r.Item.RelPath) != type) return false;
        if (search.Length > 0 && r.Item.RelPath.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) return false;
        return true;
    }

    (string? Type, string Search) Filters()
    {
        var type = TypeBox.SelectedIndex > 0 ? TypeBox.SelectedItem as string : null;
        return (type, (SearchBox.Text ?? "").Trim());
    }

    IEnumerable<ResultRow> Sorted(IEnumerable<ResultRow> rows)
    {
        Func<ResultRow, object?> key = _sortCol switch
        {
            "Status" => r => (int)r.Item.Status,
            "Size" => r => r.Item.Size,
            "PcDate" => r => r.Item.SourceTimeUtc ?? DateTime.MinValue,
            "BackupDate" => r => r.Item.BackupTimeUtc ?? DateTime.MinValue,
            "Record" => r => r.RecordName,
            _ => r => r.Item.RelPath,
        };
        IComparer<object?> cmp = Comparer<object?>.Create((a, b) =>
            a is string sa && b is string sb ? PathUtil.Cmp.Compare(sa, sb) : Comparer<object?>.Default.Compare(a, b));
        return _sortDesc ? rows.OrderByDescending(key, cmp) : rows.OrderBy(key, cmp);
    }

    /// <summary>The children of a folder row that pass the filters (all of them when the folder itself matches the search).</summary>
    List<ResultRow>? VisibleChildren(ResultRow row, string? type, string search)
    {
        var kids = row.Children.Where(c => LeafMatches(c, type, search)).ToList();
        bool selfMatch = search.Length > 0 && row.Item.RelPath.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 && type == null;
        if (kids.Count == 0 && !selfMatch) return null;
        return Sorted(selfMatch ? row.Children : kids).ToList();
    }

    /// <summary>Pair groups: each row's section header, with the pair's counts.</summary>
    void AssignGroups()
    {
        if (!CmpGrouped) return;
        var headers = _results.ToDictionary(r => r, r =>
            $"{r.Session.Name}   —   New {r.Count(ItemStatus.New) + r.Count(ItemStatus.NewFolder):N0} · Modified {r.Count(ItemStatus.Modified):N0} · "
            + $"Unchanged {r.Count(ItemStatus.Unchanged):N0} · Only in backup {r.Count(ItemStatus.OnlyInBackup) + r.Count(ItemStatus.OnlyInBackupFolder):N0}"
            + (IgnoreSets.Describe(_t, _t.Records.FirstOrDefault(x => x.Id == r.Session.RecordId), find: false) is { Length: > 0 } ig ? "   · ignores: " + ig : ""));
        _groupPair.Clear();
        foreach (var (r, h) in headers) _groupPair[h] = r.Session.Name;
        foreach (var row in _rows)
        {
            row.Group = headers[row.Result];
            foreach (var c in row.Children) c.Group = row.Group;
        }
    }

    /// <summary>The files of a pair section that the filters show and that can be backed up.</summary>
    List<ResultRow> ShownTickable(string groupKey)
    {
        if (!_groupPair.TryGetValue(groupKey, out var pair)) return new();
        var (type, search) = Filters();
        return _rows.Where(r => r.CanCheck && r.RecordName == pair && StatusShown(r.Item.Status))
            .SelectMany(r => r.HasChildren ? r.Children.Where(c => LeafMatches(c, type, search)) : LeafMatches(r, type, search) ? new[] { r } : Array.Empty<ResultRow>())
            .ToList();
    }

    bool? PairTickState(string groupKey)
    {
        var shown = ShownTickable(groupKey);
        int on = shown.Count(l => l.IsChecked == true);
        return on == 0 ? false : on == shown.Count ? true : null;
    }

    void TogglePairTicks(string groupKey)
    {
        if (!_groupPair.TryGetValue(groupKey, out var pair)) return;
        if (PairTickState(groupKey) == true)
            foreach (var r in _rows.Where(r => r.CanCheck && r.RecordName == pair)) r.IsChecked = false; // untick: all of the pair's files
        else
            foreach (var l in ShownTickable(groupKey)) l.IsChecked = true;
        UpdateTotals();
    }

    void RebuildView()
    {
        var anchor = AnchorRow(ResultsGrid);
        AssignGroups();
        var (type, search) = Filters();
        var view = new List<ResultRow>();
        foreach (var row in Sorted(_rows))
        {
            if (!StatusShown(row.Item.Status) || !PairShown(row)) continue;
            if (row.HasChildren)
            {
                var kids = VisibleChildren(row, type, search);
                if (kids == null) continue;
                view.Add(row);
                if (row.IsExpanded) view.AddRange(kids);
            }
            else if (LeafMatches(row, type, search)) view.Add(row);
        }
        _view = new ObservableCollection<ResultRow>(view);
        if (CmpGrouped)
        {
            var cv = new DataGridCollectionView(_view);
            cv.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(ResultRow.Group)));
            ResultsGrid.ItemsSource = cv;
            RestoreCollapsedGroups(ResultsGrid, cv, _cmpCollapsed);
        }
        else ResultsGrid.ItemsSource = _view;
        KeepInView(ResultsGrid, anchor, view);
        GridEmpty.IsVisible = view.Count == 0;
        if (view.Count == 0 && _results.Count > 0)
        {
            bool anyToBackUp = _rows.Any(r => r.CanCheck);
            GridEmptyTitle.Text = anyToBackUp ? "Nothing matches the filters" : "Everything is backed up ✓";
            GridEmptyText.Text = anyToBackUp ? "Change the filters or the search above." : "No new or changed files. Turn on Unchanged or Only in backup above to see the rest.";
        }
        UpdateTotals();
    }

    void GridSorting(object? s, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        var col = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(col)) return;
        if (_sortCol == col) _sortDesc = !_sortDesc;
        else { _sortCol = col; _sortDesc = false; }
        UpdateSortHeaders();
        RebuildView();
    }

    static readonly Dictionary<string, string> Headers = new() { ["Status"] = "Status", ["Path"] = "Path", ["Size"] = "Size", ["PcDate"] = "PC modified", ["BackupDate"] = "Backup modified", ["Record"] = "Folder pair" };

    void UpdateSortHeaders()
    {
        foreach (var c in ResultsGrid.Columns)
        {
            if (c.SortMemberPath is not string k || !Headers.TryGetValue(k, out var h)) continue;
            c.Header = k == _sortCol ? h + (_sortDesc ? "  ▼" : "  ▲") : h;
        }
    }

    /// <summary>Opens or closes a folder row in place: its rows are inserted or removed, the rest of the list stays put,
    /// so the grid doesn't jump back to the top.</summary>
    void ExpandClick(object? s, RoutedEventArgs e)
    {
        if ((s as Control)?.DataContext is not ResultRow row) return;
        int at = _view.IndexOf(row);
        row.IsExpanded = !row.IsExpanded;
        if (at < 0) { RebuildView(); return; }
        // drop any of its rows already shown, then add them back when opening
        for (int i = _view.Count - 1; i > at; i--) if (_view[i].Parent == row) _view.RemoveAt(i);
        if (row.IsExpanded)
        {
            var (type, search) = Filters();
            var kids = VisibleChildren(row, type, search) ?? new();
            for (int i = 0; i < kids.Count; i++) _view.Insert(at + 1 + i, kids[i]);
        }
        ResultsGrid.SelectedItem = row;
    }

    void CtxExpandAll(object? s, RoutedEventArgs e) { foreach (var r in _rows.Where(r => r.HasChildren)) r.IsExpanded = true; RebuildView(); }
    void CtxCollapseAll(object? s, RoutedEventArgs e) { foreach (var r in _rows.Where(r => r.HasChildren)) r.IsExpanded = false; RebuildView(); }

    IEnumerable<ResultRow> SelectedRows => ResultsGrid.SelectedItems.OfType<ResultRow>();

    void ToggleSelectedRows()
    {
        var rows = SelectedRows.Where(r => r.CanCheck).ToList();
        if (rows.Count == 0) return;
        bool v = !rows.All(r => r.IsChecked == true);
        foreach (var r in rows) r.IsChecked = v;
    }

    void CtxTick(object? s, RoutedEventArgs e) { foreach (var r in SelectedRows.Where(r => r.CanCheck)) r.IsChecked = true; }
    void CtxUntick(object? s, RoutedEventArgs e) { foreach (var r in SelectedRows.Where(r => r.CanCheck)) r.IsChecked = false; }

    void CtxOpenPc(object? s, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r) MainWindow.OpenInExplorer(r.SourcePath, select: true);
    }

    void CtxOpenBackup(object? s, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r) MainWindow.OpenInExplorer(r.BackupPath, select: true);
    }

    async void CtxCopyPath(object? s, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not ResultRow r) return;
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip == null) return;
        await clip.SetTextAsync(string.Join(Environment.NewLine, SelectedRows.Select(x => x.IsOnlyBackupStatus ? x.BackupPath : x.SourcePath)));
        Win.ShowToast("Path copied");
    }

    void TickAllClick(object? s, RoutedEventArgs e)
    {
        var (type, search) = Filters();
        foreach (var r in _rows.Where(r => r.CanCheck && StatusShown(r.Item.Status) && PairShown(r)))
        {
            if (r.HasChildren) foreach (var c in r.Children.Where(c => LeafMatches(c, type, search))) c.IsChecked = true;
            else if (LeafMatches(r, type, search)) r.IsChecked = true;
        }
    }

    void UntickAllClick(object? s, RoutedEventArgs e)
    {
        foreach (var r in _rows.Where(r => r.CanCheck)) r.IsChecked = false;
    }

    // ---------- totals ----------

    void QueueTotals()
    {
        if (_totalsQueued) return;
        _totalsQueued = true;
        Dispatcher.UIThread.Post(() => { _totalsQueued = false; UpdateTotals(); }, DispatcherPriority.Background);
    }

    /// <summary>What Back up copies: the ticked files, in the folder pairs shown (pair groups).</summary>
    IEnumerable<ResultRow> TickedLeaves => _rows.Where(r => r.CanCheck && PairShown(r)).SelectMany(r => r.Leaves).Where(l => l.IsChecked == true);
    /// <summary>Ticked files in folder pairs that are filtered out: kept ticked, but not backed up.</summary>
    int HiddenTicked => CmpGrouped && !_cmpPairs.All ? _rows.Where(r => r.CanCheck && !PairShown(r)).SelectMany(r => r.Leaves).Count(l => l.IsChecked == true) : 0;

    void UpdateTotals()
    {
        var shown = ShownResults.ToList();
        int nNew = shown.Sum(r => r.Count(ItemStatus.New) + r.Count(ItemStatus.NewFolder));
        long bNew = shown.Sum(r => r.Bytes(ItemStatus.New) + r.Bytes(ItemStatus.NewFolder));
        int nMod = shown.Sum(r => r.Count(ItemStatus.Modified));
        long bMod = shown.Sum(r => r.Bytes(ItemStatus.Modified));
        int nSame = shown.Sum(r => r.Count(ItemStatus.Unchanged));
        int nGone = shown.Sum(r => r.Count(ItemStatus.OnlyInBackup) + r.Count(ItemStatus.OnlyInBackupFolder));
        FNew.Content = $"New {nNew:N0}";
        FMod.Content = $"Modified {nMod:N0}";
        FSame.Content = $"Unchanged {nSame:N0}";
        FGone.Content = $"Only in backup {nGone:N0}";
        if (_results.Count == 0)
        {
            SelectedText.Text = "Nothing to back up yet";
            TotalsText.Text = "Compare first.";
            return;
        }
        var ticked = TickedLeaves.ToList();
        int hidden = HiddenTicked;
        string pairsPart = CmpGrouped && !_cmpPairs.All ? $" ({shown.Count} of {_results.Count} pairs)" : "";
        SelectedText.Text = $"Ticked: {Ui.N(ticked.Count, "file", "files")} · {PathUtil.FormatBytes(ticked.Sum(t => t.Item.Size))}{pairsPart}"
            + (hidden > 0 ? $" · {hidden:N0} more ticked in hidden pairs (not backed up)" : "");
        TotalsText.Text = $"New {nNew:N0} ({PathUtil.FormatBytes(bNew)}) · Modified {nMod:N0} ({PathUtil.FormatBytes(bMod)}) · Unchanged {nSame:N0} · Only in backup {nGone:N0}{(FGone.IsChecked == true ? "" : " (hidden)")}";
        BackupBtn.Content = ticked.Count > 0 ? "Back up " + Ui.N(ticked.Count, "file", "files") + pairsPart + "…" : "Back up ticked…";
        _cmpTicks?.RefreshAll();
    }

    // ---------- export ----------

    async void ExportClick(object? s, RoutedEventArgs? e)
    {
        if (_results.Count == 0) { Win.ShowToast("Compare first, then export.", error: true); return; }
        var file = await Win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export comparison",
            SuggestedFileName = $"{Sanitize(_t.Label)}_compare_{DateTime.Now:yyyy-MM-dd_HHmm}.csv",
            DefaultExtension = "csv",
            FileTypeChoices = new[] { new FilePickerFileType("CSV") { Patterns = new[] { "*.csv" } } },
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return;
        var (type, search) = Filters();
        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Status,Folder pair,Path,Size (bytes),PC modified,Backup modified,Ticked,Note");
        foreach (var row in Sorted(_rows).Where(r => StatusShown(r.Item.Status) && PairShown(r)))
            foreach (var leaf in row.Leaves.Where(l => LeafMatches(l, type, search)))
                sb.AppendLine(string.Join(",", Q(leaf.StatusText), Q(leaf.RecordName), Q(leaf.Item.RelPath), leaf.Item.Size, Q(leaf.PcDate), Q(leaf.BackupDate),
                    leaf.CanCheck ? (leaf.IsChecked == true ? "yes" : "no") : "", Q(leaf.Note)));
        try
        {
            await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
            Win.ShowToast("Exported to " + Path.GetFileName(path));
        }
        catch (Exception ex) { await Dialogs.Message(Win, "Export failed", ex.Message, error: true); }
    }

    // ---------- backup ----------

    async void BackupClick(object? s, RoutedEventArgs? e)
    {
        if (_busy) return;
        if (_results.Count == 0) { Win.ShowToast("Compare first (F5).", error: true); return; }
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        var ticked = TickedLeaves.ToList();
        if (ticked.Count == 0) { await Dialogs.Message(Win, "Nothing ticked", "Tick the files to back up first."); return; }

        // never copy anything from inside the target (a PC folder may contain it; it's skipped when scanning)
        var files = ticked.Where(r => !PathUtil.IsSameOrInside(r.SourcePath, r.Result.Session.TargetRoot))
            .Select(r => new BackupFile(r.Result.Session.SourceRoot, r.Result.Session.TargetRoot, r.Result.Session.TargetSubPath, r.Item.RelPath, r.Item.Size)).ToList();
        var newOnes = ticked.Where(r => r.Item.Status == ItemStatus.New).ToList();
        var updates = ticked.Where(r => r.Item.Status == ItemStatus.Modified).ToList();
        var bigVideos = updates.Where(r => r.IsLargeVideoUpdate).ToList();
        var newerInBackup = updates.Where(r => r.Item.BackupIsNewer).ToList();
        long need = files.Sum(f => f.Size);
        long after = BackupEngine.SpaceAfter(_root, files);
        var vol = VolumeInfo.ForPath(_root);

        var d = new DialogWindow("Back up to " + _t.Label, 680);
        d.Body.Children.Add(Ui.Text($"• Copy {newOnes.Count:N0} new files ({PathUtil.FormatBytes(newOnes.Sum(r => r.Item.Size))})"));
        if (CmpGrouped)
        {
            // pair groups: what each folder pair contributes (only the pairs shown)
            var byPair = ticked.GroupBy(r => r.RecordName).Select(g => $"   {g.Key}: {Ui.N(g.Count(), "file", "files")} ({PathUtil.FormatBytes(g.Sum(r => r.Item.Size))})");
            d.Body.Children.Add(Ui.Text((_cmpPairs.All ? "By folder pair:\n" : $"Only the folder pairs shown ({ShownResults.Count()} of {_results.Count}):\n") + string.Join("\n", byPair), "small"));
            if (HiddenTicked > 0) d.Body.Children.Add(Ui.Text($"{HiddenTicked:N0} files ticked in hidden folder pairs are not backed up.", "muted", "small"));
        }
        if (updates.Count > 0) d.Body.Children.Add(Ui.Text($"• Update {updates.Count:N0} changed files ({PathUtil.FormatBytes(updates.Sum(r => r.Item.Size))}). Their old versions are kept in {IgnoreRules.VersionsFolder}\\ in the target."));
        d.Body.Children.Add(Ui.Text($"• Space needed: {PathUtil.FormatBytes(need)} · free now: {PathUtil.FormatBytes(vol?.FreeBytes ?? 0)}", "muted"));
        if (after < 0)
        {
            d.Body.Children.Add(Ui.Err($"Not enough free space on the target. Untick about {PathUtil.FormatBytes(-after)} of files, or free up space on the drive."));
        }
        if (bigVideos.Count > 0)
            d.Body.Children.Add(Ui.Warn(Ui.N(bigVideos.Count, "changed video has its old version", "changed videos have old versions") + $" over {_t.VideoLimitMb:0.##} MB. After their new versions are copied, you choose for each whether to delete the old one or keep it in {IgnoreRules.VersionsFolder}\\. Until then, nothing of theirs is touched:\n" + string.Join("\n", bigVideos.Take(20).Select(r => "   " + r.Item.RelPath))));
        if (newerInBackup.Count > 0)
            d.Body.Children.Add(Ui.Warn($"{newerInBackup.Count:N0} ticked files have a NEWER copy in the backup. Backing up puts the older PC version in place (the newer one goes to {IgnoreRules.VersionsFolder}\\):\n" + string.Join("\n", newerInBackup.Take(20).Select(r => "   " + r.Item.RelPath))));
        if (_results.Any(r => TargetLocator.SameDrive(r.Session.SourceRoot, r.Session.TargetRoot)))
            d.Body.Children.Add(Ui.Warn("The PC folder and the backup are on the same drive. If that drive fails, both are lost."));
        d.Body.Children.Add(Ui.Text("Files", "muted"));
        d.Body.Children.Add(Ui.List(ticked.Take(3000).Select(r => $"{(r.Item.Status == ItemStatus.New ? "new    " : "update ")} {PathUtil.FormatBytes(r.Item.Size),10}  {(_results.Count > 1 ? r.RecordName + ": " : "")}{r.Item.RelPath}")
            .Concat(ticked.Count > 3000 ? new[] { $"… and {ticked.Count - 3000:N0} more" } : Array.Empty<string>()), 240));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        var goBtn = d.AddButton("Back up " + Ui.N(files.Count, "file", "files"), "go", () => { go = true; d.Close(); }, isDefault: true);
        goBtn.IsEnabled = after >= 0;
        await d.ShowDialog(Win);
        if (!go) return;

        if (await RunBackup(files, $"Backup · {_currentSource?.Display}") != null) await RunCompare(_currentSource);
    }

    /// <summary>Copies the files (safe copy, old versions to _versions, the large-video review), logs it, adds it to
    /// History and shows the result. Null when it failed to run at all.</summary>
    async Task<BackupReport?> RunBackup(List<BackupFile> files, string historyTitle)
    {
        var engine = new BackupEngine { Verify = Store.Settings.VerifyCopies, VideoLimitBytes = VideoLimitBytes };
        engine.Progress += SetProgress;
        var log = new RunLog(BackupEngine.LogPathFor(_root!, "backup"));
        log.Add($"Target: {_t.Label} ({_root})  ·  {historyTitle}");
        var ct = BeginWork($"Backing up to {_t.Label}…", engine.Pause);
        BackupReport report;
        try
        {
            report = await Task.Run(() => engine.Run(files, log, ct));
        }
        catch (Exception ex)
        {
            EndWork();
            log.Dispose();
            await Dialogs.Message(Win, "Backup failed", ex.Message, error: true);
            return null;
        }
        var took = EndWork();

        if (report.PendingVideos.Count > 0)
        {
            if (report.Cancelled)
            {
                BackupEngine.DiscardVideos(report, log);
            }
            else
            {
                bool apply = await ReviewVideos(report);
                if (apply) engine.FinishVideos(report, log);
                else BackupEngine.DiscardVideos(report, log);
            }
        }
        log.Add($"Done: {report.Copied.Count:N0} new, {report.Replaced.Count:N0} updated, {report.OldVideosDeleted.Count:N0} old videos deleted, {report.Errors.Count:N0} errors{(report.Cancelled ? ", cancelled" : "")}");
        var targetLog = log.FilePath;
        log.Dispose();
        string? appLog = null;
        try
        {
            appLog = AppLogPath("backup");
            if (targetLog != null && File.Exists(targetLog)) File.Copy(targetLog, appLog, overwrite: true);
            else File.WriteAllLines(appLog, log.Lines);
        }
        catch { appLog = targetLog; }

        if (report.Copied.Count + report.Replaced.Count > 0)
        {
            _t.LastBackupUtc = DateTime.UtcNow;
            Store.SaveTargets();
            UpdateLocation(Win.Volumes);
        }
        var summary = $"{report.Copied.Count:N0} new, {report.Replaced.Count:N0} updated · {PathUtil.FormatBytes(report.BytesCopied)}"
            + (report.OldVideosDeleted.Count > 0 ? $" · {report.OldVideosDeleted.Count} old videos deleted" : "")
            + (report.VideosDiscarded.Count > 0 ? $" · {report.VideosDiscarded.Count} videos skipped" : "");
        AddHistory(HistoryKind.Backup, historyTitle, summary, report.Copied.Count + report.Replaced.Count, report.BytesCopied, report.Errors.Count, report.Cancelled, log, appLog);
        NotifyIfLong(took, report.Errors.Count > 0 ? "Backup finished with errors" : report.Cancelled ? "Backup cancelled" : "Backup finished", $"{_t.Label}: {summary}", report.Errors.Count > 0);

        var lines = new List<string>();
        if (report.Errors.Count > 0) { lines.Add("Errors (these files were not backed up):"); lines.AddRange(report.Errors.Select(x => "  " + x)); lines.Add(""); }
        if (report.OldVideosDeleted.Count > 0) { lines.Add("Old video versions deleted as you chose:"); lines.AddRange(report.OldVideosDeleted.Select(x => "  " + x)); lines.Add(""); }
        if (report.VersionsKept.Count > 0) { lines.Add($"Old versions kept in {IgnoreRules.VersionsFolder}\\:"); lines.AddRange(report.VersionsKept.Take(200).Select(x => "  " + Path.GetRelativePath(_root!, x))); }
        await Dialogs.Message(Win, report.Cancelled ? "Backup cancelled" : "Backup finished",
            (report.Cancelled ? "Cancelled. Files finished before that are in the backup; nothing is half-copied.\n\n" : "") + summary + (report.Errors.Count > 0 ? $"\n{report.Errors.Count} files failed: see below." : ""),
            error: report.Errors.Count > 0, list: lines.Count > 0 ? lines : null);
        return report;
    }

    /// <summary>Asks what to do with the old versions of large videos. True = apply the choices, false = leave them all as they were.</summary>
    async Task<bool> ReviewVideos(BackupReport report)
    {
        while (true)
        {
            var d = new DialogWindow("Large videos: old versions", 760);
            d.Body.Children.Add(Ui.Text($"The new versions of these videos are copied and checked. Their old versions (over {_t.VideoLimitMb:0.##} MB) are still untouched. For each, choose whether to keep the old version in {IgnoreRules.VersionsFolder}\\ or delete it."));
            var rows = new List<(PendingVideo V, RadioButton Keep, RadioButton Del)>();
            var list = new StackPanel { Spacing = 8 };
            int i = 0;
            foreach (var v in report.PendingVideos)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 12 };
                var info = new StackPanel { Spacing = 1 };
                info.Children.Add(Ui.Text(v.File.TargetRel, "mono"));
                info.Children.Add(Ui.Text($"old: {PathUtil.FormatBytes(v.OldSize)} ({v.OldTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm})   →   new: {PathUtil.FormatBytes(v.NewSize)}", "muted", "small"));
                g.Children.Add(info);
                var keep = new RadioButton { GroupName = "v" + i, Content = "Keep old", IsChecked = !v.DeleteOld };
                var del = new RadioButton { GroupName = "v" + i, Content = "Delete old", IsChecked = v.DeleteOld };
                Grid.SetColumn(keep, 1); Grid.SetColumn(del, 2);
                g.Children.Add(keep); g.Children.Add(del);
                list.Children.Add(g);
                rows.Add((v, keep, del));
                i++;
            }
            d.Body.Children.Add(new ScrollViewer { MaxHeight = 380, Content = list });
            var setAll = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            setAll.Children.Add(Ui.Text("All:", "muted"));
            setAll.Children.Add(Ui.Button("Keep old", "ghost small", (_, _) => { foreach (var r in rows) r.Keep.IsChecked = true; }));
            setAll.Children.Add(Ui.Button("Delete old", "ghost small", (_, _) => { foreach (var r in rows) r.Del.IsChecked = true; }));
            d.SetFooterLeft(setAll);
            string result = "cancel";
            d.AddButton("Cancel (keep backup as it was)", "ghost", () => d.Close(), isCancel: true);
            d.AddButton("Apply", "accent", () => { result = "apply"; d.Close(); }, isDefault: true);
            await d.ShowDialog(Win);
            if (result != "apply")
            {
                bool sure = await Dialogs.Confirm(Win, "Skip these videos?",
                    "Their new versions are removed again and the backup keeps the old versions, as before. Compare again later to back them up.",
                    okText: "Skip them", cancelText: "Go back");
                if (sure) return false;
                continue;
            }
            foreach (var r in rows) r.V.DeleteOld = r.Del.IsChecked == true;
            var deleting = report.PendingVideos.Where(v => v.DeleteOld).ToList();
            if (deleting.Count == 0) return true;
            bool confirm = await Dialogs.Confirm(Win, "Delete old video versions?",
                $"This permanently deletes {deleting.Count} old video versions ({PathUtil.FormatBytes(deleting.Sum(v => v.OldSize))}) from the backup. It can't be undone. Their new versions take their place.",
                okText: "Delete " + Ui.N(deleting.Count, "old version", "old versions"), danger: true, cancelText: "Go back",
                list: deleting.Select(v => $"{PathUtil.FormatBytes(v.OldSize),10}  {v.File.TargetRel}"));
            if (confirm) return true;
        }
    }
}
