using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A row of the Check duplicates results: one copy in a set of duplicates.</summary>
public sealed class DupRow : Observable
{
    public DupFile File { get; init; } = null!;
    public DupGroup Set { get; init; } = null!;
    /// <summary>The set's header: its name, how many copies and the space that could be freed.</summary>
    public string Group { get; init; } = "";
    /// <summary>Inside the target (removed on the backup side of the delete queue).</summary>
    public bool InTarget { get; init; }
    public Action? Changed { get; init; }

    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Raise(); Changed?.Invoke(); }
    }
    public string PathText => File.RelPath;
    public string FullPath => File.FullPath;
    public string SizeText => PathUtil.FormatBytes(File.Size);
    public string ModifiedText => File.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>Check duplicates: files in more than one place, inside the target or in any folder. Only reads; clean-up goes
/// through the delete queue, which never takes every copy of a set.</summary>
public partial class TargetView
{
    List<DupRow> _dupRows = new();
    List<DupRow> _dupView = new();
    readonly HashSet<string> _dupCollapsed = new();
    string? _dupKeepFolder;
    bool _dupInitialized, _dupChecked;

    /// <summary>The rows shown now (after filters), in order.</summary>
    public List<DupRow> DupView => _dupView;

    void InitDupes()
    {
        if (_dupInitialized) return;
        _dupInitialized = true;
        DupTypeBox.ItemsSource = new[] { "All types" }.Concat(FileTypes.Groups.Select(g => g.Name)).Append("Other").ToList();
        DupTypeBox.SelectedIndex = 0;
        TrackCollapsedGroups(DupGrid, _dupCollapsed);
        ShowDupIgnores();
    }

    bool DupInTarget => DupSourceBox.SelectedIndex != 1;

    void DupSourceChanged(object? s, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        DupPathLabel.Text = DupInTarget ? "Folder in the target" : "Folder";
        DupPath.Watermark = DupInTarget ? "Folder inside the target (empty = the whole target)" : "Any folder, e.g. D:\\Photos";
        DupPath.Text = "";
    }

    /// <summary>What's left out: the built-in rules, the app's folders at the target root, and Settings' Check duplicates ticks.</summary>
    void ShowDupIgnores()
    {
        var used = IgnoreSets.DescribeDupes(_t);
        DupIgnoreText.Text = "Ignoring: the built-in rules" + (used.Length > 0 ? " and " + used : "")
            + " (tick Check duplicates in Settings › Ignored folders and files to add more). Empty files aren't listed.";
    }

    async void DupBrowse(object? s, RoutedEventArgs e)
    {
        if (DupInTarget)
        {
            if (_root == null) { Win.ShowToast("Connect the target first.", error: true); return; }
            var start = Path.Combine(_root, DupPath.Text ?? "");
            var p = await Dialogs.PickFolder(Win, "Folder in the target", Directory.Exists(start) ? start : _root);
            if (p == null) return;
            if (!PathUtil.IsSameOrInside(p, _root)) { Win.ShowToast("Pick a folder inside the target.", error: true); return; }
            var rel = Path.GetRelativePath(_root, PathUtil.Normalize(p));
            DupPath.Text = rel == "." ? "" : rel;
        }
        else
        {
            var p = await Dialogs.PickFolder(Win, "Folder to check", DupPath.Text);
            if (p != null) DupPath.Text = PathUtil.Normalize(p);
        }
    }

    async void DupClick(object? s, RoutedEventArgs? e) => await RunDupes();

    async Task RunDupes()
    {
        if (_busy) return;
        InitDupes();
        string folder;
        bool atTargetRoot = false;
        if (DupInTarget)
        {
            if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
            var rel = PathUtil.CleanRel(DupPath.Text ?? "");
            if (rel.Length > 0 && TargetLocator.CheckSubPath(rel) is string bad) { await Dialogs.Message(Win, "Folder in the target", bad, error: true); return; }
            folder = rel.Length == 0 ? _root : Path.Combine(_root, rel);
            atTargetRoot = rel.Length == 0;
        }
        else
        {
            folder = (DupPath.Text ?? "").Trim().Trim('"');
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) { await Dialogs.Message(Win, "Folder", "Pick a folder to check.", error: true); return; }
            folder = PathUtil.Normalize(folder);
        }
        if (!Directory.Exists(folder)) { await Dialogs.Message(Win, "Folder", $"This folder doesn't exist:\n{folder}", error: true); return; }

        bool content = DupByContent.IsChecked == true;
        var rules = new IgnoreRules(IgnoreSets.CollectDupes(_t)).WithRoot(folder);
        // a custom folder that contains the target: the backup isn't counted as copies of the PC files
        var skip = _root != null && !DupInTarget ? TargetLocator.SkipFor(folder, _root) : Array.Empty<string>();
        var root = _root;
        var ct = BeginWork("Checking for duplicates…");
        List<DupGroup> groups;
        try
        {
            groups = await Task.Run(() =>
            {
                SetProgressText($"Scanning {folder}…");
                var scan = Scanner.Scan(folder, new ScanOptions { Rules = rules, IgnoreAppFoldersAtRoot = atTargetRoot, SkipFolders = skip }, ct,
                    n => SetProgressText($"Scanning {folder}… {n:N0} files"));
                return DuplicateFinder.Find(scan, folder, content, ct, SetProgressText);
            }, ct);
        }
        catch (OperationCanceledException) { EndWork(); Win.ShowToast("Check cancelled"); return; }
        catch (Exception ex) { EndWork(); await Dialogs.Message(Win, "Check failed", ex.Message, error: true); return; }
        var took = EndWork();

        bool inTarget = root != null && PathUtil.IsSameOrInside(folder, root);
        _dupCollapsed.Clear();
        int i = 0;
        _dupRows = groups.SelectMany(g =>
        {
            i++;
            var header = $"{i}. {g.Name}   —   {g.Files.Count} copies · {PathUtil.FormatBytes(g.Size)} each · {PathUtil.FormatBytes(g.Freeable)} could be freed";
            return g.Files.Select(f => new DupRow { File = f, Set = g, Group = header, InTarget = inTarget, Changed = UpdateDupTicked });
        }).ToList();
        _dupChecked = true;
        DupNote.Text = skip.Count > 0 ? $"This folder contains the target: {root} was skipped." : "";
        DupNote.IsVisible = skip.Count > 0;
        RebuildDupes();
        var summary = $"{Ui.N(groups.Count, "set", "sets")} of duplicates · {Ui.N(groups.Sum(g => g.Files.Count), "file", "files")} · {PathUtil.FormatBytes(groups.Sum(g => g.Freeable))} could be freed";
        AddHistory(HistoryKind.Compare, $"Check duplicates · {folder}", summary, groups.Sum(g => g.Files.Count), groups.Sum(g => g.Freeable), 0, false, null, null);
        NotifyIfLong(took, "Check duplicates finished", $"{_t.Label}: {summary}");
    }

    void DupFilterChanged(object? s, SelectionChangedEventArgs e) { if (IsInitialized && _dupInitialized) RebuildDupes(); }

    DispatcherTimer? _dupSearchTimer;
    void DupSearchChanged(object? s, TextChangedEventArgs e)
    {
        _dupSearchTimer?.Stop();
        _dupSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _dupSearchTimer.Tick += (_, _) => { _dupSearchTimer!.Stop(); RebuildDupes(); };
        _dupSearchTimer.Start();
    }

    /// <summary>A set is shown whole when it passes the filters (type and size of the set, the search on any of its paths).</summary>
    bool DupSetShown(DupGroup g)
    {
        long min = DupMinBox.SelectedIndex switch { 1 => 1L << 20, 2 => 10L << 20, 3 => 100L << 20, _ => 0 };
        if (g.Size < min) return false;
        var type = DupTypeBox.SelectedIndex > 0 ? DupTypeBox.SelectedItem as string : null;
        if (type != null && FileTypes.GroupOf(g.Files[0].RelPath) != type) return false;
        var q = (DupSearch.Text ?? "").Trim();
        return q.Length == 0 || g.Files.Any(f => f.RelPath.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    void RebuildDupes()
    {
        var anchor = AnchorRow(DupGrid);
        var shownSets = new HashSet<DupGroup>(_dupRows.Select(r => r.Set).Distinct().Where(DupSetShown));
        _dupView = _dupRows.Where(r => shownSets.Contains(r.Set)).ToList();
        var cv = new DataGridCollectionView(_dupView);
        cv.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(DupRow.Group)));
        DupGrid.ItemsSource = cv;
        RestoreCollapsedGroups(DupGrid, cv, _dupCollapsed);
        KeepInView(DupGrid, anchor, _dupView);
        var sets = _dupRows.Select(r => r.Set).Distinct().ToList();
        DupSummary.Text = _dupRows.Count == 0 ? "" : $"Showing {shownSets.Count:N0} of {Ui.N(sets.Count, "set", "sets")}";
        DupEmpty.IsVisible = _dupView.Count == 0;
        DupEmpty.Text = !_dupChecked ? "Pick where to check above and press Check (F5)."
            : _dupRows.Count == 0 ? "No duplicates found ✓" : "Nothing matches the filters.";
        DupTotals.Text = !_dupChecked ? "Check first."
            : $"{Ui.N(sets.Count, "set", "sets")} of duplicates · {Ui.N(_dupRows.Count, "file", "files")} · {PathUtil.FormatBytes(sets.Sum(g => g.Freeable))} could be freed by keeping one copy of each";
        UpdateDupTicked();
    }

    void UpdateDupTicked()
    {
        var t = _dupRows.Where(r => r.IsChecked).ToList();
        DupTickedText.Text = t.Count == 0 ? "Tick the copies to remove" : $"{Ui.N(t.Count, "copy", "copies")} ticked ({PathUtil.FormatBytes(t.Sum(r => r.File.Size))})";
        DupQueueBtn.IsEnabled = t.Count > 0 && !_busy;
    }

    async void DupKeepChanged(object? s, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || DupKeepBox.SelectedIndex != 3) return;
        var p = await Dialogs.PickFolder(Win, "Keep the copy in this folder", _dupKeepFolder);
        if (p == null) { DupKeepBox.SelectedIndex = 0; return; }
        _dupKeepFolder = PathUtil.Normalize(p);
        ToolTip.SetTip(DupKeepBox, $"Keeps the copy in {_dupKeepFolder} (or the shortest path when a set has none there)");
    }

    void DupTickAllButOne(object? s, RoutedEventArgs e)
    {
        var how = DupKeepBox.SelectedIndex switch { 1 => "newest", 2 => "oldest", 3 => "folder", _ => "shortest" };
        foreach (var set in _dupView.GroupBy(r => r.Set))
        {
            var keep = DuplicateFinder.Keep(set.Key, how, _dupKeepFolder);
            foreach (var r in set) r.IsChecked = !ReferenceEquals(r.File, keep);
        }
    }

    void DupUntickAll(object? s, RoutedEventArgs e) { foreach (var r in _dupRows) r.IsChecked = false; }

    void DupQueueClick(object? s, RoutedEventArgs e) => _ = QueueDupes(_dupRows.Where(r => r.IsChecked).ToList());
    void DupQueueSelectedClick(object? s, RoutedEventArgs e) => _ = QueueDupes(DupGrid.SelectedItems.OfType<DupRow>().ToList());

    /// <summary>Adds copies to the delete queue, never every copy of a set (counting copies already in the queue).</summary>
    async Task QueueDupes(List<DupRow> rows)
    {
        if (rows.Count == 0) { Win.ShowToast("Tick or select copies first.", error: true); return; }
        if (rows.Any(r => r.InTarget) && _root == null) { Win.ShowToast("Connect the target first.", error: true); return; }
        var queued = new HashSet<string>(_t.DeleteQueue.Select(q => (q.Side == DeleteSide.Pc || _root == null ? q.Path : Path.Combine(_root, q.Path)).ToLowerInvariant()));
        var asks = new List<QueueAsk>();
        int keptSets = 0;
        foreach (var set in rows.GroupBy(r => r.Set))
        {
            var chosen = set.Select(r => r.File.FullPath.ToLowerInvariant()).ToHashSet();
            bool allGone = set.Key.Files.All(f => chosen.Contains(f.FullPath.ToLowerInvariant()) || queued.Contains(f.FullPath.ToLowerInvariant()));
            if (allGone) { keptSets++; continue; }
            foreach (var r in set)
                asks.Add(new QueueAsk(r.InTarget ? DeleteSide.Backup : DeleteSide.Pc, r.File.FullPath, false, false, ""));
        }
        await AddToQueue(asks, "Check duplicates", keptSets, keptSets == 1 ? "every copy of that set was ticked (one always stays)" : "every copy of those sets was ticked (one always stays)");
    }

    DupRow? SelectedDup => DupGrid.SelectedItem as DupRow;

    async void DupOpenClick(object? s, RoutedEventArgs e)
    {
        if (SelectedDup is not DupRow r) return;
        if (r.InTarget) await OpenBackupCopy(r.File.FullPath, Path.GetFileName(r.File.FullPath));
        else OpenPcFile(r.File.FullPath);
    }

    void DupExplorerClick(object? s, RoutedEventArgs e)
    {
        if (SelectedDup is DupRow r) MainWindow.OpenInExplorer(r.File.FullPath, select: true);
    }

    async void DupCopyClick(object? s, RoutedEventArgs e)
    {
        var rows = DupGrid.SelectedItems.OfType<DupRow>().ToList();
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (rows.Count == 0 || clip == null) return;
        await clip.SetTextAsync(string.Join(Environment.NewLine, rows.Select(r => r.File.FullPath)));
        Win.ShowToast("Path copied");
    }
}
