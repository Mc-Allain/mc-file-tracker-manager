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
        LiveWithinCheck(IgnoreWithinBox, IgnoreWithinErr);
        LiveWithinCheck(IgnoreFileWithinBox, IgnoreFileWithinErr);
    }

    // ---------- records ----------

    /// <summary>"   · ignores: Dev junk + 3 rules" for the folder pairs list (or "" when the pair uses none).</summary>
    string PairIgnoresText(Record r)
    {
        var c = IgnoreSets.Describe(_t, r, find: false);
        var f = IgnoreSets.Describe(_t, r, find: true);
        if (c.Length == 0 && f.Length == 0) return "";
        return "   · ignores: " + (c == f ? c : $"compare {(c.Length > 0 ? c : "none")}, find copies {(f.Length > 0 ? f : "none")}");
    }

    void LoadRecords()
    {
        var root = _root ?? _t.LastKnownPath;
        RecordList.ItemsSource = _t.Records.Select(r => new RecordRow
        {
            Record = r,
            Line = $"{r.PcFolder}   →   {(r.TargetSubPath.Length == 0 ? root : Path.Combine(root, r.TargetSubPath))}"
                + PairIgnoresText(r),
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
        var d = new DialogWindow(existing == null ? "New folder pair" : "Edit folder pair", 720);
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
        var containsNote = Ui.Text("", "muted", "small");
        containsNote.Name = "PairContainsTarget";
        containsNote.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        void ShowContains()
        {
            var t = (pc.Text ?? "").Trim();
            bool on = t.Length > 2 && Path.IsPathFullyQualified(t) && TargetLocator.Contains(PathUtil.Normalize(t), rootShown);
            containsNote.IsVisible = on;
            containsNote.Text = on ? $"The target ({rootShown}) is inside this folder: it's skipped when this pair is compared, backed up or searched." : "";
        }
        pc.TextChanged += (_, _) => ShowContains();
        ShowContains();
        d.Body.Children.Add(containsNote);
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
        var (linkView, chosenLinks) = PairIgnorePicker(existing);
        d.Body.Children.Add(linkView);

        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        void Fail(string m) { ((TextBlock)err.Child!).Text = m; err.IsVisible = true; }

        bool saved = false, linksRemoved = false, linksAdded = false;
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
            if (TargetLocator.CheckNotInside(p, rootShown) is string e2) { Fail(e2); return; }
            if (_t.Records.Any(r => r != existing && PathUtil.Cmp.Equals(r.Name, n))) { Fail("Another folder pair has this name."); return; }
            if (TargetLocator.SameDrive(p, rootShown))
            {
                bool ok = await Dialogs.Confirm(Win, "Same drive", "The PC folder is on the same drive as the backup target. If that drive fails, both are lost. Save anyway?", okText: "Save anyway");
                if (!ok) return;
            }
            var r = existing ?? new Record();
            var before = IgnoreSets.Collect(_t, r, find: false);
            r.Name = n;
            r.PcFolder = p;
            r.TargetSubPath = sp;
            r.IgnoreLinks = chosenLinks();
            var after = IgnoreSets.Collect(_t, r, find: false);
            linksRemoved = before.Except(after).Any();
            linksAdded = after.Except(before).Any();
            if (existing == null) _t.Records.Add(r);
            Store.SaveTargets();
            saved = true;
            d.Close();
        }, isDefault: true);
        d.Opened += (_, _) => name.Focus();
        await d.ShowDialog(Win);
        if (saved)
        {
            LoadRecords();
            LoadPresets();
            LoadIgnoreGroups();
            // the linked groups changed: the comparison follows (fewer ignored = compare again)
            if (linksRemoved) IgnoreChanged();
            else if (linksAdded) ApplyAddedIgnores();
            ShowIgnoreBoxes(FindSource);
        }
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
            var c = new CheckBox { Content = Ui.Label($"{r.Name}   ({r.PcFolder})"), IsChecked = existing?.RecordIds.Contains(r.Id) == true };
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
    /// <summary>The rules table's columns: Rule and Matches share the room left, so none is hidden.</summary>
    static ColumnSet RuleCols => ColumnSet.For("settings-rules", new[] { IgnTypeW, IgnRuleW, IgnWithinW, IgnMatchW, IgnUseW, IgnFindW, IgnSideW, IgnDupW, IgnActW }, 1, 3);

    const double IgnTypeW = 60, IgnRuleW = 156, IgnWithinW = 124, IgnMatchW = 170, IgnSideW = 84, IgnUseW = 110, IgnFindW = 100, IgnDupW = 96, IgnActW = 76;

    /// <summary>A Find side dropdown: "—" (not used in Find copies there), A, B or A + B. Picking a side turns Find copies
    /// on; "—" turns it off. <paramref name="set"/> gets null for "—".</summary>
    static ComboBox SideCombo(bool on, string side, string name, Action<string?> set)
    {
        var c = new ComboBox
        {
            ItemsSource = new[] { "—", "A", "B", "A + B" },
            SelectedIndex = !on ? 0 : IgnoreSets.CleanSide(side) switch { "B" => 2, "AB" => 3, _ => 1 },
            Name = name, MinWidth = 0, Padding = new Avalonia.Thickness(6, 2), Margin = new Avalonia.Thickness(2, 3),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        ToolTip.SetTip(c, "Which side it leaves files out of in Find copies (A = the PC folder, B = the target). — = not used in Find copies here. Compare always uses both sides.");
        c.SelectionChanged += (_, _) => set(c.SelectedIndex switch { 0 => null, 2 => "B", 3 => "AB", _ => "A" });
        return c;
    }

    // the row being edited (only one at a time), what's typed in it, and why it couldn't be saved
    (bool File, string Rule)? _editingIgnore;
    string _editText = "";
    string? _editError;
    TextBox? _editBox;
    string _editWithin = "";
    TextBox? _editWithinBox;

    void LoadIgnores()
    {
        RuleCols.Begin();
        var rows = new StackPanel();
        rows.Children.Add(IgnoreRow(null, "Type", "Rule", "Matches", header: true));
        // (below the rules: the groups table)
        int i = 0;
        foreach (var rule in _t.IgnoredFolders.ToList())
            rows.Children.Add(IgnoreRow(i++, "Folder", rule, DescribeRule(rule, file: false, IgnoreSets.UseOf(_t, rule, false).Within), userFile: false));
        foreach (var rule in _t.IgnoredFiles.ToList())
            rows.Children.Add(IgnoreRow(i++, "File", rule, DescribeRule(rule, file: true, IgnoreSets.UseOf(_t, rule, true).Within), userFile: true));
        if (i == 0)
            rows.Children.Add(IgnoreRow(i++, "", "None of your own yet", "add folders or files above", muted: true));
        foreach (var f in IgnoreRules.DefaultFolders)
            rows.Children.Add(IgnoreRow(i++, "Folder", f, "built in: every folder with that name", muted: true));
        foreach (var f in IgnoreRules.TargetRootFolders)
            rows.Children.Add(IgnoreRow(i++, "Folder", f, "built in: the app's folder, at the target root only", muted: true));
        foreach (var f in IgnoreRules.DefaultFiles)
            rows.Children.Add(IgnoreRow(i++, "File", f, "built in: every file " + (f.Contains('*') ? "matching that" : "with that name"), muted: true));
        IgnoreTable.Child = RuleCols.Wrap(rows);
        LoadIgnoreGroups();
    }

    /// <summary>A rule's Compare / Find copies tick changed: filter the comparison again (on) or clear it (off).</summary>
    void IgnoreUseChanged(bool compareChanged, bool compareNowOn)
    {
        Store.SaveTargets();
        if (compareChanged)
        {
            if (compareNowOn) ApplyAddedIgnores();
            else IgnoreChanged();
        }
        ShowIgnoreBoxes(FindSource); // the Find copies summary line
        if (_dupInitialized) ShowDupIgnores();
    }

    /// <summary>What a rule matches, in words.</summary>
    static string DescribeRule(string rule, bool file, string within = "")
    {
        var what = file ? "file" : "folder";
        bool wild = rule.IndexOfAny(new[] { '*', '?' }) >= 0;
        var parents = IgnoreRules.IsAnywhere(within) ? new List<string>() : IgnoreRules.ParseWithin(within);
        var from = parents.Count == 0 ? "the compared folder" : string.Join(" or ", parents);
        if (rule.StartsWith('\\')) return $"only this {what}, right inside {from}";
        if (rule.Contains('\\')) return wild ? $"only paths like this, from {from}" : $"only this {what}, at this path from {from}";
        var any = wild ? $"every {what} matching that" : $"every {what} with that name";
        return parents.Count == 0 ? any : $"{any}, within {from}";
    }

    /// <summary>A table row: striped, highlighted under the mouse; yours end with ✕, built-in ones with 🔒.</summary>
    Control IgnoreRow(int? index, string type, string rule, string matches, bool header = false, bool muted = false, bool? userFile = null)
    {
        var g = header ? RuleCols.Header(32) : RuleCols.Row(32);
        bool editing = userFile is bool uf && _editingIgnore is { } ed && ed.File == uf && ed.Rule == rule;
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
        if (userFile is bool f1 && !editing)
        {
            c1.Background = Avalonia.Media.Brushes.Transparent; // the whole cell takes the double-click
            c1.DoubleTapped += (_, _) => StartEditIgnore(f1, rule);
        }
        var withinText = header ? "Within" : userFile is bool uw ? IgnoreSets.UseOf(_t, rule, uw).Within : "";
        var cW = Cell(withinText.Length > 0 || header ? withinText : "(anywhere)", 2, header ? extra : withinText.Length > 0 ? extra.Append("mono").ToArray() : new[] { "muted", "small" });
        var c2 = Cell(matches, 3, header ? extra : extra.Append("small").ToArray());
        var sideText = header ? "Find side (Custom)" : userFile != null ? "" : type.Length > 0 ? "A + B" : "";
        var cS = Cell(sideText, 6, header ? extra : new[] { "muted" });
        ToolTip.SetTip(cS, header ? "Which side Find copies (Custom) leaves it out of (A = the PC folder, B = the target). — = not ticked for Find copies (Custom). Folder pairs choose their own. Compare always uses both." : sideText);
        if (header) { cS.TextWrapping = Avalonia.Media.TextWrapping.Wrap; cS.TextTrimming = Avalonia.Media.TextTrimming.None; }
        if (header)
        {
            cS.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            var c3 = Cell("Compare (Download path)", 4, extra);
            var c4 = Cell("Find copies (Custom)", 5, extra);
            var c5 = Cell("Check duplicates", 7, extra);
            foreach (var h in new[] { c3, c4, c5 }) { h.TextWrapping = Avalonia.Media.TextWrapping.Wrap; h.TextTrimming = Avalonia.Media.TextTrimming.None; h.Margin = new Avalonia.Thickness(10, 4, 6, 4); }
            foreach (var c in new[] { c0, c1, cW, c2, c3, c4, c5 }) c.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        }
        else if (userFile is bool uf2)
        {
            // where this rule is used
            var use = IgnoreSets.UseOf(_t, rule, uf2);
            CheckBox Tick(bool on, int col, string tag, string tip, Action<bool> set)
            {
                var b = new CheckBox { IsChecked = on, Tag = tag, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, MinWidth = 0, Padding = new Avalonia.Thickness(0) };
                ToolTip.SetTip(b, tip);
                b.Click += (_, _) => set(b.IsChecked == true);
                Grid.SetColumn(b, col);
                g.Children.Add(b);
                return b;
            }
            Tick(use.Compare, 4, "use-compare:" + rule, "Use when comparing the download path (and in the Restore tree and Search whole backup). Folder pairs have their own ticks.", on => { IgnoreSets.SetUse(_t, rule, uf2, compare: on); IgnoreUseChanged(true, on); });
            ComboBox? sideBox = null;
            var findTick = Tick(use.Find, 5, "use-find:" + rule, "Use in Find copies with Custom (Path A / Path B typed in); ticking it starts on side A. Folder pairs have their own ticks.", on =>
            {
                IgnoreSets.SetUse(_t, rule, uf2, find: on, findSide: "A");
                if (sideBox != null) { var keep = sideBox; sideBox = null; keep.SelectedIndex = on ? 1 : 0; sideBox = keep; }
                IgnoreUseChanged(false, false);
            });
            sideBox = SideCombo(use.Find, use.FindSide, "IgnSide:" + rule, side =>
            {
                if (sideBox == null) return; // set from the tick
                IgnoreSets.SetUse(_t, rule, uf2, find: side != null, findSide: side ?? "A");
                findTick.IsChecked = side != null;
                IgnoreUseChanged(false, false);
            });
            Grid.SetColumn(sideBox, 6);
            g.Children.Add(sideBox);
            Tick(use.Dupes, 7, "use-dupes:" + rule, "Use in Check duplicates.", on => { IgnoreSets.SetUse(_t, rule, uf2, dupes: on); IgnoreUseChanged(false, false); });
        }
        else if (muted && type.Length > 0)
        {
            foreach (var col in new[] { 4, 5, 7 })
            {
                var b = new CheckBox { IsChecked = true, IsEnabled = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, MinWidth = 0, Padding = new Avalonia.Thickness(0) };
                ToolTip.SetTip(b, "Built in: always used");
                Grid.SetColumn(b, col);
                g.Children.Add(b);
            }
        }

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

        if (userFile is bool file && editing)
        {
            // the rule cell becomes a text box: Enter or ✓ saves, Esc or ↶ cancels
            c1.IsVisible = false;
            var box = new TextBox { Text = _editText, Name = "IgnEditBox", Margin = new Avalonia.Thickness(4, 3), MinHeight = 26,
                                    VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
            box.Classes.Add("mono");
            _editBox = box;
            box.TextChanged += (_, _) => _editText = box.Text ?? "";
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; SaveEditIgnore(); }
                else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; CancelEditIgnore(); }
            };
            Grid.SetColumn(box, 1);
            g.Children.Add(box);
            cW.IsVisible = false;
            var wbox = new TextBox { Text = _editWithin, Name = "IgnEditWithin", Margin = new Avalonia.Thickness(4, 3), MinHeight = 26, Watermark = "(anywhere)",
                                     VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
            ToolTip.SetTip(wbox, WithinTip);
            wbox.Classes.Add("mono");
            _editWithinBox = wbox;
            wbox.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; SaveEditIgnore(); }
                else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; CancelEditIgnore(); }
            };
            Grid.SetColumn(wbox, 2);
            g.Children.Add(wbox);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
            var save = Ui.Button("✓", "plain small", (_, _) => SaveEditIgnore());
            save.Tag = "ignore-save";
            ToolTip.SetTip(save, "Save (Enter)");
            var cancel = Ui.Button("↶", "plain small", (_, _) => CancelEditIgnore());
            cancel.Tag = "ignore-cancel";
            ToolTip.SetTip(cancel, "Cancel (Esc)");
            var acts = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2,
                                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                                        Children = { save, cancel } };
            Grid.SetColumn(acts, 8);
            g.Children.Add(acts);
            if (_editError != null)
            {
                var err = Ui.Err(_editError);
                err.Margin = new Avalonia.Thickness(4, 0, 4, 6);
                err.Name = "IgnEditErr";
                g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(err, 1);
                Grid.SetColumn(err, 1);
                Grid.SetColumnSpan(err, 8);
                g.Children.Add(err);
            }
        }
        else if (userFile is bool file2)
        {
            var edit = Ui.Button("✎", "plain small", (_, _) => StartEditIgnore(file2, rule));
            edit.Tag = "ignore-edit:" + rule;
            ToolTip.SetTip(edit, $"Edit {rule} (or double-click it)");
            var rm = Ui.Button("✕", "plain small danger", async (_, _) => await RemoveIgnore(rule, file2));
            rm.Tag = "ignore-remove:" + rule;
            ToolTip.SetTip(rm, $"Stop ignoring {rule}");
            var acts = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2,
                                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                                        Children = { edit, rm } };
            Grid.SetColumn(acts, 8);
            g.Children.Add(acts);
        }
        else if (muted && type.Length > 0)
        {
            var lockIcon = Ui.Text("🔒", "muted", "small");
            lockIcon.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            lockIcon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            ToolTip.SetTip(lockIcon, "Built in: always ignored, can't be removed");
            Grid.SetColumn(lockIcon, 8);
            g.Children.Add(lockIcon);
        }
        return row;
    }

    void StartEditIgnore(bool file, string rule)
    {
        if (_busy) return;
        _editingIgnore = (file, rule);
        _editText = rule;
        _editWithin = IgnoreSets.UseOf(_t, rule, file).Within;
        _editError = null;
        LoadIgnores();
    }

    void CancelEditIgnore()
    {
        _editingIgnore = null;
        _editError = null;
        _editBox = null;
        _editWithinBox = null;
        LoadIgnores();
    }

    /// <summary>Saves the edited rule in its place, with the same checks as Add. The comparison is cleared (the new rule
    /// may bring back files the old one left out) and the restore tree reloads.</summary>
    void SaveEditIgnore()
    {
        if (_editingIgnore is not { } ed || _busy) return;
        if (_editBox != null) _editText = _editBox.Text ?? "";
        if (_editWithinBox != null) _editWithin = _editWithinBox.Text ?? "";
        var err = CheckRule(_editText, ed.File, editing: ed.Rule, out var rule, out var from) ?? IgnoreRules.ValidateWithin(_editWithin);
        if (err != null) { _editError = err; LoadIgnores(); return; }
        var newWithin = IgnoreRules.CleanWithin(_editWithin);
        bool withinChanged = newWithin != IgnoreSets.UseOf(_t, ed.Rule, ed.File).Within;
        _editingIgnore = null;
        _editError = null;
        _editBox = null;
        _editWithinBox = null;
        if (rule == ed.Rule && !withinChanged) { LoadIgnores(); return; } // unchanged
        var list = ed.File ? _t.IgnoredFiles : _t.IgnoredFolders;
        int at = list.IndexOf(ed.Rule);
        if (at < 0) list.Add(rule); else list[at] = rule;
        IgnoreSets.MoveUse(_t, ed.Rule, rule, ed.File);
        IgnoreSets.SetUse(_t, rule, ed.File, within: newWithin);
        Store.SaveTargets();
        LoadIgnores();
        IgnoreChanged();
        Win.ShowToast((rule == ed.Rule ? $"Changed {rule}: within {(newWithin.Length > 0 ? newWithin : "anywhere")}" : $"Changed {ed.Rule} → {rule}") + (from != null ? $" (counted from {from})" : ""));
    }

    async Task RemoveIgnore(string rule, bool file)
    {
        var pairs = IgnoreSets.PairsLinking(_t, false, IgnoreSets.RuleKey(rule, file));
        bool ok = await Dialogs.Confirm(Win, "Stop ignoring?", $"{(file ? "The file" : "The folder")} rule \"{rule}\" is removed: it will be included in comparisons again."
            + (pairs.Count > 0 ? $"\n\nIt's used by {Ui.N(pairs.Count, "folder pair", "folder pairs")}, which stop using it: {string.Join(", ", pairs.Select(x => x.Name))}." : ""), okText: "Remove rule");
        if (!ok) return;
        (file ? _t.IgnoredFiles : _t.IgnoredFolders).Remove(rule);
        IgnoreSets.MoveUse(_t, rule, null, file);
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

    /// <summary>Checks a folder or file rule as typed (for Add and for editing). For files a full path becomes the
    /// path from its compared folder. Returns an error, or null with the rule to store.</summary>
    string? CheckRule(string raw, bool file, string? editing, out string rule, out string? from)
    {
        string? err = null;
        from = null;
        var typed = raw.Trim().Trim('"');
        if (file && typed.Length > 2 && Path.IsPathFullyQualified(typed))
        {
            (var r, from) = RelFromFullPath(typed);
            rule = r ?? "";
            if (r == null) err = "That file isn't inside the download path, a folder pair's folder or the target, so there's no compared folder to count from. Use its name instead.";
        }
        else
        {
            rule = IgnoreRules.Clean(typed);
            err = IgnoreRules.Validate(rule);
            if (err != null && file) err = err.Replace("folder", "file");
        }
        var list = file ? _t.IgnoredFiles : _t.IgnoredFolders;
        var r2 = rule;
        if (err == null && list.Any(x => PathUtil.Cmp.Equals(x, r2) && (editing == null || !PathUtil.Cmp.Equals(x, editing)))) err = "That's already in the list.";
        if (err == null && (file ? IgnoreRules.DefaultFiles : IgnoreRules.DefaultFolders).Contains(rule, PathUtil.Cmp)) err = "That's already ignored (built in).";
        return err;
    }

    void AddIgnore(string raw)
    {
        var err = CheckRule(raw, file: false, editing: null, out var rule, out _) ?? IgnoreRules.ValidateWithin(IgnoreWithinBox.Text);
        IgnoreErr.IsVisible = err != null;
        IgnoreErrText.Text = err ?? "";
        if (err != null) return;
        _t.IgnoredFolders.Add(rule);
        IgnoreSets.SetUse(_t, rule, false, within: IgnoreWithinBox.Text ?? "");
        Store.SaveTargets();
        IgnoreBox.Text = "";
        IgnoreWithinBox.Text = "";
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
        var err = CheckRule(raw, file: true, editing: null, out var rule, out var from) ?? IgnoreRules.ValidateWithin(IgnoreFileWithinBox.Text);
        IgnoreFileErr.IsVisible = err != null;
        IgnoreFileErrText.Text = err ?? "";
        if (err != null) return;
        var within = IgnoreFileWithinBox.Text ?? "";
        IgnoreSets.SetUse(_t, rule, true, within: within); // before it's applied
        AddFileRules(new[] { rule });
        IgnoreFileBox.Text = "";
        IgnoreFileWithinBox.Text = "";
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
            only = new RadioButton { GroupName = "fmatch", IsChecked = true, Content = Ui.Label($"This file only:  {rel}   (from {from})") };
            d.Body.Children.Add(only);
        }
        else d.Body.Children.Add(Ui.Warn("This file isn't inside the download path, a folder pair's folder or the target, so only its name can be used."));
        var any = new RadioButton { GroupName = "fmatch", IsChecked = rel == null, Content = Ui.Label($"Every file named  {name}") };
        d.Body.Children.Add(any);
        string? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Ignore", "accent", () => { result = only?.IsChecked == true ? rel : name; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }
}
