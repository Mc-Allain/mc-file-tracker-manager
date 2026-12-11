using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Settings › Ignore groups: named sets of rules, ticked for Compare and/or Find copies, or linked to folder pairs.</summary>
public partial class TargetView
{
    const double GrpNameW = 200, GrpRulesW = 374;

    static string GroupSummary(IgnoreGroup g) =>
        $"{Ui.N(g.Folders.Count, "folder", "folders")}, {Ui.N(g.Files.Count, "file", "files")}"
        + (g.Folders.Count + g.Files.Count > 0 ? ": " + string.Join(", ", g.Folders.Concat(g.Files).Take(6)) + (g.Folders.Count + g.Files.Count > 6 ? ", …" : "") : "");

    List<Record> PairsLinkedTo(IgnoreGroup g) => _t.Records.Where(r => r.IgnoreGroupIds.Contains(g.Id)).ToList();

    void LoadIgnoreGroups()
    {
        var rows = new StackPanel();
        Control Row(int? i, IgnoreGroup? g)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{GrpNameW},{GrpRulesW},{IgnUseW},{IgnFindW},{IgnActW}"), RowDefinitions = { new RowDefinition(GridLength.Auto) { MinHeight = 32 } } };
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
                Cell("Group", 0, "small"); Cell("Rules", 1, "small"); Cell("Compare", 2, "small"); Cell("Find copies", 3, "small");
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
            Tick(g.Compare, 2, "group-compare:" + g.Name, "Use this group in every comparison, backup and the Restore tree", on => { g.Compare = on; IgnoreUseChanged(true, on); LoadIgnoreGroups(); });
            Tick(g.Find, 3, "group-find:" + g.Name, "Use this group in every Find copies search", on => { g.Find = on; IgnoreUseChanged(false, false); LoadIgnoreGroups(); });
            var edit = Ui.Button("✎", "plain small", async (_, _) => await EditIgnoreGroup(g));
            edit.Tag = "group-edit:" + g.Name;
            ToolTip.SetTip(edit, $"Edit {g.Name}");
            var rm = Ui.Button("✕", "plain small danger", async (_, _) => await DeleteIgnoreGroup(g));
            rm.Tag = "group-remove:" + g.Name;
            ToolTip.SetTip(rm, $"Delete {g.Name}");
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { edit, rm } };
            Grid.SetColumn(acts, 4);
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
        IgnoreGroupTable.Child = rows;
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
        var d = new DialogWindow("Ignore group: " + g.Name, 720);
        d.Body.Children.Add(Ui.Text("Name", "muted"));
        var nameBox = new TextBox { Text = g.Name, Name = "GroupName" };
        d.Body.Children.Add(nameBox);
        d.Body.Children.Add(Ui.Text("A name (node_modules, *.tmp) matches anywhere; a path with \\ counts from the compared folder (Path A or B in Find copies); a leading \\ means right inside it. * and ? are wildcards. Within (optional) limits a rule to inside those folders, e.g. Documents; Videos.", "muted", "small"));
        var table = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Name = "GroupRules" };
        table.Bind(Border.BorderBrushProperty, table.GetResourceObservable("Line"));
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 300, Content = table });

        void Rebuild()
        {
            var rows = new StackPanel();
            int i = 0;
            Control Row(string type, string rule, bool file)
            {
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("64,190,140,260,44"), RowDefinitions = { new RowDefinition(GridLength.Auto) { MinHeight = 30 } } };
                int c = 0;
                var within = IgnoreSets.WithinOf(g, rule, file);
                foreach (var (text, cls) in new[] { (type, ""), (rule, "mono"), (within.Length > 0 ? within : "(anywhere)", within.Length > 0 ? "mono" : "muted"), (DescribeRule(rule, file, within), "small") })
                {
                    var t = Ui.Text(text, cls.Length > 0 ? new[] { cls } : Array.Empty<string>());
                    t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                    t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                    t.VerticalAlignment = VerticalAlignment.Center;
                    t.Margin = new Thickness(10, 0, 6, 0);
                    Grid.SetColumn(t, c++);
                    grid.Children.Add(t);
                }
                var rm = Ui.Button("✕", "plain small danger", (_, _) =>
                {
                    (file ? g.Files : g.Folders).Remove(rule);
                    IgnoreSets.SetWithin(g, rule, file, null);
                    removed = true;
                    Store.SaveTargets();
                    Rebuild();
                });
                rm.Tag = "group-rule-remove:" + rule;
                ToolTip.SetTip(rm, $"Remove {rule} from the group");
                Grid.SetColumn(rm, 4);
                grid.Children.Add(rm);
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
            table.Child = rows;
        }
        Rebuild();

        var add = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        add.Bind(Border.BackgroundProperty, add.GetResourceObservable("Panel2"));
        var form = new StackPanel { Spacing = 8 };
        var kindFolder = new RadioButton { GroupName = "grpkind", Content = "Folder", IsChecked = true, Name = "GroupKindFolder" };
        var kindFile = new RadioButton { GroupName = "grpkind", Content = "File", Name = "GroupKindFile" };
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ui.Text("+ Add", "h"), kindFolder, kindFile } });
        var ruleBox = new TextBox { Watermark = "e.g. node_modules, Projects\\old, *.tmp or \\notes.txt", Name = "GroupRuleBox" };
        ruleBox.Classes.Add("mono");
        var withinBox = new TextBox { Watermark = "Within (optional): Documents; Videos", Name = "GroupWithinBox", Width = 220 };
        ToolTip.SetTip(withinBox, "Only inside these folders (the compared folder or folders inside it), separated by ;");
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
        form.Children.Add(err);
        add.Child = form;
        d.Body.Children.Add(add);
        d.AddButton("Close", "accent", () => d.Close(), isCancel: true);
        await d.ShowDialog(Win);

        var newName = (nameBox.Text ?? "").Trim();
        if (newName.Length > 0 && newName != g.Name && !_t.IgnoreGroups.Any(x => x != g && PathUtil.Cmp.Equals(x.Name, newName))) g.Name = newName;
        Store.SaveTargets();
        LoadIgnoreGroups();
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
        foreach (var r in linked) r.IgnoreGroupIds.Remove(g.Id);
        _t.IgnoreGroups.Remove(g);
        Store.SaveTargets();
        LoadIgnoreGroups();
        LoadRecords();
        if (g.Compare || linked.Count > 0) IgnoreChanged();
        ShowIgnoreBoxes(FindSource);
    }

    /// <summary>The folder pair dialog's "Ignore groups" section: a tick per group (ticked = linked).</summary>
    (Control View, Func<List<string>> Chosen) GroupLinkPicker(Record? existing)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Ui.Text("Ignore groups linked to this pair (used whenever it's compared or searched)", "muted"));
        var boxes = new List<(IgnoreGroup G, CheckBox B)>();
        foreach (var g in _t.IgnoreGroups)
        {
            var b = new CheckBox { Content = $"{g.Name}   ({GroupSummary(g)})", IsChecked = existing?.IgnoreGroupIds.Contains(g.Id) == true, Tag = "link:" + g.Name };
            boxes.Add((g, b));
            panel.Children.Add(b);
        }
        if (boxes.Count == 0) panel.Children.Add(Ui.Text("No ignore groups yet: make them in Settings › Ignore groups.", "muted", "small"));
        return (panel, () => boxes.Where(x => x.B.IsChecked == true).Select(x => x.G.Id).ToList());
    }
}
