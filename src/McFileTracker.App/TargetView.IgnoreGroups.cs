using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Settings › Ignore groups: named sets of rules, ticked for Compare and/or Find copies, or linked to folder pairs.</summary>
public partial class TargetView
{
    const double GrpNameW = 190, GrpRulesW = 300;

    // hints shown with the Within boxes
    internal const string WithinTip = "Only inside these folders, counted from them. Examples:\n  Documents\n  Documents; Videos\n  Documents\\Projects\n  Photos*\n  *  (anywhere)";
    internal const string WithinHint = "Within: folder names, separated by ; e.g. Documents; Videos. The compared folder or folders inside it, not above it (a path like Medal\\Screenshots may start above it). * = anywhere.";
    const string GroupWithinHint = "Used by every rule in this group that has no Within of its own.";
    static string RuleWithinHint(IgnoreGroup g) =>
        $"A rule's Within: empty = the group's ({(g.GroupWithin.Length > 0 ? g.GroupWithin : "anywhere")}); its own Within overrides the group's; * = anywhere.";

    /// <summary>A Within box's check as you type: the reason under it, or nothing.</summary>
    internal static void LiveWithinCheck(TextBox box, TextBlock error)
    {
        void Check()
        {
            var e = IgnoreRules.ValidateWithin(box.Text);
            error.Text = e ?? "";
            error.IsVisible = e != null;
        }
        box.TextChanged += (_, _) => Check();
        Check();
    }

    internal static TextBlock WithinError(string name)
    {
        var t = Ui.Text("", "small");
        t.Name = name;
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("Danger"));
        t.IsVisible = false;
        return t;
    }

    static string GroupSummary(IgnoreGroup g) =>
        (g.GroupWithin.Length > 0 ? $"within {g.GroupWithin} · " : "")
        + $"{Ui.N(g.Folders.Count, "folder", "folders")}, {Ui.N(g.Files.Count, "file", "files")}"
        + (g.Folders.Count + g.Files.Count > 0 ? ": " + string.Join(", ", g.Folders.Concat(g.Files).Take(6)) + (g.Folders.Count + g.Files.Count > 6 ? ", …" : "") : "");

    List<Record> PairsLinkedTo(IgnoreGroup g) => IgnoreSets.PairsLinking(_t, true, g.Id);

    static ColumnSet GroupCols => ColumnSet.For("settings-groups", new[] { GrpNameW, GrpRulesW, IgnUseW, IgnFindW, IgnSideW, IgnDupW, IgnActW }, 1);

    void LoadIgnoreGroups()
    {
        GroupCols.Begin();
        var rows = new StackPanel();
        Control Row(int? i, IgnoreGroup? g)
        {
            var grid = g == null ? GroupCols.Header(32) : GroupCols.Row(32);
            TextBlock Cell(string text, int col, params string[] cls)
            {
                var t = Ui.Text(text, cls);
                t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                t.VerticalAlignment = VerticalAlignment.Center;
                t.Margin = new Thickness(10, 0, 6, 0);
                ToolTip.SetTip(t, text);
                Grid.SetColumn(t, col);
                grid.Children.Add(t);
                if (i == null) t.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                return t;
            }
            var border = new Border { Child = grid };
            if (g == null)
            {
                Cell("Group", 0, "small"); Cell("Rules", 1, "small");
                foreach (var h in new[] { Cell("Compare (Download path)", 2, "small"), Cell("Find copies (Custom)", 3, "small"), Cell("Find side (Custom)", 4, "small"), Cell("Check duplicates", 5, "small") })
                { h.TextWrapping = Avalonia.Media.TextWrapping.Wrap; h.TextTrimming = Avalonia.Media.TextTrimming.None; h.Margin = new Thickness(10, 4, 6, 4); }
                border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Panel2"));
                border.BorderThickness = new Thickness(0, 0, 0, 1);
                border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Line"));
                return border;
            }
            Cell(g.Name, 0);
            var linked = PairsLinkedTo(g);
            Cell(GroupSummary(g) + (linked.Count > 0 ? "   · linked to " + string.Join(", ", linked.Select(r => r.Name)) : ""), 1, "small");
            CheckBox Tick(bool on, int col, string tag, string tip, Action<bool> set)
            {
                var b = new CheckBox { IsChecked = on, Tag = tag, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0) };
                ToolTip.SetTip(b, tip);
                b.Click += (_, _) => set(b.IsChecked == true);
                Grid.SetColumn(b, col);
                grid.Children.Add(b);
                return b;
            }
            Tick(g.Compare, 2, "group-compare:" + g.Name, "Use when comparing the download path (and in the Restore tree and Search whole backup). Folder pairs have their own ticks.", on => { g.Compare = on; IgnoreUseChanged(true, on); LoadIgnoreGroups(); });
            Tick(g.Find, 3, "group-find:" + g.Name, "Use in Find copies with Custom (Path A / Path B typed in); ticking it starts on side A. Folder pairs have their own ticks.", on => { g.Find = on; g.FindSide = "A"; IgnoreUseChanged(false, false); LoadIgnoreGroups(); });
            var side = SideCombo(g.Find, g.FindSide, "GroupSide:" + g.Name, s =>
            {
                g.Find = s != null;
                g.FindSide = s ?? "A";
                IgnoreUseChanged(false, false);
                Avalonia.Threading.Dispatcher.UIThread.Post(LoadIgnoreGroups);
            });
            Grid.SetColumn(side, 4);
            grid.Children.Add(side);
            Tick(g.Dupes, 5, "group-dupes:" + g.Name, "Use in Check duplicates.", on => { g.Dupes = on; IgnoreUseChanged(false, false); LoadIgnoreGroups(); });
            var edit = Ui.Button("✎", "plain small", async (_, _) => await EditIgnoreGroup(g));
            edit.Tag = "group-edit:" + g.Name;
            ToolTip.SetTip(edit, $"Edit {g.Name}");
            var rm = Ui.Button("✕", "plain small danger", async (_, _) => await DeleteIgnoreGroup(g));
            rm.Tag = "group-remove:" + g.Name;
            ToolTip.SetTip(rm, $"Delete {g.Name}");
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { edit, rm } };
            Grid.SetColumn(acts, 6);
            grid.Children.Add(acts);
            var key = i % 2 == 1 ? "Panel2" : "Panel";
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable(key));
            border.PointerEntered += (_, _) => border.Bind(Border.BackgroundProperty, border.GetResourceObservable("AccentSoft"));
            border.PointerExited += (_, _) => border.Bind(Border.BackgroundProperty, border.GetResourceObservable(key));
            return border;
        }
        rows.Children.Add(Row(null, null));
        int n = 0;
        foreach (var g in _t.IgnoreGroups.ToList()) rows.Children.Add(Row(n++, g));
        if (n == 0)
        {
            var none = Ui.Text("No groups yet. Use + New group… to make one.", "muted");
            none.Margin = new Thickness(10, 8);
            rows.Children.Add(none);
        }
        IgnoreGroupTable.Child = GroupCols.Wrap(rows);
    }

    async void NewIgnoreGroupClick(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var name = await Dialogs.Prompt(Win, "New ignore group", "Name", "");
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (_t.IgnoreGroups.Any(g => PathUtil.Cmp.Equals(g.Name, name))) { Win.ShowToast("There's already a group with that name.", error: true); return; }
        var group = new IgnoreGroup { Name = name, Compare = true, Find = false }; // new groups: Compare only
        _t.IgnoreGroups.Add(group);
        Store.SaveTargets();
        LoadIgnoreGroups();
        await EditIgnoreGroup(group);
    }

    /// <summary>The group's name and rules: a table with ✕, and boxes to add a folder or file rule.</summary>
    public async Task EditIgnoreGroup(IgnoreGroup g)
    {
        if (_busy) return;
        bool removed = false, added = false;
        var d = new DialogWindow("Ignore group: " + g.Name, 760);
        d.Body.Children.Add(Ui.Text("Name", "muted"));
        var nameBox = new TextBox { Text = g.Name, Name = "GroupName" };
        d.Body.Children.Add(nameBox);
        // the group's own Within: for every rule here without one
        bool groupWithinChanged = false;
        d.Body.Children.Add(Ui.Text("Within (for the whole group)", "muted"));
        var groupWithin = new TextBox { Text = g.GroupWithin, Name = "GroupWithinAll", Watermark = "Within (optional), e.g. Documents; Videos" };
        groupWithin.Classes.Add("mono");
        ToolTip.SetTip(groupWithin, WithinTip);
        d.Body.Children.Add(groupWithin);
        var groupWithinErr = WithinError("GroupWithinAllErr");
        d.Body.Children.Add(groupWithinErr);
        d.Body.Children.Add(Ui.Text(GroupWithinHint, "muted", "small"));
        LiveWithinCheck(groupWithin, groupWithinErr);
        TextBlock? ruleHint = null;
        d.Body.Children.Add(Ui.Text("A name (node_modules, *.tmp) matches anywhere; a path with \\ counts from the compared folder (Path A or B in Find copies); a leading \\ means right inside it. * and ? are wildcards. Within (optional) limits a rule to inside those folders, e.g. Documents; Videos.", "muted", "small"));
        var table = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Stretch, Name = "GroupRules" };
        var ruleCols = ColumnSet.For("group-editor", new double[] { 60, 170, 130, 230, 72 }, 1, 3);
        table.Bind(Border.BorderBrushProperty, table.GetResourceObservable("Line"));
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 380, Content = table });

        // the rule being edited in its row (rule and Within become text boxes)
        (bool File, string Rule)? editing = null;
        string editRule = "", editWithin = "";
        string? editErr = null;
        TextBox? ruleEdit = null, withinEdit = null;
        Action rebuildList = () => { };

        void StartEdit(bool file, string rule)
        {
            editing = (file, rule);
            editRule = rule;
            editWithin = IgnoreSets.WithinOf(g, rule, file);
            editErr = null;
            Rebuild();
        }

        void CancelEdit() { editing = null; editErr = null; Rebuild(); }

        void SaveEdit()
        {
            if (editing is not { } ed) return;
            if (ruleEdit != null) editRule = ruleEdit.Text ?? "";
            if (withinEdit != null) editWithin = withinEdit.Text ?? "";
            var rule = IgnoreRules.Clean(editRule);
            var e = IgnoreRules.Validate(rule);
            if (e != null && ed.File) e = e.Replace("folder", "file");
            e ??= IgnoreRules.ValidateWithin(editWithin);
            var list = ed.File ? g.Files : g.Folders;
            if (e == null && list.Any(x => PathUtil.Cmp.Equals(x, rule) && x != ed.Rule)) e = "That's already in the group.";
            if (e != null) { editErr = e; Rebuild(); return; }
            var within = IgnoreRules.CleanWithin(editWithin);
            bool changed = rule != ed.Rule || within != IgnoreSets.WithinOf(g, ed.Rule, ed.File);
            if (changed)
            {
                int at = list.IndexOf(ed.Rule);
                if (at < 0) list.Add(rule); else list[at] = rule;
                IgnoreSets.SetWithin(g, ed.Rule, ed.File, null);
                IgnoreSets.SetWithin(g, rule, ed.File, within);
                removed = true; // an edit may bring files back: compare again
                Store.SaveTargets();
            }
            editing = null;
            editErr = null;
            Rebuild();
            rebuildList();
        }

        void Rebuild()
        {
            ruleCols.Begin();
            var rows = new StackPanel();
            int i = 0;
            ruleEdit = withinEdit = null;
            // a header, so the columns can be resized and fitted
            var head = ruleCols.Header(28);
            foreach (var (text, col) in new[] { ("Type", 0), ("Rule", 1), ("Within", 2), ("Matches", 3) })
            {
                var h = Ui.Text(text, "small");
                h.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                h.VerticalAlignment = VerticalAlignment.Center;
                h.Margin = new Thickness(10, 0, 6, 0);
                Grid.SetColumn(h, col);
                head.Children.Add(h);
            }
            var headBorder = new Border { Child = head, BorderThickness = new Thickness(0, 0, 0, 1) };
            headBorder.Bind(Border.BackgroundProperty, headBorder.GetResourceObservable("Panel2"));
            headBorder.Bind(Border.BorderBrushProperty, headBorder.GetResourceObservable("Line"));
            rows.Children.Add(headBorder);
            Control Row(string type, string rule, bool file)
            {
                bool isEditing = editing is { } ed && ed.File == file && ed.Rule == rule;
                var grid = ruleCols.Row(30);
                int c = 0;
                var own = IgnoreSets.WithinOf(g, rule, file);
                var within = IgnoreSets.EffectiveWithin(g, rule, file);
                // its own Within, or the group's (grey), or anywhere
                var shown = own.Length > 0 ? (own == "*" ? "* (anywhere)" : own) : g.GroupWithin.Length > 0 ? g.GroupWithin + " (group)" : "(anywhere)";
                foreach (var (text, cls) in new[] { (type, ""), (rule, "mono"), (shown, own.Length > 0 ? "mono" : "muted"), (DescribeRule(rule, file, within), "small") })
                {
                    var t = Ui.Text(text, cls.Length > 0 ? new[] { cls } : Array.Empty<string>());
                    t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                    t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                    t.VerticalAlignment = VerticalAlignment.Center;
                    t.Margin = new Thickness(10, 0, 6, 0);
                    int col = c++;
                    if (isEditing && col is 1 or 2) t.IsVisible = false;
                    if (!isEditing && col == 1)
                    {
                        t.Background = Avalonia.Media.Brushes.Transparent; // the whole cell takes the double-click
                        t.DoubleTapped += (_, _) => StartEdit(file, rule);
                    }
                    Grid.SetColumn(t, col);
                    grid.Children.Add(t);
                }
                var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (isEditing)
                {
                    TextBox Box(string text, string name, int col, string watermark)
                    {
                        var b = new TextBox { Text = text, Name = name, Margin = new Thickness(4, 3), MinHeight = 26, Watermark = watermark, VerticalContentAlignment = VerticalAlignment.Center };
                        b.Classes.Add("mono");
                        b.KeyDown += (_, e) =>
                        {
                            if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; SaveEdit(); }
                            else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; CancelEdit(); }
                        };
                        Grid.SetColumn(b, col);
                        grid.Children.Add(b);
                        return b;
                    }
                    ruleEdit = Box(editRule, "GroupEditRule", 1, "");
                    withinEdit = Box(editWithin, "GroupEditWithin", 2, "(empty = the group's)");
                    ToolTip.SetTip(withinEdit, WithinTip);
                    var re = ruleEdit;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { re.Focus(); re.SelectAll(); });
                    var save = Ui.Button("✓", "plain small", (_, _) => SaveEdit());
                    save.Tag = "group-rule-save";
                    ToolTip.SetTip(save, "Save (Enter)");
                    var cancel = Ui.Button("↶", "plain small", (_, _) => CancelEdit());
                    cancel.Tag = "group-rule-cancel";
                    ToolTip.SetTip(cancel, "Cancel (Esc)");
                    acts.Children.Add(save);
                    acts.Children.Add(cancel);
                    if (editErr != null)
                    {
                        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                        var er = Ui.Err(editErr);
                        er.Name = "GroupEditErr";
                        er.Margin = new Thickness(4, 0, 4, 6);
                        Grid.SetRow(er, 1);
                        Grid.SetColumn(er, 1);
                        Grid.SetColumnSpan(er, 4);
                        grid.Children.Add(er);
                    }
                }
                else
                {
                    var edit = Ui.Button("✎", "plain small", (_, _) => StartEdit(file, rule));
                    edit.Tag = "group-rule-edit:" + rule;
                    ToolTip.SetTip(edit, $"Edit {rule} (or double-click it)");
                    var rm = Ui.Button("✕", "plain small danger", (_, _) =>
                    {
                        (file ? g.Files : g.Folders).Remove(rule);
                        IgnoreSets.SetWithin(g, rule, file, null);
                        removed = true;
                        Store.SaveTargets();
                        Rebuild();
                        rebuildList();
                    });
                    rm.Tag = "group-rule-remove:" + rule;
                    ToolTip.SetTip(rm, $"Remove {rule} from the group");
                    acts.Children.Add(edit);
                    acts.Children.Add(rm);
                }
                Grid.SetColumn(acts, 4);
                grid.Children.Add(acts);
                var border = new Border { Child = grid };
                border.Bind(Border.BackgroundProperty, border.GetResourceObservable(i++ % 2 == 1 ? "Panel2" : "Panel"));
                return border;
            }
            foreach (var r in g.Folders) rows.Children.Add(Row("Folder", r, false));
            foreach (var r in g.Files) rows.Children.Add(Row("File", r, true));
            if (i == 0)
            {
                var none = Ui.Text("No rules yet. Add folders or files below.", "muted");
                none.Margin = new Thickness(10, 8);
                rows.Children.Add(none);
            }
            table.Child = ruleCols.Wrap(rows);
        }
        Rebuild();
        groupWithin.TextChanged += (_, _) =>
        {
            if (IgnoreRules.ValidateWithin(groupWithin.Text) != null) return;
            var w = IgnoreRules.CleanWithin(groupWithin.Text);
            if (w == g.GroupWithin) return;
            g.GroupWithin = w;
            groupWithinChanged = true;
            Store.SaveTargets();
            Rebuild();
            if (ruleHint != null) ruleHint.Text = RuleWithinHint(g);
        };

        var add = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        add.Bind(Border.BackgroundProperty, add.GetResourceObservable("Panel2"));
        var form = new StackPanel { Spacing = 8 };
        var kindFolder = new RadioButton { GroupName = "grpkind", Content = "Folder", IsChecked = true, Name = "GroupKindFolder" };
        var kindFile = new RadioButton { GroupName = "grpkind", Content = "File", Name = "GroupKindFile" };
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ui.Text("+ Add", "h"), kindFolder, kindFile } });
        var ruleBox = new TextBox { Watermark = "e.g. node_modules, Projects\\old, *.tmp or \\notes.txt", Name = "GroupRuleBox" };
        ruleBox.Classes.Add("mono");
        var withinBox = new TextBox { Watermark = "Within (empty = the group's)", Name = "GroupWithinBox", Width = 220 };
        ToolTip.SetTip(withinBox, WithinTip);
        var err = Ui.Err("");
        err.IsVisible = false;
        void AddNow()
        {
            bool file = kindFile.IsChecked == true;
            var rule = IgnoreRules.Clean(ruleBox.Text);
            var e = IgnoreRules.Validate(rule);
            if (e != null && file) e = e.Replace("folder", "file");
            e ??= IgnoreRules.ValidateWithin(withinBox.Text);
            if (e == null && (file ? g.Files : g.Folders).Contains(rule, PathUtil.Cmp)) e = "That's already in the group.";
            ((TextBlock)err.Child!).Text = e ?? "";
            err.IsVisible = e != null;
            if (e != null) return;
            (file ? g.Files : g.Folders).Add(rule);
            IgnoreSets.SetWithin(g, rule, file, withinBox.Text);
            added = true;
            Store.SaveTargets();
            ruleBox.Text = "";
            withinBox.Text = "";
            Rebuild();
            rebuildList();
        }
        ruleBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; AddNow(); } };
        var browse = Ui.Button("Browse…", "ghost", async (_, _) =>
        {
            var p = kindFile.IsChecked == true ? await Dialogs.PickFile(Win, "Pick a file (its name is used)", _t.DownloadPath)
                                               : await Dialogs.PickFolder(Win, "Pick a folder (its name is used)", _t.DownloadPath);
            if (p != null) ruleBox.Text = Path.GetFileName(PathUtil.Normalize(p));
        });
        var addBtn = Ui.Button("Add", "accent", (_, _) => AddNow());
        addBtn.Name = "GroupRuleAdd";
        var r2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8 };
        r2.Children.Add(ruleBox);
        Grid.SetColumn(withinBox, 1); r2.Children.Add(withinBox);
        Grid.SetColumn(browse, 2); r2.Children.Add(browse);
        Grid.SetColumn(addBtn, 3); r2.Children.Add(addBtn);
        form.Children.Add(r2);
        var withinBoxErr = WithinError("GroupWithinBoxErr");
        form.Children.Add(withinBoxErr);
        LiveWithinCheck(withinBox, withinBoxErr);
        ruleHint = Ui.Text(RuleWithinHint(g), "muted", "small");
        form.Children.Add(ruleHint);
        form.Children.Add(err);
        add.Child = form;
        d.Body.Children.Add(add);

        // copy rules from Settings' own list into the group (copies: nothing cascades either way)
        var fromList = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        fromList.Bind(Border.BackgroundProperty, fromList.GetResourceObservable("Panel2"));
        var fromPanel = new StackPanel { Spacing = 6 };
        fromPanel.Children.Add(Ui.Text("+ Add from this target's list", "h"));
        fromPanel.Children.Add(Ui.Text("Copies of rules from Settings › Ignored folders and files, with their Within. The copies are separate: editing or removing one here doesn't change the list, or the other way round.", "muted", "small"));
        var picks = new StackPanel { Spacing = 2 };
        fromPanel.Children.Add(new ScrollViewer { MaxHeight = 260, Content = picks });
        var copyBtn = Ui.Button("Add ticked", "accent", (_, _) => { });
        copyBtn.Name = "GroupAddFromList";
        copyBtn.HorizontalAlignment = HorizontalAlignment.Left;
        fromPanel.Children.Add(copyBtn);
        fromList.Child = fromPanel;
        d.Body.Children.Add(fromList);
        var choices = new List<(bool File, string Rule, string Within, CheckBox Box)>();
        rebuildList = () =>
        {
            picks.Children.Clear();
            choices.Clear();
            foreach (var (file, rule) in _t.IgnoredFolders.Select(r => (false, r)).Concat(_t.IgnoredFiles.Select(r => (true, r))))
            {
                var within = IgnoreSets.UseOf(_t, rule, file).Within;
                bool inGroup = (file ? g.Files : g.Folders).Contains(rule, PathUtil.Cmp);
                var box = new CheckBox
                {
                    Content = Ui.Label($"{(file ? "File" : "Folder")}   {rule}{(within.Length > 0 ? "   (within " + within + ")" : "")}{(inGroup ? "   — already in the group" : "")}"),
                    IsEnabled = !inGroup,
                    Tag = "from-list:" + (file ? "file:" : "folder:") + rule,
                };
                choices.Add((file, rule, within, box));
                picks.Children.Add(box);
            }
            if (choices.Count == 0) picks.Children.Add(Ui.Text("Settings has no rules of its own yet.", "muted", "small"));
            copyBtn.IsEnabled = choices.Any(x => x.Box.IsEnabled);
        };
        copyBtn.Click += (_, _) =>
        {
            int n = 0;
            foreach (var (file, rule, within, box) in choices.Where(x => x.Box.IsChecked == true && x.Box.IsEnabled))
            {
                var list = file ? g.Files : g.Folders;
                if (list.Contains(rule, PathUtil.Cmp)) continue;
                list.Add(rule);
                IgnoreSets.SetWithin(g, rule, file, within);
                n++;
            }
            if (n == 0) { Win.ShowToast("Tick the rules to copy into the group.", error: true); return; }
            added = true;
            Store.SaveTargets();
            Rebuild();
            rebuildList();
            Win.ShowToast($"Copied {Ui.N(n, "rule", "rules")} into {g.Name}");
        };
        rebuildList();
        d.AddButton("Close", "accent", () => d.Close(), isCancel: true);
        await d.ShowDialog(Win);

        var newName = (nameBox.Text ?? "").Trim();
        if (newName.Length > 0 && newName != g.Name && !_t.IgnoreGroups.Any(x => x != g && PathUtil.Cmp.Equals(x.Name, newName))) g.Name = newName;
        Store.SaveTargets();
        LoadIgnoreGroups();
        if (groupWithinChanged) removed = true; // the rules now count elsewhere: compare again
        if (added || removed)
        {
            // only matters for comparing when the group is used there (ticked, or linked to a pair)
            if (g.Compare || PairsLinkedTo(g).Count > 0)
            {
                if (removed) IgnoreChanged(); else ApplyAddedIgnores();
            }
            ShowIgnoreBoxes(FindSource);
        }
        LoadRecords();
    }

    async Task DeleteIgnoreGroup(IgnoreGroup g)
    {
        if (_busy) return;
        var linked = PairsLinkedTo(g);
        bool ok = await Dialogs.Confirm(Win, "Delete ignore group?",
            $"The group \"{g.Name}\" ({GroupSummary(g)}) is deleted. Its folders and files are included again wherever it was used."
            + (linked.Count > 0 ? $"\n\nIt's linked to {Ui.N(linked.Count, "folder pair", "folder pairs")}, which are unlinked: {string.Join(", ", linked.Select(r => r.Name))}." : ""),
            okText: "Delete group");
        if (!ok) return;
        IgnoreSets.Unlink(_t, true, g.Id);
        _t.IgnoreGroups.Remove(g);
        Store.SaveTargets();
        LoadIgnoreGroups();
        LoadRecords();
        if (g.Compare || linked.Count > 0) IgnoreChanged();
        ShowIgnoreBoxes(FindSource);
    }

    /// <summary>The folder pair dialog's "Ignore rules for this pair": every rule and group of the target, each with
    /// this pair's own Compare / Find copies ticks (separate from the ticks in Settings).</summary>
    (Control View, Func<List<PairIgnoreLink>> Chosen) PairIgnorePicker(Record? existing)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Ui.Text("Ignore rules for this pair", "muted"));
        panel.Children.Add(Ui.Text("Tick where each rule or group applies when this pair is compared or searched (also in a pair group). "
            + "Separate from the ticks in Settings, which don't apply to folder pairs. Find side: which side this pair's Find copies leaves it out of (A = the PC folder, B = the target), apart from the Custom side in Settings.", "muted", "small"));
        var rows = new StackPanel();
        var pcols = ColumnSet.For("pair-ignores", new double[] { 64, 200, 150, 80, 90, 84 }, 1).Begin();
        var table = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Stretch, Child = pcols.Wrap(rows), Name = "PairIgnoreTable" };
        table.Bind(Border.BorderBrushProperty, table.GetResourceObservable("Line"));
        var picks = new List<(bool Group, string Key, CheckBox C, CheckBox F, ComboBox S)>();
        int i = 0;
        Control Row(string type, string name, string within, bool group, string key, string tagName)
        {
            var grid = key.Length == 0 ? pcols.Header(30) : pcols.Row(30);
            int c = 0;
            foreach (var (text, cls) in new[] { (type, i < 0 ? "small" : ""), (name, group || i < 0 ? "" : "mono"), (within, i < 0 ? "small" : within.StartsWith('(') ? "muted" : "mono") })
            {
                var t = Ui.Text(text, cls.Length > 0 ? new[] { cls } : Array.Empty<string>());
                t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                t.VerticalAlignment = VerticalAlignment.Center;
                t.Margin = new Thickness(10, 0, 6, 0);
                ToolTip.SetTip(t, text);
                Grid.SetColumn(t, c++);
                grid.Children.Add(t);
            }
            var border = new Border { Child = grid };
            if (key.Length == 0)
            {
                foreach (var (text, col) in new[] { ("Compare", 3), ("Find copies", 4), ("Find side", 5) })
                {
                    var h = Ui.Text(text, "small");
                    h.VerticalAlignment = VerticalAlignment.Center;
                    h.Margin = new Thickness(10, 0, 6, 0);
                    h.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                    Grid.SetColumn(h, col);
                    grid.Children.Add(h);
                }
                foreach (var t in grid.Children.OfType<TextBlock>()) t.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Panel2"));
                border.BorderThickness = new Thickness(0, 0, 0, 1);
                border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Line"));
                return border;
            }
            var link = existing == null ? null : IgnoreSets.LinkOf(existing, group, key);
            CheckBox Tick(bool on, int col, string tag)
            {
                var b = new CheckBox { IsChecked = on, Tag = tag, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0) };
                Grid.SetColumn(b, col);
                grid.Children.Add(b);
                return b;
            }
            var cb = Tick(link?.Compare == true, 3, "pair-compare:" + tagName);
            var fb = Tick(link?.Find == true, 4, "pair-find:" + tagName);
            ToolTip.SetTip(cb, "Use when this pair is compared and backed up");
            ToolTip.SetTip(fb, "Use when this pair is searched in Find copies; ticking it starts on side A");
            bool quiet = false;
            var sb = SideCombo(link?.Find == true, link?.FindSide ?? "A", "PairSide:" + tagName, s => { if (!quiet) fb.IsChecked = s != null; });
            fb.Click += (_, _) => { quiet = true; sb.SelectedIndex = fb.IsChecked == true ? 1 : 0; quiet = false; };
            Grid.SetColumn(sb, 5);
            grid.Children.Add(sb);
            picks.Add((group, key, cb, fb, sb));
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable(i++ % 2 == 1 ? "Panel2" : "Panel"));
            return border;
        }
        i = -1;
        rows.Children.Add(Row("Type", "Rule / group", "Within", false, "", ""));
        i = 0;
        foreach (var r in _t.IgnoredFolders)
            rows.Children.Add(Row("Folder", r, IgnoreSets.UseOf(_t, r, false).Within is { Length: > 0 } w ? w : "(anywhere)", false, IgnoreSets.FolderKey(r), "folder:" + r));
        foreach (var r in _t.IgnoredFiles)
            rows.Children.Add(Row("File", r, IgnoreSets.UseOf(_t, r, true).Within is { Length: > 0 } w ? w : "(anywhere)", false, IgnoreSets.FileKey(r), "file:" + r));
        foreach (var g in _t.IgnoreGroups)
            rows.Children.Add(Row("Group", $"{g.Name}  ({Ui.N(g.Folders.Count + g.Files.Count, "rule", "rules")})", g.GroupWithin.Length > 0 ? g.GroupWithin : "(per rule)", true, g.Id, "group:" + g.Name));
        if (picks.Count == 0) panel.Children.Add(Ui.Text("No rules or groups yet: add them in Settings › Ignored folders and files.", "muted", "small"));
        else panel.Children.Add(new ScrollViewer { MaxHeight = 260, Content = table });
        return (panel, () => picks.Where(x => x.C.IsChecked == true || x.F.IsChecked == true)
            .Select(x => new PairIgnoreLink { Group = x.Group, Key = x.Key, Compare = x.C.IsChecked == true, Find = x.F.IsChecked == true,
                FindSide = x.S.SelectedIndex switch { 2 => "B", 3 => "AB", _ => "A" } }).ToList());
    }
}
