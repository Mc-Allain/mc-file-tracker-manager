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

    /// <summary>Asks which folder level of each row to ignore (or, for files, which files). Returns (key, rule) pairs,
    /// or null when cancelled.</summary>
    async Task<List<(string Key, string Rule)>?> AskIgnoreFolders(string title, string intro, List<IgnoreChoice> choices, bool matchChoice, bool files = false)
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

        List<(string, string)>? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Ignore", "accent", () =>
        {
            result = new();
            foreach (var (c, on, level) in picks)
            {
                if (on != null && on.IsChecked != true) continue;
                var folder = level == null ? c.Levels[^1] : level.SelectedItem as string;
                if (folder == null) continue;
                var rule = byName?.IsChecked == true ? PathUtil.NameOf(folder) : IgnoreRules.PathRule(folder);
                if (!result.Any(r => r.Item1 == c.Key && PathUtil.Cmp.Equals(r.Item2, rule))) result.Add((c.Key, rule));
            }
            d.Close();
        }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }

    // ---------- Compare: the target's own Ignored folders ----------

    async void CtxIgnore(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
        {
            var folder = r.Item.IsFolder ? r.Item.RelPath : PathUtil.ParentRel(r.Item.RelPath);
            if (folder.Length == 0 || choices.Any(c => PathUtil.Cmp.Equals(c.Levels[^1], folder))) continue;
            choices.Add(new IgnoreChoice((_results.Count > 1 ? r.RecordName + ": " : "") + r.Item.RelPath, Levels(folder), true));
        }
        if (choices.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "Files right in the compared folder have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnoreFolders("Add to ignored folders",
            "Left out on both sides when comparing, backing up and restoring with this target (Settings › Ignored folders). Nothing is deleted.",
            choices, matchChoice: true);
        if (picked == null || picked.Count == 0) return;
        var added = picked.Select(p => p.Rule).Where(r => !_t.IgnoredFolders.Contains(r, PathUtil.Cmp)).ToList();
        if (added.Count == 0) { Win.ShowToast("Already ignored."); return; }
        _t.IgnoredFolders.AddRange(added);
        Store.SaveTargets();
        LoadIgnores();
        int before = _rows.Sum(r => r.Item.FileCount);
        ApplyAddedIgnores();
        int hidden = before - _rows.Sum(r => r.Item.FileCount);
        Win.ShowToast($"Ignoring {string.Join(", ", added)}" + (hidden > 0 ? $" · {Ui.N(hidden, "file", "files")} left out" : ""));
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

    // ---------- Compare: the target's own Ignored files ----------

    async void CtxIgnoreFile(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().Where(r => !r.Item.IsFolder).ToList();
        var choices = new List<IgnoreChoice>();
        foreach (var r in rows)
            if (!choices.Any(c => PathUtil.Cmp.Equals(c.Levels[0], r.Item.RelPath)))
                choices.Add(new IgnoreChoice((_results.Count > 1 ? r.RecordName + ": " : "") + r.Item.RelPath, new List<string> { r.Item.RelPath }, true));
        if (choices.Count == 0)
        {
            Win.ShowToast(ResultsGrid.SelectedItems.Count == 0 ? "Select a file first." : "Select a file row (for a folder, use Add to ignored folders).", error: true);
            return;
        }
        var picked = await AskIgnoreFolders("Add to ignored files",
            "Left out on both sides when comparing, backing up and restoring with this target (Settings › Ignored folders and files). Nothing is deleted.",
            choices, matchChoice: true, files: true);
        if (picked == null || picked.Count == 0) return;
        int before = _rows.Sum(r => r.Item.FileCount);
        var added = AddFileRules(picked.Select(p => p.Rule));
        if (added.Count == 0) { Win.ShowToast("Already ignored."); return; }
        int hidden = before - _rows.Sum(r => r.Item.FileCount);
        Win.ShowToast($"Ignoring {string.Join(", ", added)}" + (hidden > 0 ? $" · {Ui.N(hidden, "file", "files")} left out" : ""));
    }

    // ---------- Find copies: this session's Ignore in A / Ignore in B ----------

    void FindCtxIgnoreA(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: true);
    void FindCtxIgnoreB(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: false);
    void FindCtxIgnoreFileA(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: true);
    void FindCtxIgnoreFileB(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: false);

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
        var picked = await AskIgnoreFolders(sideA ? "Ignore files in A" : "Ignore files in B",
            (sideA ? "Left out of Path A" : "Left out of Path B")
            + " in the next searches with " + (_findGrouped ? "each row's folder pair" : FindSource.Kind == "custom" ? "Custom" : "this folder pair")
            + ". Only until the app is closed; the target's ignored files don't change.",
            choices, matchChoice: true, files: true);
        if (picked == null || picked.Count == 0) return;
        foreach (var (key, rule) in picked)
        {
            var cur = IgnoreList(key, sideA, files: true);
            if (!cur.Contains(rule, PathUtil.Cmp)) { cur.Add(rule); SetIgnoreList(key, sideA, cur, files: true); }
        }
        ShowIgnoreBoxes(FindSource);
        var names = string.Join(", ", picked.Select(p => p.Rule).Distinct());
        if (sideA)
        {
            int before = _findRows.Count;
            _findRows = _findRows.Where(r =>
            {
                var mine = picked.Where(p => p.Key == r.IgnoreKey).Select(p => p.Rule).ToList();
                return mine.Count == 0 || !new IgnoreRules(null, mine).IsUnderIgnored(r.Item.Query.RelPath, false);
            }).ToList();
            RebuildFind();
            Win.ShowToast($"Ignoring files in A: {names} · {Ui.N(before - _findRows.Count, "file", "files")} left out");
        }
        else Win.ShowToast($"Ignoring files in B: {names}. Search again to update the results (those copies no longer count).");
    }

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
        var picked = await AskIgnoreFolders(sideA ? "Ignore in A" : "Ignore in B",
            (sideA ? "Left out of Path A" : "Left out of Path B")
            + " in the next searches with " + (_findGrouped ? "each row's folder pair" : FindSource.Kind == "custom" ? "Custom" : "this folder pair")
            + ". Only until the app is closed; the target's Ignored folders don't change.",
            choices, matchChoice: false);
        if (picked == null || picked.Count == 0) return;

        foreach (var (key, rule) in picked)
        {
            var cur = GetIgnores(key);
            var text = sideA ? cur.A : cur.B;
            var have = ParseIgnores(text, out _) ?? new List<string>();
            if (have.Contains(rule, PathUtil.Cmp)) continue;
            var joined = string.IsNullOrWhiteSpace(text) ? rule : text.TrimEnd().TrimEnd(';') + "; " + rule;
            SetIgnores(key, sideA ? joined : null, sideA ? null : joined);
        }
        ShowIgnoreBoxes(FindSource);

        if (sideA)
        {
            // files under an ignored A folder leave the results now
            int before = _findRows.Count;
            _findRows = _findRows.Where(r =>
            {
                var mine = picked.Where(p => p.Key == r.IgnoreKey).Select(p => p.Rule).ToList();
                return mine.Count == 0 || !new IgnoreRules(mine).IsUnderIgnored(r.Item.Query.RelPath, false);
            }).ToList();
            RebuildFind();
            Win.ShowToast($"Ignoring in A: {string.Join(", ", picked.Select(p => p.Rule).Distinct())} · {Ui.N(before - _findRows.Count, "file", "files")} left out");
        }
        else
            Win.ShowToast($"Ignoring in B: {string.Join(", ", picked.Select(p => p.Rule).Distinct())}. Search again to update the results (copies there no longer count).");
    }
}
