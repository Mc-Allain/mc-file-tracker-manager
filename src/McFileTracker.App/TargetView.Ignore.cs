using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Right-click › add to ignored folders, from the Compare and Find copies results.</summary>
public partial class TargetView
{
    /// <summary>One folder offered in the dialog: the row it came from, the folder levels on its path (top first),
    /// and whose list it goes to (Find copies: the folder pair).</summary>
    sealed record IgnoreChoice(string Label, List<string> Levels, bool Checked, string Key = "");

    /// <summary>"a\b\c" → a, a\b, a\b\c.</summary>
    static List<string> Levels(string relFolder)
    {
        var parts = PathUtil.CleanRel(relFolder).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return Enumerable.Range(1, parts.Length).Select(i => string.Join('\\', parts, 0, i)).ToList();
    }

    /// <summary>What the right-click ignore dialog chose: the (key, rule) pairs, whether it's saved in Settings, and (Find
    /// copies) the side: "A", "B" or "AB".</summary>
    sealed record IgnorePick(List<(string Key, string Rule)> Picks, bool Permanent, string Side);

    /// <summary>Asks which folder level of each row to ignore (or, for files, which files), and where it goes: this
    /// result only (temporary) or Settings (permanent); with <paramref name="side"/> (Find copies) also A, B or both.
    /// Null when cancelled.</summary>
    async Task<IgnorePick?> AskIgnoreFolders(string title, string intro, List<IgnoreChoice> choices, bool matchChoice, bool files = false,
        string? side = null, string? tempText = null, string? permText = null)
    {
        var d = new DialogWindow(title, 640);
        d.Body.Children.Add(Ui.Text(intro, "muted"));
        var picks = new List<(IgnoreChoice C, CheckBox? On, ComboBox? Level)>();
        var list = new StackPanel { Spacing = 8 };
        foreach (var c in choices)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            CheckBox? on = null;
            Control label = Ui.Text(c.Label, "mono");
            ((TextBlock)label).TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            if (choices.Count > 1)
            {
                on = new CheckBox { IsChecked = c.Checked, Content = label };
                label = on;
            }
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            ComboBox? level = null;
            if (!files)
            {
                level = new ComboBox { ItemsSource = c.Levels, SelectedIndex = c.Levels.Count - 1, MinWidth = 220, MaxWidth = 340 };
                ToolTip.SetTip(level, "Which folder on this path to ignore");
                Grid.SetColumn(level, 1);
                row.Children.Add(level);
            }
            list.Children.Add(row);
            picks.Add((c, on, level));
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 320, Content = list });

        RadioButton? byName = null;
        if (matchChoice)
        {
            d.Body.Children.Add(Ui.Text("How it matches", "h"));
            var byPath = new RadioButton { GroupName = "ignmatch", IsChecked = true, Name = "IgnByPath",
                Content = files ? "This file only (its path from the compared folder)" : "This path only (from the compared folder)" };
            byName = new RadioButton { GroupName = "ignmatch", Name = "IgnByName",
                Content = files ? "This name everywhere (every file with that name)" : "This name everywhere (every folder with that name)" };
            d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { byPath, byName } });
        }

        d.Body.Children.Add(Ui.Text("Where it goes", "h"));
        var temp = new RadioButton { GroupName = "ignwhere", IsChecked = true, Name = "IgnTemporary", Content = Ui.Label("Ignore in this result only (temporary)") };
        var perm = new RadioButton { GroupName = "ignwhere", Name = "IgnPermanent", Content = Ui.Label("Save in Settings (permanent)") };
        var whereText = Ui.Text(tempText ?? "", "muted", "small");
        whereText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        void ShowWhere() => whereText.Text = perm.IsChecked == true ? permText ?? "" : tempText ?? "";
        temp.IsCheckedChanged += (_, _) => ShowWhere();
        perm.IsCheckedChanged += (_, _) => ShowWhere();
        d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { temp, perm, whereText } });
        RadioButton? sA = null, sB = null, sAB = null;
        if (side != null)
        {
            sA = new RadioButton { GroupName = "ignpickside", Name = "IgnPickA", IsChecked = side == "A", Content = Ui.Label("A only (PC side)") };
            sB = new RadioButton { GroupName = "ignpickside", Name = "IgnPickB", IsChecked = side == "B", Content = Ui.Label("B only (target side)") };
            sAB = new RadioButton { GroupName = "ignpickside", Name = "IgnPickBoth", IsChecked = side == "AB", Content = Ui.Label("Both (A + B)") };
            var label = Ui.Text("Side:", "muted");
            label.VerticalAlignment = VerticalAlignment.Center;
            d.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { label, sA, sB, sAB } });
        }

        IgnorePick? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Ignore", "accent", () =>
        {
            var list = new List<(string, string)>();
            result = new IgnorePick(list, perm.IsChecked == true, sAB?.IsChecked == true ? "AB" : sB?.IsChecked == true ? "B" : "A");
            foreach (var (c, on, level) in picks)
            {
                if (on != null && on.IsChecked != true) continue;
                var folder = level == null ? c.Levels[^1] : level.SelectedItem as string;
                if (folder == null) continue;
                var rule = byName?.IsChecked == true ? PathUtil.NameOf(folder) : IgnoreRules.PathRule(folder);
                if (!list.Any(r => r.Item1 == c.Key && PathUtil.Cmp.Equals(r.Item2, rule))) list.Add((c.Key, rule));
            }
            d.Close();
        }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }

    // ---------- Compare: right-click › add to ignored folders / files ----------

    const string CmpTempText = "Left out of this comparison on both sides (the folder pair it's in, or the download path), until the app closes. It's listed under Ignored folders and files… above the results.";
    const string CmpPermText = "Added to Settings › Ignored folders and files, and used for this comparison: for the download path its Compare (Download path) tick is on, for a folder pair it's also linked to that pair (Compare). Left out of comparing, backing up and restoring.";

    async void CtxIgnore(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
        {
            var folder = r.Item.IsFolder ? r.Item.RelPath : PathUtil.ParentRel(r.Item.RelPath);
            var key = CmpKey(r.Result.Session.RecordId);
            if (folder.Length == 0 || choices.Any(c => c.Key == key && PathUtil.Cmp.Equals(c.Levels[^1], folder))) continue;
            choices.Add(new IgnoreChoice((_results.Count > 1 ? r.RecordName + ": " : "") + r.Item.RelPath, Levels(folder), true, key));
        }
        if (choices.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "Files right in the compared folder have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnoreFolders("Add to ignored folders", "Left out on both sides. Nothing is deleted.",
            choices, matchChoice: true, tempText: CmpTempText, permText: CmpPermText);
        if (picked == null || picked.Picks.Count == 0) return;
        CompareAddIgnores(picked, files: false);
    }

    async void CtxIgnoreFile(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().Where(r => !r.Item.IsFolder).ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
        {
            var key = CmpKey(r.Result.Session.RecordId);
            if (!choices.Any(c => c.Key == key && PathUtil.Cmp.Equals(c.Levels[0], r.Item.RelPath)))
                choices.Add(new IgnoreChoice((_results.Count > 1 ? r.RecordName + ": " : "") + r.Item.RelPath, new List<string> { r.Item.RelPath }, true, key));
        }
        if (choices.Count == 0)
        {
            Win.ShowToast(ResultsGrid.SelectedItems.Count == 0 ? "Select a file first." : "Select a file row (for a folder, use Add to ignored folders).", error: true);
            return;
        }
        var picked = await AskIgnoreFolders("Add to ignored files", "Left out on both sides. Nothing is deleted.",
            choices, matchChoice: true, files: true, tempText: CmpTempText, permText: CmpPermText);
        if (picked == null || picked.Picks.Count == 0) return;
        CompareAddIgnores(picked, files: true);
    }

    /// <summary>The record id behind a Compare session key ("…:cmp:download" → null).</summary>
    string? CmpRecordOf(string key)
    {
        var id = key[(key.LastIndexOf(':') + 1)..];
        return id == "download" ? null : id;
    }

    /// <summary>Adds the right-click picks to this source's session list (temporary) or to Settings (permanent: the
    /// download path's tick, or a link to the folder pair), then filters the comparison at once.</summary>
    void CompareAddIgnores(IgnorePick picked, bool files)
    {
        int before = _rows.Sum(r => r.Item.FileCount);
        var added = new List<string>();
        var already = new List<string>();
        foreach (var (key, rule) in picked.Picks)
        {
            if (!picked.Permanent)
            {
                var c = CmpIgnoresFor(key);
                var spec = new IgnoreSpec(rule, files);
                if (c.Typed.Contains(spec)) { already.Add(rule); continue; }
                c.Typed.Add(spec);
                added.Add(rule);
                continue;
            }
            var list = files ? _t.IgnoredFiles : _t.IgnoredFolders;
            bool isNew = !list.Contains(rule, PathUtil.Cmp);
            var stored = isNew ? rule : list.First(x => PathUtil.Cmp.Equals(x, rule));
            if (isNew) list.Add(rule);
            var rk = files ? IgnoreSets.FileKey(stored) : IgnoreSets.FolderKey(stored);
            var recId = CmpRecordOf(key);
            var rec = recId == null ? null : _t.Records.FirstOrDefault(x => x.Id == recId);
            bool used;
            if (rec == null)
            {
                used = !isNew && IgnoreSets.UseOf(_t, stored, files).Compare;
                if (!used) IgnoreSets.SetUse(_t, stored, files, compare: true);
            }
            else
            {
                var link = IgnoreSets.LinkOf(rec, false, rk);
                used = link?.Compare == true;
                if (!used) IgnoreSets.SetLink(rec, false, rk, compare: true, find: link?.Find ?? false);
            }
            (isNew ? added : already).Add(isNew ? rule : used ? rule + " (already in Settings)" : rule + " (already in Settings: now used here)");
        }
        if (picked.Permanent) { Store.SaveTargets(); LoadIgnores(); }
        ShowCmpIgnoreBox();
        if (added.Count == 0 && already.All(a => !a.EndsWith("now used here)"))) { Win.ShowToast("Already ignored."); return; }
        ApplyAddedIgnores();
        int hidden = before - _rows.Sum(r => r.Item.FileCount);
        Win.ShowToast((picked.Permanent ? "Saved in Settings: " : "Ignoring in this result: ") + string.Join(", ", added.Concat(already.Where(a => a.EndsWith("now used here)"))))
            + (hidden > 0 ? $" · {Ui.N(hidden, "file", "files")} left out" : ""));
    }

    /// <summary>After adding ignore rules: the comparison is filtered again (no new scan) and the restore tree reloads.
    /// Ticks are kept.</summary>
    void ApplyAddedIgnores()
    {
        if (Tree.ItemsSource != null) LoadTree();
        if (_results.Count == 0) return;
        var ticks = new Dictionary<(int, string), bool?>();
        foreach (var leaf in _rows.SelectMany(r => r.Leaves))
            ticks[(_results.IndexOf(leaf.Result), leaf.Item.RelPath.ToLowerInvariant())] = leaf.IsChecked;
        for (int i = 0; i < _results.Count; i++)
        {
            var s = _results[i].Session;
            var rules = RulesFor(s);
            _results[i] = Comparer.Reapply(_results[i], rules.WithRoot(s.SourceRoot), rules.WithRoot(s.TargetCompareRoot));
        }
        _rows.Clear();
        for (int i = 0; i < _results.Count; i++)
        {
            var r = _results[i];
            foreach (var item in r.Items)
            {
                var row = new ResultRow(item, r, null, r.Session.Name, VideoLimitBytes, QueueTotals);
                foreach (var leaf in row.Leaves)
                    if (ticks.TryGetValue((i, leaf.Item.RelPath.ToLowerInvariant()), out var v)) leaf.IsChecked = v ?? false;
                _rows.Add(row);
            }
        }
        ShowCompareInfo();
        RebuildView();
        UpdateButtons();
    }

    /// <summary>A full path → the "this file only" rule, counted from the deepest compared folder it's in (download path,
    /// a folder pair's PC or target folder, or the target). (null, null) when it's in none of them.</summary>
    (string? Rule, string? From) RelFromFullPath(string full)
    {
        var bases = new List<(string Dir, string Name)>();
        if (!string.IsNullOrEmpty(_t.DownloadPath)) bases.Add((_t.DownloadPath, "the download path"));
        foreach (var r in _t.Records)
        {
            if (!string.IsNullOrEmpty(r.PcFolder)) bases.Add((r.PcFolder, $"folder pair \"{r.Name}\" on the PC"));
            if (_root != null) bases.Add((r.TargetSubPath.Length == 0 ? _root : Path.Combine(_root, r.TargetSubPath), $"folder pair \"{r.Name}\" in the target"));
        }
        if (_root != null) bases.Add((_root, "the target"));
        var f = PathUtil.Normalize(full);
        var hit = bases.Where(b => PathUtil.IsSameOrInside(f, b.Dir) && !PathUtil.Cmp.Equals(f, PathUtil.Normalize(b.Dir)))
            .OrderByDescending(b => PathUtil.Normalize(b.Dir).Length).FirstOrDefault();
        if (hit.Dir == null) return (null, null);
        return (IgnoreRules.PathRule(Path.GetRelativePath(PathUtil.Normalize(hit.Dir), f)), hit.Name);
    }

    // ---------- Find copies: this session's Ignore in A / Ignore in B ----------

    void FindCtxIgnoreA(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: true);
    void FindCtxIgnoreB(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: false);
    void FindCtxIgnoreFileA(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: true);
    void FindCtxIgnoreFileB(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: false);

    string FindWhoText => _findGrouped ? "each row's folder pair" : FindSource.Kind == "custom" ? "Custom" : "this folder pair";

    async Task FindIgnoreFile(bool sideA)
    {
        if (_busy) return;
        var rows = FindGrid.SelectedItems.OfType<FindRow>().ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
        {
            var who = _findGrouped ? r.PairName + ": " : "";
            var paths = sideA ? new List<string> { r.Item.Query.RelPath } : r.Item.Locations;
            bool first = true;
            foreach (var path in paths)
            {
                if (!choices.Any(c => c.Key == r.IgnoreKey && PathUtil.Cmp.Equals(c.Levels[0], path)))
                    choices.Add(new IgnoreChoice(who + path, new List<string> { path }, first, r.IgnoreKey));
                first = false;
            }
        }
        if (choices.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "No copy was found for the selected rows.", error: true);
            return;
        }
        var picked = await AskIgnoreFolders(sideA ? "Ignore files in A" : "Ignore files in B", "Left out of the search on the side chosen below. Nothing is deleted.",
            choices, matchChoice: true, files: true, side: sideA ? "A" : "B", tempText: FindTempText, permText: FindPermText);
        if (picked == null || picked.Picks.Count == 0) return;
        await FindAddIgnores(picked, files: true);
    }

    string FindTempText => $"Left out of the searches with {FindWhoText}, until the app closes. It's listed under Ignored folders and files….";
    string FindPermText => "Added to Settings › Ignored folders and files and used for this search on the side below: for Custom its Find copies (Custom) tick and side, for a folder pair that pair's own link and side (Settings' Find copies (Custom) stays off). Its Compare (Download path) tick is off.";

    async Task FindIgnore(bool sideA)
    {
        if (_busy) return;
        var rows = FindGrid.SelectedItems.OfType<FindRow>().ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
        {
            var who = _findGrouped ? r.PairName + ": " : "";
            if (sideA)
            {
                var folder = PathUtil.ParentRel(r.Item.Query.RelPath);
                if (folder.Length > 0 && !choices.Any(c => c.Key == r.IgnoreKey && PathUtil.Cmp.Equals(c.Levels[^1], folder)))
                    choices.Add(new IgnoreChoice(who + r.Item.Query.RelPath, Levels(folder), true, r.IgnoreKey));
            }
            else
            {
                bool first = true;
                foreach (var loc in r.Item.Locations)
                {
                    var folder = PathUtil.ParentRel(loc);
                    if (folder.Length > 0 && !choices.Any(c => c.Key == r.IgnoreKey && PathUtil.Cmp.Equals(c.Levels[^1], folder)))
                        choices.Add(new IgnoreChoice(who + loc, Levels(folder), first, r.IgnoreKey));
                    first = false;
                }
            }
        }
        if (choices.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first."
                : sideA ? "Files right in Path A have no folder to ignore."
                : rows.All(r => r.Item.Locations.Count == 0) ? "No copy was found for the selected rows." : "Copies right in Path B have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnoreFolders(sideA ? "Ignore in A" : "Ignore in B", "Left out of the search on the side chosen below. Nothing is deleted.",
            choices, matchChoice: false, side: sideA ? "A" : "B", tempText: FindTempText, permText: FindPermText);
        if (picked == null || picked.Picks.Count == 0) return;
        await FindAddIgnores(picked, files: false);
    }

    /// <summary>Adds the right-click picks to this session's lists (temporary) or to Settings with the chosen Find side
    /// (permanent: Custom's Find copies (Custom) tick, or a link to the folder pair), then updates the results.</summary>
    async Task FindAddIgnores(IgnorePick picked, bool files)
    {
        bool a = picked.Side != "B", b = picked.Side != "A";
        var names = new List<string>();
        foreach (var (key, rule) in picked.Picks)
        {
            if (!picked.Permanent)
            {
                foreach (var side in new[] { true, false })
                {
                    if (side ? !a : !b) continue;
                    var cur = IgnoreList(key, side, files);
                    if (!cur.Contains(rule, PathUtil.Cmp)) { cur.Add(rule); SetIgnoreList(key, side, cur, files); }
                }
                names.Add(rule);
                continue;
            }
            var list = files ? _t.IgnoredFiles : _t.IgnoredFolders;
            bool isNew = !list.Contains(rule, PathUtil.Cmp);
            var stored = isNew ? rule : list.First(x => PathUtil.Cmp.Equals(x, rule));
            var rk = files ? IgnoreSets.FileKey(stored) : IgnoreSets.FolderKey(stored);
            var recId = _findKeyRecord.TryGetValue(key, out var rid) ? rid : null;
            var rec = recId == null ? null : _t.Records.FirstOrDefault(x => x.Id == recId);
            // already used there on another side: the side widens to cover this one too
            string Widen(bool wasOn, string old) => !wasOn ? picked.Side
                : (IgnoreSets.OnSide(old, true) || a) && (IgnoreSets.OnSide(old, false) || b) ? "AB" : IgnoreSets.CleanSide(old);
            if (isNew)
            {
                list.Add(rule);
                IgnoreSets.SetUse(_t, stored, files, compare: false, find: rec == null, findSide: rec == null ? picked.Side : "A");
            }
            else if (rec == null)
            {
                var use = IgnoreSets.UseOf(_t, stored, files);
                IgnoreSets.SetUse(_t, stored, files, find: true, findSide: Widen(use.Find, use.FindSide));
            }
            if (rec != null)
            {
                // a folder pair: its own link and side; Settings' Custom tick and side stay as they are
                var link = IgnoreSets.LinkOf(rec, false, rk);
                IgnoreSets.SetLink(rec, false, rk, compare: link?.Compare ?? false, find: true, findSide: Widen(link?.Find == true, link?.FindSide ?? "A"));
            }
            names.Add(isNew ? rule : rule + " (already in Settings: now used here)");
        }
        if (picked.Permanent) { Store.SaveTargets(); LoadIgnores(); }
        ShowIgnoreBoxes(FindSource);
        Win.ShowToast((picked.Permanent ? "Saved in Settings: " : "Ignoring in this search: ") + string.Join(", ", names.Distinct())
            + $" ({(a && b ? "A + B" : a ? "A" : "B")})");
        await AfterFindIgnoreChange(new IgnoreChange(a, b, false), picked.Picks.Select(p => p.Key));
    }
}
