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
        GridFit.Attach(DupGrid, "dupes", new() { ["File"] = "PathText", ["Size"] = "SizeText", ["Modified"] = "ModifiedText" });
        ShowDupIgnores();
    }

    bool DupInTarget => DupSourceBox.SelectedIndex != 1;

    void DupSourceChanged(object? s, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        DupPathLabel.Text = DupInTarget ? "Folder in the target" : "Folder";
        DupPath.Watermark = DupInTarget ? "Folder inside the target (empty = the whole target)" : "Any folder, e.g. D:\\Photos";
        DupPath.Text = "";
        ShowDupIgnores();
    }

    /// <summary>This session's list: one for "inside the target", one for a custom path (until the app closes).</summary>
    string DupKey => $"{_t.Id}:dup:{(DupInTarget ? "target" : "custom")}";

    /// <summary>Everything Check duplicates leaves out (besides the built-in rules): Settings' Check duplicates ticks and
    /// this session's list.</summary>
    List<IgnoreSpec> DupSpecs(string key)
    {
        var c = CmpIgnoresFor(key);
        return IgnoreSets.CollectDupes(_t).Concat(c.Typed).Concat(c.Refs.SelectMany(RefSpecs)).ToList();
    }

    /// <summary>The line above the results: "Ignored folders and files… (n)" and what's ignored.</summary>
    void ShowDupIgnores()
    {
        DupIgnoreGroup.Children.Clear();
        var c = CmpIgnoresFor(DupKey);
        var used = IgnoreSets.DescribeDupes(_t);
        var session = string.Join(", ", c.Typed.Select(x => x.Rule + (x.Within.Length > 0 ? $" (within {x.Within})" : "")).Concat(c.Refs.Select(RefLabel)));
        var bits = new[] { used.Length > 0 ? "From Settings: " + used : "", session.Length > 0 ? "This session: " + session : "" }.Where(x => x.Length > 0).ToList();
        var summary = (bits.Count == 0 ? "Nothing ignored (besides the built-in rules)." : string.Join(" · ", bits)) + " Empty files aren't listed.";
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var btn = Ui.Button($"Ignored folders and files… ({c.Count})", "ghost", async (_, _) => await DupIgnoreDialog());
        btn.Name = "DupIgnoreDialogBtn";
        btn.Tag = "lock";
        ToolTip.SetTip(btn, "One-off folders and files to leave out of this check, until the app closes. For good: tick Check duplicates in Settings › Ignored folders and files.");
        row.Children.Add(btn);
        var text = Ui.Text(summary, "muted", "small");
        text.Name = "DupIgnoreSummary";
        text.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        text.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        text.MaxWidth = 900;
        text.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        ToolTip.SetTip(text, string.Join("\n", bits));
        row.Children.Add(text);
        DupIgnoreGroup.Children.Add(row);
    }

    /// <summary>The same dialog as Compare's, for this tab's list: greyed in "+ Add from Settings" is what's ticked
    /// Check duplicates there. Afterwards the results follow: added = taken out at once, removed = checked again.</summary>
    async Task DupIgnoreDialog()
    {
        await CompareIgnoreDialog(new List<CmpSource> { new(DupKey, DupInTarget ? "Inside the target" : "Custom path", null) },
            "Ignored folders and files for Check duplicates",
            "Left out of this check until the app closes, together with the rules ticked Check duplicates in Settings. A path with \\ counts from the folder that's checked.",
            (group, key) =>
            {
                bool on = group ? _t.IgnoreGroups.FirstOrDefault(g => g.Id == key)?.Dupes == true
                                : IgnoreSets.UseOf(_t, key[(key.StartsWith("file:") ? 5 : 7)..], key.StartsWith("file:")).Dupes;
                return on ? "ticked Check duplicates in Settings" : null;
            },
            async (added, removed) =>
            {
                ShowDupIgnores();
                if (removed && _dupChecked && _dupFolder != null) await RunDupes(keep: true);
                else if (added) ApplyDupIgnores();
            });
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

    /// <summary>The folder last checked and the list it used (for right-click ignores and updating the results).</summary>
    string? _dupFolder;
    string _dupFolderKey = "";

    async Task RunDupes(bool keep = false)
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
        var key = DupKey;
        var rules = new IgnoreRules(DupSpecs(key)).WithRoot(folder);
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
        var ticked = keep ? _dupRows.Where(r => r.IsChecked).Select(r => r.File.FullPath.ToLowerInvariant()).ToHashSet() : new();
        if (!keep) _dupCollapsed.Clear();
        SetDupRows(groups, inTarget, ticked);
        _dupFolder = folder;
        _dupFolderKey = key;
        _dupChecked = true;
        DupNote.Text = skip.Count > 0 ? $"This folder contains the target: {root} was skipped." : "";
        DupNote.IsVisible = skip.Count > 0;
        RebuildDupes();
        if (keep) { Win.ShowToast("Checked again with the changed ignore list"); return; }
        var summary = $"{Ui.N(groups.Count, "set", "sets")} of duplicates · {Ui.N(groups.Sum(g => g.Files.Count), "file", "files")} · {PathUtil.FormatBytes(groups.Sum(g => g.Freeable))} could be freed";
        AddHistory(HistoryKind.Compare, $"Check duplicates · {folder}", summary, groups.Sum(g => g.Files.Count), groups.Sum(g => g.Freeable), 0, false, null, null);
        NotifyIfLong(took, "Check duplicates finished", $"{_t.Label}: {summary}");
    }

    /// <summary>One row per copy, a header per set; <paramref name="ticked"/> (full paths, lower case) stay ticked.</summary>
    void SetDupRows(List<DupGroup> groups, bool inTarget, HashSet<string> ticked)
    {
        int i = 0;
        _dupRows = groups.SelectMany(g =>
        {
            i++;
            var header = $"{i}. {g.Name}   —   {g.Files.Count} copies · {PathUtil.FormatBytes(g.Size)} each · {PathUtil.FormatBytes(g.Freeable)} could be freed";
            return g.Files.Select(f => new DupRow { File = f, Set = g, Group = header, InTarget = inTarget, Changed = UpdateDupTicked });
        }).ToList();
        foreach (var r in _dupRows) if (ticked.Contains(r.File.FullPath.ToLowerInvariant())) r.IsChecked = true;
    }

    /// <summary>After rules were added: the ignored copies leave at once (no new scan); a set left with one copy goes.</summary>
    void ApplyDupIgnores()
    {
        if (_dupFolder == null || _dupRows.Count == 0) return;
        var rules = new IgnoreRules(DupSpecs(_dupFolderKey)).WithRoot(_dupFolder);
        var ticked = _dupRows.Where(r => r.IsChecked).Select(r => r.File.FullPath.ToLowerInvariant()).ToHashSet();
        int before = _dupRows.Count;
        var groups = _dupRows.Select(r => r.Set).Distinct()
            .Select(g => new DupGroup(g.Name, g.Size, g.Files.Where(f => !rules.IsUnderIgnored(f.RelPath, false)).ToList()))
            .Where(g => g.Files.Count > 1).OrderByDescending(g => g.Freeable).ThenBy(g => g.Name, PathUtil.Cmp).ToList();
        SetDupRows(groups, _dupRows[0].InTarget, ticked);
        RebuildDupes();
        if (before > _dupRows.Count) Win.ShowToast($"{Ui.N(before - _dupRows.Count, "file", "files")} left out of the results");
    }

    // ---------- right-click › add to ignored folders / files ----------

    const string DupTempText = "Left out of this check until the app closes. It's listed under Ignored folders and files… above the results. A path (this path only) counts from the folder that was checked; checking another folder won't match it, a name (this name everywhere) works from any folder.";
    const string DupPermText = "Added to Settings › Ignored folders and files with only Check duplicates ticked (Compare and Find copies stay off, so backups don't change). A path (this path only) counts from the folder that was checked.";
    const string DupPermFileText = "Saved in Settings with only Check duplicates ticked (Compare and Find copies stay off, so backups don't change): 5 or fewer files as individual rules, more in a group. A path (this path only) counts from the folder that was checked.";

    /// <summary>The checked folder and what's already ignored there, for bringing folders down to common ones.</summary>
    PickRoots DupRoots(string key)
    {
        if (_dupFolder == null) return new PickRoots(Array.Empty<(string, string)>(), (_, _, _) => false);
        var folder = _dupFolder;
        var rules = new IgnoreRules(DupSpecs(key)).WithRoot(folder);
        var skip = _root != null && !PathUtil.IsSameOrInside(folder, _root) ? TargetLocator.SkipFor(folder, _root) : Array.Empty<string>();
        bool atTargetRoot = _root != null && PathUtil.Cmp.Equals(PathUtil.Normalize(folder), PathUtil.Normalize(_root));
        return new PickRoots(new[] { (folder, "the folder") }, (r, rel, isFolder) =>
        {
            if (isFolder && skip.Count > 0 && skip.Contains(PathUtil.Normalize(Path.Combine(r, rel)), PathUtil.Cmp)) return true;
            if (isFolder && atTargetRoot && !rel.Contains('\\') && IgnoreRules.TargetRootFolders.Contains(rel, PathUtil.Cmp)) return true;
            return isFolder ? rules.IgnoreFolder(rel) : rules.IgnoreFile(PathUtil.NameOf(rel), rel);
        });
    }

    async void DupIgnoreFoldersClick(object? s, RoutedEventArgs e)
    {
        if (_busy || _dupFolder == null) return;
        var rows = DupGrid.SelectedItems.OfType<DupRow>().ToList();
        var key = _dupFolderKey;
        var items = FolderItems(rows.Select(r => (key, "", PathUtil.ParentRel(r.File.RelPath))), rows.Select(r => (key, r.File.RelPath)), DupRoots);
        if (items.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "Files right in the checked folder have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnore("Add to ignored folders", "Left out of Check duplicates. Nothing is deleted.",
            items, matchChoice: true, files: false, side: null, DupTempText, DupPermText, "Check duplicates", NarrowNote);
        if (picked == null || picked.Picks.Count == 0) return;
        DupAddIgnores(picked, files: false);
    }

    async void DupIgnoreFilesClick(object? s, RoutedEventArgs e)
    {
        if (_busy || _dupFolder == null) return;
        var rows = DupGrid.SelectedItems.OfType<DupRow>().ToList();
        var seen = new HashSet<string>();
        var items = rows.Where(r => seen.Add(r.File.RelPath.ToLowerInvariant()))
            .Select(r => new IgnorePickItem { Key = _dupFolderKey, Path = r.File.RelPath }).ToList();
        if (items.Count == 0) { Win.ShowToast("Select a file first.", error: true); return; }
        var picked = await AskIgnore("Add to ignored files", "Left out of Check duplicates. Nothing is deleted.",
            items, matchChoice: true, files: true, side: null, DupTempText, DupPermFileText, "Check duplicates");
        if (picked == null || picked.Picks.Count == 0) return;
        DupAddIgnores(picked, files: true);
    }

    /// <summary>Adds the right-click picks to this tab's session list (temporary), or to Settings with only Check
    /// duplicates ticked (folders and up to 5 files as rules, more files in a group); the results follow at once.</summary>
    void DupAddIgnores(IgnorePick picked, bool files)
    {
        string message;
        if (!picked.Permanent)
        {
            var c = CmpIgnoresFor(_dupFolderKey);
            var have = new HashSet<IgnoreSpec>(c.Typed);
            int added = 0;
            foreach (var (_, rule) in picked.Picks)
                if (have.Add(new IgnoreSpec(rule, files))) { c.Typed.Add(new IgnoreSpec(rule, files)); added++; }
            if (added == 0) { Win.ShowToast("Already ignored."); return; }
            message = "Ignoring in this check: " + Names(picked);
        }
        else if (files && !picked.Individual)
        {
            var (g, added) = FilesIntoGroup(picked);
            g.Dupes = true;
            message = $"Saved in the ignore group \"{g.Name}\" (Check duplicates): {Ui.N(added, "file", "files")}";
        }
        else
        {
            var list = files ? _t.IgnoredFiles : _t.IgnoredFolders;
            var have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in list) have.TryAdd(x, x);
            var names = new List<string>();
            foreach (var (_, rule) in picked.Picks)
            {
                if (have.TryGetValue(rule, out var stored))
                {
                    if (IgnoreSets.UseOf(_t, stored, files).Dupes) continue;
                    IgnoreSets.SetUse(_t, stored, files, dupes: true);
                    names.Add(rule + " (already in Settings: now used here)");
                    continue;
                }
                list.Add(rule);
                have[rule] = rule;
                IgnoreSets.SetUse(_t, rule, files, compare: false, find: false, dupes: true);
                names.Add(rule);
            }
            if (names.Count == 0) { Win.ShowToast("Already ignored."); return; }
            message = "Saved in Settings (Check duplicates): " + Shorten(names);
        }
        if (picked.Permanent) { Store.SaveTargets(); LoadIgnores(); LoadIgnoreGroups(); }
        ShowDupIgnores();
        ApplyDupIgnores();
        Win.ShowToast(message);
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
