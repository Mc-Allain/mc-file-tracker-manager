using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

public partial class TargetView
{
    void InitManage()
    {
        LoadRecords();
        LoadPresets();
        VideoLimitBox.Value = (decimal)_t.VideoLimitMb;
        LoadIgnores();
    }

    // ---------- records ----------

    void LoadRecords()
    {
        var root = _root ?? _t.LastKnownPath;
        RecordList.ItemsSource = _t.Records.Select(r => new RecordRow
        {
            Record = r,
            Line = $"{r.PcFolder}   →   {(r.TargetSubPath.Length == 0 ? root : Path.Combine(root, r.TargetSubPath))}",
            Warning = !Directory.Exists(r.PcFolder) ? "The PC folder doesn't exist." : null,
        }).ToList();
        RecordsEmpty.IsVisible = _t.Records.Count == 0;
        SubPairs.Content = _t.Records.Count > 0 ? $"Folder pairs ({_t.Records.Count})" : "Folder pairs";
        RefreshSources();
    }

    Record? SelectedRecord => (RecordList.SelectedItem as RecordRow)?.Record;

    async void AddRecordClick(object? s, RoutedEventArgs e) => await EditRecord(null);

    async void EditRecordClick(object? s, RoutedEventArgs e)
    {
        if (SelectedRecord is Record r) await EditRecord(r);
        else Win.ShowToast("Select a folder pair first.", error: true);
    }

    async Task EditRecord(Record? existing)
    {
        var d = new DialogWindow(existing == null ? "New folder pair" : "Edit folder pair", 620);
        d.Body.Children.Add(Ui.Text("Name", "muted"));
        var name = new TextBox { Text = existing?.Name ?? "" , Watermark = "e.g. Photos" };
        d.Body.Children.Add(name);

        d.Body.Children.Add(Ui.Text("Folder on the PC", "muted"));
        var pc = new TextBox { Text = existing?.PcFolder ?? "" };
        pc.Classes.Add("mono");
        var pcRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        pcRow.Children.Add(pc);
        var pcBrowse = Ui.Button("Browse…", "ghost", async (_, _) =>
        {
            var p = await Dialogs.PickFolder(Win, "Folder on the PC", pc.Text);
            if (p == null) return;
            pc.Text = PathUtil.Normalize(p);
            if (string.IsNullOrWhiteSpace(name.Text)) name.Text = Path.GetFileName(pc.Text);
        });
        Grid.SetColumn(pcBrowse, 1);
        pcRow.Children.Add(pcBrowse);
        d.Body.Children.Add(pcRow);

        var rootShown = _root ?? _t.LastKnownPath;
        d.Body.Children.Add(Ui.Text($"Folder in the target (inside {rootShown}; empty = the target root)", "muted"));
        var sub = new TextBox { Text = existing?.TargetSubPath ?? "", Watermark = "e.g. Photos" };
        sub.Classes.Add("mono");
        var subRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        subRow.Children.Add(sub);
        var subBrowse = Ui.Button("Browse…", "ghost", async (_, _) =>
        {
            if (_root == null) { Win.ShowToast("Connect the target to browse it; you can type the folder instead.", error: true); return; }
            var start = Path.Combine(_root, sub.Text ?? "");
            var p = await Dialogs.PickFolder(Win, "Folder in the target", Directory.Exists(start) ? start : _root);
            if (p == null) return;
            if (!PathUtil.IsSameOrInside(p, _root)) { Win.ShowToast("Pick a folder inside the target.", error: true); return; }
            var rel = Path.GetRelativePath(_root, PathUtil.Normalize(p));
            sub.Text = rel == "." ? "" : rel;
        });
        Grid.SetColumn(subBrowse, 1);
        subRow.Children.Add(subBrowse);
        d.Body.Children.Add(subRow);
        d.Body.Children.Add(Ui.Text("The folder in the target doesn't have to exist yet: it's created when you first back up.", "muted", "small"));

        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        void Fail(string m) { ((TextBlock)err.Child!).Text = m; err.IsVisible = true; }

        bool saved = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Save", "accent", async () =>
        {
            var n = (name.Text ?? "").Trim();
            var p = (pc.Text ?? "").Trim();
            var sp = PathUtil.CleanRel(sub.Text ?? "");
            if (n.Length == 0) { Fail("Enter a name."); return; }
            if (p.Length == 0 || !Path.IsPathFullyQualified(p)) { Fail("Pick the folder on the PC."); return; }
            if (!Directory.Exists(p)) { Fail("The PC folder doesn't exist."); return; }
            p = PathUtil.Normalize(p);
            if (TargetLocator.CheckSubPath(sp) is string e1) { Fail(e1); return; }
            var targetFolder = sp.Length == 0 ? rootShown : Path.Combine(rootShown, sp);
            if (TargetLocator.CheckNotNested(p, rootShown) is string e2) { Fail(e2); return; }
            if (_t.Records.Any(r => r != existing && PathUtil.Cmp.Equals(r.Name, n))) { Fail("Another folder pair has this name."); return; }
            if (TargetLocator.SameDrive(p, rootShown))
            {
                bool ok = await Dialogs.Confirm(Win, "Same drive", "The PC folder is on the same drive as the backup target. If that drive fails, both are lost. Save anyway?", okText: "Save anyway");
                if (!ok) return;
            }
            var r = existing ?? new Record();
            r.Name = n;
            r.PcFolder = p;
            r.TargetSubPath = sp;
            if (existing == null) _t.Records.Add(r);
            Store.SaveTargets();
            saved = true;
            d.Close();
        }, isDefault: true);
        d.Opened += (_, _) => name.Focus();
        await d.ShowDialog(Win);
        if (saved) { LoadRecords(); LoadPresets(); }
    }

    async void DeleteRecordClick(object? s, RoutedEventArgs e)
    {
        if (SelectedRecord is not Record r) { Win.ShowToast("Select a folder pair first.", error: true); return; }
        var inPresets = _t.Presets.Where(p => p.RecordIds.Contains(r.Id)).Select(p => p.Name).ToList();
        bool ok = await Dialogs.Confirm(Win, "Delete folder pair",
            $"Delete the folder pair \"{r.Name}\"? Only the folder pair is removed from the app: no files on the PC or in the backup are touched." +
            (inPresets.Count > 0 ? $"\n\nIt's also removed from these pair groups: {string.Join(", ", inPresets)}." : ""),
            okText: "Delete folder pair");
        if (!ok) return;
        _t.Records.Remove(r);
        foreach (var p in _t.Presets) p.RecordIds.Remove(r.Id);
        Store.SaveTargets();
        LoadRecords();
        LoadPresets();
    }

    async void CompareRecordClick(object? s, RoutedEventArgs e)
    {
        if (SelectedRecord is not Record r) { Win.ShowToast("Select a folder pair first.", error: true); return; }
        var opt = (SourceBox.ItemsSource as List<SourceOption>)?.FirstOrDefault(o => o.Kind == "record" && o.Id == r.Id);
        if (opt == null) return;
        SourceBox.SelectedItem = opt;
        SelectTab(TabCompare);
        await RunCompare(opt);
    }

    /// <summary>The Folder pairs tab's sub-tabs: folder pairs, pair groups.</summary>
    void PairsSubClick(object? s, RoutedEventArgs e)
    {
        PanelRecords.IsVisible = SubPairs.IsChecked == true;
        PanelPresets.IsVisible = SubGroups.IsChecked == true;
    }

    // ---------- pair groups (stored as presets) ----------

    void LoadPresets()
    {
        PresetList.ItemsSource = _t.Presets.Select(p => new PresetRow
        {
            Preset = p,
            Line = p.RecordIds.Count == 0 ? "No folder pairs" : string.Join(", ", p.RecordIds.Select(id => _t.Records.FirstOrDefault(r => r.Id == id)?.Name ?? "(deleted)")),
        }).ToList();
        PresetsEmpty.IsVisible = _t.Presets.Count == 0;
        SubGroups.Content = _t.Presets.Count > 0 ? $"Pair groups ({_t.Presets.Count})" : "Pair groups";
        RefreshSources();
    }

    Preset? SelectedPreset => (PresetList.SelectedItem as PresetRow)?.Preset;

    async void AddPresetClick(object? s, RoutedEventArgs e) => await EditPreset(null);

    async void EditPresetClick(object? s, RoutedEventArgs e)
    {
        if (SelectedPreset is Preset p) await EditPreset(p);
        else Win.ShowToast("Select a pair group first.", error: true);
    }

    async Task EditPreset(Preset? existing)
    {
        if (_t.Records.Count == 0) { await Dialogs.Message(Win, "No folder pairs yet", "A pair group groups folder pairs. Add folder pairs on the Folder pairs sub-tab first."); return; }
        var d = new DialogWindow(existing == null ? "New pair group" : "Edit pair group", 560);
        d.Body.Children.Add(Ui.Text("Name", "muted"));
        var name = new TextBox { Text = existing?.Name ?? "", Watermark = "e.g. Weekly backup" };
        d.Body.Children.Add(name);
        d.Body.Children.Add(Ui.Text("Folder pairs in this group", "muted"));
        var boxes = new List<(Record R, CheckBox C)>();
        var list = new StackPanel { Spacing = 2 };
        foreach (var r in _t.Records)
        {
            var c = new CheckBox { Content = $"{r.Name}   ({r.PcFolder})", IsChecked = existing?.RecordIds.Contains(r.Id) == true };
            boxes.Add((r, c));
            list.Children.Add(c);
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 300, Content = list });
        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        bool saved = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Save", "accent", () =>
        {
            var n = (name.Text ?? "").Trim();
            var ids = boxes.Where(b => b.C.IsChecked == true).Select(b => b.R.Id).ToList();
            string? problem = n.Length == 0 ? "Enter a name." : ids.Count == 0 ? "Tick at least one folder pair." : _t.Presets.Any(p => p != existing && PathUtil.Cmp.Equals(p.Name, n)) ? "Another pair group has this name." : null;
            if (problem != null) { ((TextBlock)err.Child!).Text = problem; err.IsVisible = true; return; }
            var p = existing ?? new Preset();
            p.Name = n;
            p.RecordIds = ids;
            if (existing == null) _t.Presets.Add(p);
            Store.SaveTargets();
            saved = true;
            d.Close();
        }, isDefault: true);
        d.Opened += (_, _) => name.Focus();
        await d.ShowDialog(Win);
        if (saved) LoadPresets();
    }

    async void DeletePresetClick(object? s, RoutedEventArgs e)
    {
        if (SelectedPreset is not Preset p) { Win.ShowToast("Select a pair group first.", error: true); return; }
        bool ok = await Dialogs.Confirm(Win, "Delete pair group", $"Delete the pair group \"{p.Name}\"? Its folder pairs stay, and no files are touched.", okText: "Delete pair group");
        if (!ok) return;
        _t.Presets.Remove(p);
        Store.SaveTargets();
        LoadPresets();
    }

    async void ComparePresetClick(object? s, RoutedEventArgs e)
    {
        if (SelectedPreset is not Preset p) { Win.ShowToast("Select a pair group first.", error: true); return; }
        var opt = (SourceBox.ItemsSource as List<SourceOption>)?.FirstOrDefault(o => o.Kind == "preset" && o.Id == p.Id);
        if (opt == null) return;
        SourceBox.SelectedItem = opt;
        SelectTab(TabCompare);
        await RunCompare(opt);
    }

    // ---------- history ----------

    void LoadHistory()
    {
        var list = Store.LoadHistory(_t.Id).Select(h => new HistoryRow { Entry = h }).ToList();
        HistoryList.ItemsSource = list;
        HistoryEmpty.IsVisible = list.Count == 0;
        if (list.Count > 0) HistoryList.SelectedIndex = 0;
        else { HistoryDetail.Text = ""; HistoryTitle.Text = "Details"; OpenLogBtn.IsVisible = false; }
    }

    void HistorySelected(object? s, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryRow h) return;
        HistoryTitle.Text = $"{h.Kind} · {h.When}";
        var head = $"{h.Title}\n{h.Summary}\n\n";
        HistoryDetail.Text = head + (h.Entry.Details.Count > 0 ? string.Join("\n", h.Entry.Details) : "(no file list for this entry)");
        OpenLogBtn.IsVisible = h.Entry.LogFile != null && File.Exists(h.Entry.LogFile);
        OpenLogBtn.Tag = h.Entry.LogFile;
    }

    void OpenLogClick(object? s, RoutedEventArgs e)
    {
        if (OpenLogBtn.Tag is string p && File.Exists(p))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true }); }
            catch (Exception ex) { Win.ShowToast(ex.Message, error: true); }
        }
    }

    async void ClearHistoryClick(object? s, RoutedEventArgs e)
    {
        bool ok = await Dialogs.Confirm(Win, "Clear history", $"Clear the history list of \"{_t.Label}\"? This only clears the list in the app; log files and backups are not touched.", okText: "Clear history");
        if (!ok) return;
        Store.ClearHistory(_t.Id);
        LoadHistory();
    }

    // ---------- target settings ----------

    async void SaveVideoLimitClick(object? s, RoutedEventArgs e) => await SetVideoLimit((double)(VideoLimitBox.Value ?? 200));
    async void ResetVideoLimitClick(object? s, RoutedEventArgs e) => await SetVideoLimit(200);

    async Task SetVideoLimit(double mb)
    {
        mb = Math.Round(mb, 2);
        if (mb < 1) mb = 1;
        if (Math.Abs(mb - _t.VideoLimitMb) < 0.001) { VideoLimitBox.Value = (decimal)mb; Win.ShowToast("No change"); return; }
        bool lower = mb < _t.VideoLimitMb;
        bool ok = await Dialogs.Confirm(Win, "Change the large video limit?",
            $"From {_t.VideoLimitMb:0.##} MB to {mb:0.##} MB for \"{_t.Label}\".\n\n" +
            (lower
                ? $"More videos will count as large: when a video changes and its old version in the backup is over {mb:0.##} MB, you'll be offered to DELETE the old version. Nothing is deleted without you choosing it in the review."
                : $"Fewer videos will count as large: old versions up to {mb:0.##} MB will be kept in {IgnoreRules.VersionsFolder}\\, which uses more space on the target."),
            okText: "Change limit", danger: lower);
        if (!ok) { VideoLimitBox.Value = (decimal)_t.VideoLimitMb; return; }
        _t.VideoLimitMb = mb;
        VideoLimitBox.Value = (decimal)mb;
        Store.SaveTargets();
        if (_results.Count > 0) { RebuildRowsForLimit(); }
        Win.ShowToast($"Large video limit: {mb:0.##} MB");
    }

    /// <summary>The notes in the grid depend on the limit: rebuild the rows, keeping the ticks.</summary>
    void RebuildRowsForLimit()
    {
        var ticks = _rows.SelectMany(r => r.Leaves).ToDictionary(l => (l.Result, l.Item.RelPath), l => l.IsChecked);
        _rows.Clear();
        foreach (var r in _results)
            foreach (var item in r.Items)
            {
                var row = new ResultRow(item, r, null, r.Session.Name, VideoLimitBytes, QueueTotals);
                foreach (var leaf in row.Leaves)
                    if (ticks.TryGetValue((r, leaf.Item.RelPath), out var v)) leaf.IsChecked = v ?? false;
                _rows.Add(row);
            }
        RebuildView();
    }

    // Settings › Ignored folders and files: one table. Fixed column widths keep each ✕ right next to its rule.
    const double IgnTypeW = 70, IgnRuleW = 250, IgnMatchW = 380, IgnActW = 44;

    void LoadIgnores()
    {
        var rows = new StackPanel();
        rows.Children.Add(IgnoreRow(null, "Type", "Rule", "Matches", header: true));
        int i = 0;
        foreach (var rule in _t.IgnoredFolders.ToList())
            rows.Children.Add(IgnoreRow(i++, "Folder", rule, DescribeRule(rule, file: false), remove: () => RemoveIgnore(rule, file: false)));
        foreach (var rule in _t.IgnoredFiles.ToList())
            rows.Children.Add(IgnoreRow(i++, "File", rule, DescribeRule(rule, file: true), remove: () => RemoveIgnore(rule, file: true)));
        if (i == 0)
            rows.Children.Add(IgnoreRow(i++, "", "None of your own yet", "add folders or files above", muted: true));
        foreach (var f in IgnoreRules.DefaultFolders)
            rows.Children.Add(IgnoreRow(i++, "Folder", f, "built in: every folder with that name", muted: true));
        foreach (var f in IgnoreRules.TargetRootFolders)
            rows.Children.Add(IgnoreRow(i++, "Folder", f, "built in: the app's folder, at the target root only", muted: true));
        foreach (var f in IgnoreRules.DefaultFiles)
            rows.Children.Add(IgnoreRow(i++, "File", f, "built in: every file " + (f.Contains('*') ? "matching that" : "with that name"), muted: true));
        IgnoreTable.Child = rows;
    }

    /// <summary>What a rule matches, in words.</summary>
    static string DescribeRule(string rule, bool file)
    {
        var what = file ? "file" : "folder";
        bool wild = rule.IndexOfAny(new[] { '*', '?' }) >= 0;
        if (rule.StartsWith('\\')) return $"only this {what}, right inside the compared folder";
        if (rule.Contains('\\')) return wild ? $"only paths like this, from the compared folder" : $"only this {what}, at this path from the compared folder";
        return wild ? $"every {what} matching that" : $"every {what} with that name";
    }

    /// <summary>A table row: striped, highlighted under the mouse; yours end with ✕, built-in ones with 🔒.</summary>
    Control IgnoreRow(int? index, string type, string rule, string matches, bool header = false, bool muted = false, Func<Task>? remove = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions($"{IgnTypeW},{IgnRuleW},{IgnMatchW},{IgnActW}"), MinHeight = 32 };
        TextBlock Cell(string text, int col, params string[] cls)
        {
            var t = Ui.Text(text, cls);
            t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
            t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            t.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            t.Margin = new Avalonia.Thickness(10, 0, 6, 0);
            ToolTip.SetTip(t, text);
            Grid.SetColumn(t, col);
            g.Children.Add(t);
            return t;
        }
        var extra = header ? new[] { "small" } : muted ? new[] { "muted" } : Array.Empty<string>();
        var c0 = Cell(type, 0, extra);
        var c1 = Cell(rule, 1, header ? extra : extra.Append("mono").ToArray());
        var c2 = Cell(matches, 2, header ? extra : extra.Append("small").ToArray());
        if (header) foreach (var c in new[] { c0, c1, c2 }) c.FontWeight = Avalonia.Media.FontWeight.SemiBold;

        var row = new Border { Child = g };
        if (header)
        {
            row.Bind(Border.BackgroundProperty, row.GetResourceObservable("Panel2"));
            row.BorderThickness = new Avalonia.Thickness(0, 0, 0, 1);
            row.Bind(Border.BorderBrushProperty, row.GetResourceObservable("Line"));
            return row;
        }
        var restKey = index % 2 == 1 ? "Panel2" : "Panel";
        row.Bind(Border.BackgroundProperty, row.GetResourceObservable(restKey));
        row.PointerEntered += (_, _) => row.Bind(Border.BackgroundProperty, row.GetResourceObservable("AccentSoft"));
        row.PointerExited += (_, _) => row.Bind(Border.BackgroundProperty, row.GetResourceObservable(restKey));

        if (remove != null)
        {
            var rm = Ui.Button("✕", "plain small danger", async (_, _) => await remove());
            rm.Tag = "ignore-remove:" + rule;
            rm.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            rm.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            ToolTip.SetTip(rm, $"Stop ignoring {rule}");
            Grid.SetColumn(rm, 3);
            g.Children.Add(rm);
        }
        else if (muted && type.Length > 0)
        {
            var lockIcon = Ui.Text("🔒", "muted", "small");
            lockIcon.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            lockIcon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            ToolTip.SetTip(lockIcon, "Built in: always ignored, can't be removed");
            Grid.SetColumn(lockIcon, 3);
            g.Children.Add(lockIcon);
        }
        return row;
    }

    async Task RemoveIgnore(string rule, bool file)
    {
        bool ok = await Dialogs.Confirm(Win, "Stop ignoring?", $"{(file ? "The file" : "The folder")} rule \"{rule}\" is removed: it will be included in comparisons again.", okText: "Remove rule");
        if (!ok) return;
        (file ? _t.IgnoredFiles : _t.IgnoredFolders).Remove(rule);
        Store.SaveTargets();
        LoadIgnores();
        IgnoreChanged();
    }

    void IgnoreChanged()
    {
        if (_results.Count > 0) ClearResults("The ignored folders changed. Compare again (F5).");
        if (Tree.ItemsSource != null) LoadTree();
    }

    void AddIgnoreClick(object? s, RoutedEventArgs e) => AddIgnore(IgnoreBox.Text ?? "");

    void AddIgnore(string raw)
    {
        var rule = IgnoreRules.Clean(raw);
        var err = IgnoreRules.Validate(rule);
        if (err == null && _t.IgnoredFolders.Contains(rule, PathUtil.Cmp)) err = "That's already in the list.";
        if (err == null && IgnoreRules.DefaultFolders.Contains(rule, PathUtil.Cmp)) err = "That's already ignored (built in).";
        IgnoreErr.IsVisible = err != null;
        IgnoreErrText.Text = err ?? "";
        if (err != null) return;
        _t.IgnoredFolders.Add(rule);
        Store.SaveTargets();
        IgnoreBox.Text = "";
        LoadIgnores();
        ApplyAddedIgnores(); // adding only leaves things out: filter the comparison again, no new scan
    }

    async void BrowseIgnoreClick(object? s, RoutedEventArgs e)
    {
        var p = await Dialogs.PickFolder(Win, "Pick a folder to ignore (its name is used)", _t.DownloadPath);
        if (p == null) return;
        var name = Path.GetFileName(PathUtil.Normalize(p));
        if (string.IsNullOrEmpty(name)) { Win.ShowToast("Pick a folder, not a drive.", error: true); return; }
        AddIgnore(name);
    }

    void AddIgnoreFileClick(object? s, RoutedEventArgs e) => AddIgnoreFile(IgnoreFileBox.Text ?? "");

    /// <summary>A file rule from the box: a name, a path from the compared folder, or a full path (turned into one).</summary>
    void AddIgnoreFile(string raw)
    {
        string? err = null;
        string rule;
        string? from = null;
        var typed = raw.Trim().Trim('"');
        if (typed.Length > 2 && Path.IsPathFullyQualified(typed))
        {
            (var r, from) = RelFromFullPath(typed);
            rule = r ?? "";
            if (r == null) err = "That file isn't inside the download path, a folder pair's folder or the target, so there's no compared folder to count from. Use its name instead.";
        }
        else
        {
            rule = IgnoreRules.Clean(typed);
            err = IgnoreRules.Validate(rule)?.Replace("folder", "file");
        }
        if (err == null && _t.IgnoredFiles.Contains(rule, PathUtil.Cmp)) err = "That's already in the list.";
        if (err == null && IgnoreRules.DefaultFiles.Contains(rule, PathUtil.Cmp)) err = "That's already ignored (built in).";
        IgnoreFileErr.IsVisible = err != null;
        IgnoreFileErrText.Text = err ?? "";
        if (err != null) return;
        AddFileRules(new[] { rule });
        IgnoreFileBox.Text = "";
        if (from != null) Win.ShowToast($"Ignoring {rule} (counted from {from})");
    }

    /// <summary>Adds file rules to the target and filters the comparison again (no new scan). Returns the new ones.</summary>
    List<string> AddFileRules(IEnumerable<string> rules)
    {
        var added = rules.Where(r => !_t.IgnoredFiles.Contains(r, PathUtil.Cmp)).Distinct(PathUtil.Cmp).ToList();
        if (added.Count == 0) return added;
        _t.IgnoredFiles.AddRange(added);
        Store.SaveTargets();
        LoadIgnores();
        ApplyAddedIgnores();
        return added;
    }

    async void BrowseIgnoreFileClick(object? s, RoutedEventArgs e)
    {
        var p = await Dialogs.PickFile(Win, "Pick a file to ignore", _t.DownloadPath);
        if (p == null) return;
        var (rel, from) = RelFromFullPath(p);
        var name = Path.GetFileName(p);
        var rule = await AskFileMatch(rel, from, name);
        if (rule == null) return;
        if (_t.IgnoredFiles.Contains(rule, PathUtil.Cmp)) { Win.ShowToast("Already ignored."); return; }
        AddFileRules(new[] { rule });
        Win.ShowToast($"Ignoring {rule}");
    }

    /// <summary>For a picked file: that file only (when it has a compared folder to count from) or every file with its name.</summary>
    async Task<string?> AskFileMatch(string? rel, string? from, string name)
    {
        var d = new DialogWindow("Ignore a file", 600);
        RadioButton? only = null;
        if (rel != null)
        {
            only = new RadioButton { GroupName = "fmatch", IsChecked = true, Content = $"This file only:  {rel}   (from {from})" };
            d.Body.Children.Add(only);
        }
        else d.Body.Children.Add(Ui.Warn("This file isn't inside the download path, a folder pair's folder or the target, so only its name can be used."));
        var any = new RadioButton { GroupName = "fmatch", IsChecked = rel == null, Content = $"Every file named  {name}" };
        d.Body.Children.Add(any);
        string? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Ignore", "accent", () => { result = only?.IsChecked == true ? rel : name; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }
}
