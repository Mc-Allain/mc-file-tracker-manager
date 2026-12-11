using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>One folder or file offered in a right-click ignore dialog, with its tick.</summary>
public sealed class IgnorePickItem : INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    /// <summary>"Photos: " (the folder pair) in front of the path, when several are listed.</summary>
    public string Who { get; init; } = "";
    /// <summary>A folder (can go up with ↑ and back with ↺); false for a file.</summary>
    public bool Folder { get; init; }
    /// <summary>The folder the app worked out (↺ goes back to it).</summary>
    public string Suggested { get; init; } = "";
    /// <summary>Works out the warning for a folder that was moved up, or that isn't on one side.</summary>
    public Func<IgnorePickItem, (string Note, string Tip)>? Describe { get; init; }

    string _path = "";
    public string Path
    {
        get => _path;
        set
        {
            if (_path == value) return;
            _path = value;
            foreach (var n in new[] { nameof(Path), nameof(Label), nameof(CanUp), nameof(IsRaised) }) Raise(n);
        }
    }
    public string Label => Who + Path;
    /// <summary>↑ stops at the top folder inside the compared folder (it can't be ignored itself).</summary>
    public bool CanUp => Folder && Path.Contains('\\');
    public bool IsRaised => Folder && Suggested.Length > 0 && !string.Equals(Path, Suggested, StringComparison.OrdinalIgnoreCase);

    string _note = "", _tip = "";
    public string Note { get => _note; set { if (_note == value) return; _note = value; Raise(nameof(Note)); Raise(nameof(HasNote)); } }
    public string NoteTip { get => _tip; set { if (_tip == value) return; _tip = value; Raise(nameof(NoteTip)); } }
    public bool HasNote => _note.Length > 0;

    bool _checked = true;
    public bool IsChecked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Raise(nameof(IsChecked)); }
    }

    /// <summary>Updates the warning after the folder changed.</summary>
    public void Refresh()
    {
        var (n, t) = Describe?.Invoke(this) ?? ("", "");
        Note = n;
        NoteTip = t;
    }

    void Raise(string n) => PropertyChanged?.Invoke(this, new(n));
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Right-click › add to ignored folders / files, from the Compare and Find copies results.</summary>
public partial class TargetView
{
    /// <summary>What the right-click ignore dialog chose: the (key, rule) pairs, whether it's saved in Settings, (Find
    /// copies) the side: "A", "B" or "AB", and for files saved in Settings the group: a new name or an existing id.</summary>
    sealed record IgnorePick(List<(string Key, string Rule)> Picks, bool Permanent, string Side, string? NewGroup = null, string? GroupId = null, bool Individual = false);

    /// <summary>The ticks are drawn only for the rows in view, so thousands of items open at once. A folder row has ↑ (up
    /// one level) and ↺ (back to the suggestion); <paramref name="moved"/> is told when it changed.</summary>
    static ListBox PickList(string name, Action<IgnorePickItem> moved)
    {
        var list = new ListBox
        {
            Name = name, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<IgnorePickItem>((it, _) =>
            {
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 6 };
                var label = Ui.Text("", "mono");
                label.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                label.Bind(TextBlock.TextProperty, new Binding(nameof(IgnorePickItem.Label)));
                var cb = new CheckBox { Content = label, Tag = "ign-pick" };
                cb.Bind(ToggleButton_IsChecked, new Binding(nameof(IgnorePickItem.IsChecked)) { Mode = BindingMode.TwoWay });
                cb.Bind(ToolTip.TipProperty, new Binding(nameof(IgnorePickItem.Label)));
                grid.Children.Add(cb);
                var note = Ui.Text("", "small");
                note.Name = "IgnPickNote";
                note.VerticalAlignment = VerticalAlignment.Center;
                note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("Warn"));
                note.Bind(TextBlock.TextProperty, new Binding(nameof(IgnorePickItem.Note)));
                note.Bind(ToolTip.TipProperty, new Binding(nameof(IgnorePickItem.NoteTip)));
                note.Bind(Visual_IsVisible, new Binding(nameof(IgnorePickItem.HasNote)));
                Grid.SetColumn(note, 1);
                grid.Children.Add(note);
                if (it?.Folder == true)
                {
                    var up = Ui.Button("↑", "plain small", (_, _) =>
                    {
                        if (!it.CanUp) return;
                        it.Path = PathUtil.ParentRel(it.Path);
                        moved(it);
                    });
                    up.Name = "IgnPickUp";
                    up.Bind(Button.IsEnabledProperty, new Binding(nameof(IgnorePickItem.CanUp)));
                    ToolTip.SetTip(up, "Up one level (up to the top folder inside the compared folder)");
                    var back = Ui.Button("↺", "plain small", (_, _) =>
                    {
                        it.Path = it.Suggested;
                        moved(it);
                    });
                    back.Name = "IgnPickReset";
                    back.Bind(Visual_IsVisible, new Binding(nameof(IgnorePickItem.IsRaised)));
                    ToolTip.SetTip(back, "Back to the suggested folder");
                    Grid.SetColumn(up, 2);
                    Grid.SetColumn(back, 3);
                    grid.Children.Add(up);
                    grid.Children.Add(back);
                }
                return grid;
            }),
        };
        return list;
    }
    static readonly Avalonia.AvaloniaProperty ToggleButton_IsChecked = Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty;
    static readonly Avalonia.AvaloniaProperty Visual_IsVisible = Avalonia.Visual.IsVisibleProperty;

    /// <summary>The rows shown: a folder inside (or the same as) another shown folder of the same list is folded into it.</summary>
    static List<IgnorePickItem> Unfolded(List<IgnorePickItem> all)
    {
        var kept = new HashSet<(string, string)>();
        var shown = new HashSet<IgnorePickItem>();
        foreach (var it in all.Where(i => i.Folder).OrderBy(i => i.Path.Count(c => c == '\\')))
        {
            var p = it.Path.ToLowerInvariant();
            bool inside = kept.Contains((it.Key, p));
            for (var a = PathUtil.ParentRel(p); !inside && a.Length > 0; a = PathUtil.ParentRel(a)) inside = kept.Contains((it.Key, a));
            if (inside) continue;
            kept.Add((it.Key, p));
            shown.Add(it);
        }
        return all.Where(i => !i.Folder || shown.Contains(i)).ToList();
    }

    /// <summary>The right-click ignore dialog: the folders (already brought down to their common folders) or files with
    /// ticks, how a rule matches, and where it goes: this result only (temporary) or Settings (permanent: folders as
    /// rules, files into a new or existing group); with <paramref name="side"/> (Find copies) also A, B or both.
    /// Null when cancelled.</summary>
    async Task<IgnorePick?> AskIgnore(string title, string intro, List<IgnorePickItem> items, bool matchChoice, bool files,
        string? side, string tempText, string permText, string groupPrefix, string? narrowedNote = null,
        Func<string, string, (List<IgnorePickItem> Items, bool Differing)>? rebuild = null)
    {
        var d = new DialogWindow(title, 720);
        d.Body.Children.Add(Ui.Text(intro, "muted"));
        var all = items;
        var shown = Unfolded(all);
        var count = Ui.Text("", "muted", "small");
        count.Name = "IgnPickCount";
        Action<string>? countChanged = null;
        void ShowCount()
        {
            count.Text = $"{shown.Count(i => i.IsChecked):N0} of {Ui.N(shown.Count, files ? "file" : "folder", files ? "files" : "folders")} ticked"
            + (shown.Count < all.Count ? $" ({all.Count - shown.Count:N0} folded into a folder above them)" : "");
            countChanged?.Invoke(count.Text);
        }
        var tickAll = Ui.Button("Tick all", "ghost small", (_, _) => { foreach (var it in shown) it.IsChecked = true; });
        var untickAll = Ui.Button("Untick all", "ghost small", (_, _) => { foreach (var it in shown) it.IsChecked = false; });
        tickAll.Name = "IgnTickAll";
        untickAll.Name = "IgnUntickAll";
        count.VerticalAlignment = VerticalAlignment.Center;
        // the list comes after the choices (side, how it matches, where it goes), so none of them is hidden below it
        var listSection = new StackPanel { Spacing = 6 };
        listSection.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { count, tickAll, untickAll } });
        ListBox? listBox = null;
        double rowH = 40; // until a row has been laid out
        void Size()
        {
            // every row up to 8, then it scrolls
            listBox!.Height = Math.Min(8, Math.Max(1, shown.Count)) * rowH + 8;
        }
        void Show()
        {
            shown = Unfolded(all);
            listBox!.ItemsSource = shown;
            Size();
            ShowCount();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (listBox.ContainerFromIndex(0) is Control c && c.Bounds.Height > 0 && Math.Abs(c.Bounds.Height - rowH) > 0.5) { rowH = c.Bounds.Height; Size(); }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
        listBox = PickList("IgnPickList", it => { it.Refresh(); Show(); });
        void Hook(List<IgnorePickItem> l)
        {
            foreach (var it in l)
            {
                it.Refresh();
                it.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IgnorePickItem.IsChecked)) ShowCount(); };
            }
        }
        Hook(all);
        Show();
        listSection.Children.Add(listBox);
        if (narrowedNote != null)
        {
            var n = Ui.Text(narrowedNote, "muted", "small");
            n.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            listSection.Children.Add(n);
        }
        RadioButton? sB = null, sAB = null;
        if (side != null)
        {
            var sA = new RadioButton { GroupName = "ignpickside", Name = "IgnPickA", IsChecked = side == "A", Content = Ui.Label("A only (PC side)") };
            sB = new RadioButton { GroupName = "ignpickside", Name = "IgnPickB", IsChecked = side == "B", Content = Ui.Label("B only (target side)") };
            sAB = new RadioButton { GroupName = "ignpickside", Name = "IgnPickBoth", IsChecked = side == "AB", Content = Ui.Label("Both (A + B)") };
            var label = Ui.Text("Side:", "muted");
            label.VerticalAlignment = VerticalAlignment.Center;
            d.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { label, sA, sB, sAB } });
            if (rebuild != null)
            {
                // Both: where a row's folders differ between A and B, which side's folders to follow
                var followA = new RadioButton { GroupName = "ignfollow", Name = "IgnFollowA", IsChecked = true, Content = Ui.Label("A's folders") };
                var followB = new RadioButton { GroupName = "ignfollow", Name = "IgnFollowB", Content = Ui.Label("B's folders") };
                var fl = Ui.Text("Where A and B have different folders, follow:", "muted");
                fl.VerticalAlignment = VerticalAlignment.Center;
                var followRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Name = "IgnFollowRow", IsVisible = false, Children = { fl, followA, followB } };
                d.Body.Children.Add(followRow);
                // each button says what it stands for: when one is clicked, the one before may not be unticked yet
                string curSide = side, curFollow = "A";
                void Redo()
                {
                    var (l, differing) = rebuild(curSide, curFollow);
                    all = l;
                    Hook(all);
                    Show();
                    bool was = followRow.IsVisible;
                    followRow.IsVisible = differing && curSide == "AB";
                    if (followRow.IsVisible && !was) d.ShowInView(followRow);
                }
                foreach (var (r, v) in new[] { (sA, "A"), (sB, "B"), (sAB, "AB") })
                    r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true && curSide != v) { curSide = v; Redo(); } };
                foreach (var (r, v) in new[] { (followA, "A"), (followB, "B") })
                    r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true && curFollow != v) { curFollow = v; Redo(); } };
                if (curSide == "AB") Redo();
            }
        }


        RadioButton? byName = null;
        if (matchChoice)
        {
            d.Body.Children.Add(Ui.Text("How it matches", "h"));
            var byPath = new RadioButton { GroupName = "ignmatch", IsChecked = true, Name = "IgnByPath",
                Content = files ? "This file only (its path from the compared folder)" : "This path only (from the compared folder)" };
            byName = new RadioButton { GroupName = "ignmatch", Name = "IgnByName",
                Content = files ? "This name everywhere (every file with that name)" : "This name everywhere (every folder with that name)" };
            var caution = Ui.Text(files ? "Every file with the same name, anywhere, is left out, not just the ones listed."
                : "Every folder with the same name, anywhere, is left out, not just the ones listed (the name of the folder each row shows).", "muted", "small");
            caution.Name = "IgnByNameNote";
            caution.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            caution.IsVisible = false;
            byName.IsCheckedChanged += (_, _) => caution.IsVisible = byName.IsChecked == true;
            d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { byPath, byName, caution } });
        }

        d.Body.Children.Add(Ui.Text("Where it goes", "h"));
        var temp = new RadioButton { GroupName = "ignwhere", IsChecked = true, Name = "IgnTemporary", Content = Ui.Label("Ignore in this result only (temporary)") };
        var perm = new RadioButton { GroupName = "ignwhere", Name = "IgnPermanent", Content = Ui.Label(files ? "Save in Settings as an ignore group (permanent)" : "Save in Settings (permanent)") };
        var whereText = Ui.Text(tempText, "muted", "small");
        whereText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { temp, perm, whereText } });

        // files saved in Settings always go into a group, so the individual list stays tidy
        TextBox? newName = null;
        ComboBox? existing = null;
        RadioButton? asNew = null, asExisting = null, asIndividual = null;
        TextBlock? groupErr = null;
        var groupBox = new StackPanel { Spacing = 6, IsVisible = false, Name = "IgnGroupBox" };
        if (files)
        {
            var baseName = $"{groupPrefix} – {DateTime.Now:d MMM yyyy}";
            var name = baseName;
            for (int i = 2; _t.IgnoreGroups.Any(g => PathUtil.Cmp.Equals(g.Name, name)); i++) name = $"{baseName} ({i})";
            asNew = new RadioButton { GroupName = "igngroup", IsChecked = true, Name = "IgnNewGroup", Content = Ui.Label("New group") };
            // a few files may go into the individual list instead (the default then)
            asIndividual = new RadioButton { GroupName = "igngroup", Name = "IgnIndividual", Content = Ui.Label("Individual rules (Settings › Ignored folders and files › Files)") };
            var tooMany = Ui.Text("More than 5 files: they go into a group.", "muted", "small");
            tooMany.Name = "IgnTooMany";
            bool? fewBefore = null;
            countChanged = _ =>
            {
                bool few = shown.Count(i => i.IsChecked) <= 5;
                if (few == fewBefore) return;
                fewBefore = few;
                asIndividual.IsVisible = few;
                tooMany.IsVisible = !few;
                if (few) asIndividual.IsChecked = true;
                else if (asIndividual.IsChecked == true) asNew.IsChecked = true;
            };
            groupBox.Children.Add(asIndividual);
            groupBox.Children.Add(tooMany);
            ShowCount(); // shows the individual choice (or not) for the ticks as they are
            newName = new TextBox { Text = name, Name = "IgnNewGroupName", MinWidth = 320 };
            asExisting = new RadioButton { GroupName = "igngroup", Name = "IgnExistingGroup", Content = Ui.Label("Add to an existing group"), IsEnabled = _t.IgnoreGroups.Count > 0 };
            existing = new ComboBox { ItemsSource = _t.IgnoreGroups.Select(g => g.Name).ToList(), SelectedIndex = _t.IgnoreGroups.Count > 0 ? 0 : -1, Name = "IgnExistingGroupBox", MinWidth = 320, IsEnabled = _t.IgnoreGroups.Count > 0 };
            var usedBy = Ui.Text("", "muted", "small");
            usedBy.Name = "IgnGroupUsedBy";
            usedBy.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            void ShowUsed()
            {
                var g = existing.SelectedIndex >= 0 ? _t.IgnoreGroups[existing.SelectedIndex] : null;
                if (asExisting.IsChecked != true || g == null) { usedBy.IsVisible = false; return; }
                var where = new List<string>();
                if (g.Compare) where.Add("Compare (Download path)");
                if (g.Find) where.Add($"Find copies (Custom, side {IgnoreSets.SideText(g.FindSide)})");
                foreach (var r in IgnoreSets.PairsLinking(_t, true, g.Id))
                {
                    var l = IgnoreSets.LinkOf(r, true, g.Id)!;
                    where.Add($"{r.Name} ({string.Join(", ", new[] { l.Compare ? "Compare" : null, l.Find ? $"Find copies, side {IgnoreSets.SideText(l.FindSide)}" : null }.Where(x => x != null))})");
                }
                usedBy.Text = where.Count == 0 ? "This group isn't used anywhere yet." : "Adding changes it everywhere it's used. Also used by: " + string.Join("; ", where);
                usedBy.IsVisible = true;
            }
            asNew.IsCheckedChanged += (_, _) => ShowUsed();
            asExisting.IsCheckedChanged += (_, _) => ShowUsed();
            existing.SelectionChanged += (_, _) => { if (existing.SelectedIndex >= 0) asExisting.IsChecked = true; ShowUsed(); };
            newName.GotFocus += (_, _) => asNew.IsChecked = true;
            groupErr = Ui.Text("", "small");
            groupErr.Bind(TextBlock.ForegroundProperty, groupErr.GetResourceObservable("Danger"));
            groupErr.IsVisible = false;
            groupBox.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { asNew, newName } });
            groupBox.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { asExisting, existing } });
            groupBox.Children.Add(usedBy);
            groupBox.Children.Add(groupErr);
            ShowUsed();
            d.Body.Children.Add(groupBox);
        }
        void ShowWhere()
        {
            whereText.Text = perm.IsChecked == true ? permText : tempText;
            bool was = groupBox.IsVisible;
            groupBox.IsVisible = files && perm.IsChecked == true;
            if (groupBox.IsVisible && !was) d.ShowInView(groupBox);
        }
        temp.IsCheckedChanged += (_, _) => ShowWhere();
        perm.IsCheckedChanged += (_, _) => ShowWhere();

        d.Body.Children.Add(Ui.Text(files ? "Files" : "Folders", "h"));
        d.Body.Children.Add(listSection);

        IgnorePick? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Ignore", "accent", () =>
        {
            string? groupName = null, groupId = null;
            bool individual = files && perm.IsChecked == true && asIndividual!.IsChecked == true && asIndividual.IsVisible;
            if (files && perm.IsChecked == true && !individual)
            {
                if (asExisting!.IsChecked == true && existing!.SelectedIndex >= 0) groupId = _t.IgnoreGroups[existing.SelectedIndex].Id;
                else
                {
                    groupName = (newName!.Text ?? "").Trim();
                    string? e = groupName.Length == 0 ? "Enter a name for the group."
                        : _t.IgnoreGroups.Any(g => PathUtil.Cmp.Equals(g.Name, groupName)) ? "A group with this name already exists: pick it under Add to an existing group, or use another name." : null;
                    if (e != null) { groupErr!.Text = e; groupErr.IsVisible = true; return; }
                }
            }
            var picks = new List<(string, string)>();
            var seen = new HashSet<(string, string)>();
            foreach (var it in Unfolded(all))
            {
                if (!it.IsChecked) continue;
                var rule = byName?.IsChecked == true ? PathUtil.NameOf(it.Path) : IgnoreRules.PathRule(it.Path);
                if (seen.Add((it.Key, rule.ToLowerInvariant()))) picks.Add((it.Key, rule));
            }
            result = new IgnorePick(picks, perm.IsChecked == true, sAB?.IsChecked == true ? "AB" : sB?.IsChecked == true ? "B" : "A", groupName, groupId, individual);
            d.Close();
        }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }

    /// <summary>A list's compared folders (each with a name for warnings, e.g. "Path B") and what's already ignored there.</summary>
    sealed record PickRoots(IReadOnlyList<(string Root, string Name)> Roots, Func<string, string, bool, bool> Ignored, bool WarnMissing = false);

    /// <summary>Brings each list's folders down to their common folders (per key: a folder pair or the download path /
    /// Custom) and makes the rows: each can go up to the top folder, with a warning when that takes in more than was
    /// selected (or, for both sides, when the folder isn't on one of them).</summary>
    static List<IgnorePickItem> FolderItems(IEnumerable<(string Key, string Who, string Folder)> starts, IEnumerable<(string Key, string File)> selected,
        Func<string, PickRoots> rootsOf)
    {
        var files = selected.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => new HashSet<string>(g.Select(x => PathUtil.CleanRel(x.File)), PathUtil.Cmp));
        var items = new List<IgnorePickItem>();
        foreach (var g in starts.Where(s => s.Folder.Length > 0).GroupBy(s => s.Key))
        {
            var pr = rootsOf(g.Key);
            var roots = pr.Roots.Select(r => r.Root).ToList();
            var sel = files.GetValueOrDefault(g.Key) ?? new HashSet<string>(PathUtil.Cmp);
            var who = g.First().Who;
            var suggested = FolderNarrowing.Narrow(roots, g.Select(x => x.Folder), sel, pr.Ignored);
            // what the suggestions stand on: moving up past these isn't "more than selected"
            var covered = new HashSet<string>(PathUtil.Cmp);
            foreach (var f in suggested) for (var a = f; a.Length > 0; a = PathUtil.ParentRel(a)) covered.Add(a);
            (string, string) Describe(IgnorePickItem it)
            {
                var notes = new List<string>();
                var tips = new List<string>();
                if (it.IsRaised)
                {
                    var extra = ExtraIn(pr, it.Path, it.Suggested, covered, sel);
                    if (extra.Length > 0) { notes.Add("⚠ also includes things you didn't select"); tips.Add("Also includes " + extra); }
                }
                if (pr.WarnMissing)
                    foreach (var (root, name) in pr.Roots)
                        if (!Directory.Exists(Path.Combine(root, it.Path)))
                        {
                            notes.Add($"⚠ not in {name}");
                            tips.Add($"There's no {it.Path} in {name}: there it only matches if that path exists.");
                        }
                return (string.Join("  ", notes), string.Join("\n", tips));
            }
            foreach (var f in suggested)
                items.Add(new IgnorePickItem { Key = g.Key, Who = who, Folder = true, Suggested = f, Path = f, Describe = Describe });
        }
        return items;
    }

    /// <summary>What a folder moved up from <paramref name="suggested"/> to <paramref name="path"/> takes in that wasn't
    /// selected: at each level on the way, the other folders and the files ("Photos\2024 and 12 files"), or "".</summary>
    static string ExtraIn(PickRoots pr, string path, string suggested, HashSet<string> covered, HashSet<string> selected)
    {
        var folders = new SortedSet<string>(PathUtil.Cmp);
        int fileCount = 0;
        var level = path;
        while (!PathUtil.Cmp.Equals(level, suggested) && level.Length < suggested.Length)
        {
            foreach (var (root, _) in pr.Roots)
            {
                var abs = Path.Combine(root, level);
                if (!Directory.Exists(abs)) continue;
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(abs))
                    {
                        var rel = PathUtil.JoinRel(level, Path.GetFileName(dir));
                        if (!covered.Contains(rel) && !pr.Ignored(root, rel, true)) folders.Add(rel);
                    }
                    foreach (var f in Directory.EnumerateFiles(abs))
                    {
                        var rel = PathUtil.JoinRel(level, Path.GetFileName(f));
                        if (!selected.Contains(rel) && !pr.Ignored(root, rel, false)) fileCount++;
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
            }
            // one level further down towards the suggestion
            var rest = suggested[(level.Length + 1)..];
            var next = rest.Split('\\')[0];
            level = PathUtil.JoinRel(level, next);
        }
        var parts = new List<string>();
        if (folders.Count > 0) parts.Add(string.Join(", ", folders.Take(3)) + (folders.Count > 3 ? $" and {folders.Count - 3} more folders" : ""));
        if (fileCount > 0) parts.Add(Ui.N(fileCount, "file", "files"));
        return string.Join(" and ", parts);
    }

    /// <summary>"Photos\2025\Jan" and "Photos\2025\Feb" → "Photos\2025" ("" when the first folders differ).</summary>
    static string SharedFolder(string a, string b)
    {
        var x = PathUtil.CleanRel(a).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var y = PathUtil.CleanRel(b).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int n = 0;
        while (n < x.Length && n < y.Length && PathUtil.Cmp.Equals(x[n], y[n])) n++;
        return string.Join('\\', x.Take(n));
    }

    // ---------- Compare: right-click › add to ignored folders / files ----------

    const string CmpTempText = "Left out of this comparison on both sides (the folder pair it's in, or the download path), until the app closes. It's listed under Ignored folders and files… above the results.";
    const string CmpPermText = "Added to Settings › Ignored folders and files, and used for this comparison: for the download path its Compare (Download path) tick is on, for a folder pair it's also linked to that pair (Compare). Left out of comparing, backing up and restoring.";
    const string CmpPermFileText = "The files go into an ignore group in Settings (not the individual list), used for this comparison: for the download path its Compare (Download path) tick is on, for a folder pair it's linked to that pair (Compare).";
    const string NarrowNote = "Brought down to common folders: a folder takes the place of its subfolders only when everything in it was selected (or is already ignored), so nothing you didn't select is included. ↑ goes up anyway (up to the top folder; it's marked when that takes in more), ↺ goes back.";

    /// <summary>A Compare session's folders and rules, for bringing folders down to common ones.</summary>
    PickRoots CmpRoots(string key)
    {
        var res = _results.FirstOrDefault(r => CmpKey(r.Session.RecordId) == key);
        if (res == null) return new PickRoots(Array.Empty<(string, string)>(), (_, _, _) => false);
        var s = res.Session;
        var rules = RulesFor(s);
        var src = rules.WithRoot(s.SourceRoot);
        var dst = rules.WithRoot(s.TargetCompareRoot);
        var skip = TargetLocator.SkipFor(s.SourceRoot, s.TargetRoot);
        return new PickRoots(new[] { (s.SourceRoot, "the PC folder"), (s.TargetCompareRoot, "the backup") }, (root, rel, folder) =>
        {
            var rr = PathUtil.Cmp.Equals(root, s.SourceRoot) ? src : dst;
            if (folder && skip.Count > 0 && skip.Contains(PathUtil.Normalize(Path.Combine(root, rel)), PathUtil.Cmp)) return true;
            return folder ? rr.IgnoreFolder(rel) : rr.IgnoreFile(PathUtil.NameOf(rel), rel);
        });
    }

    async void CtxIgnore(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().ToList();
        var starts = rows.Select(r => (CmpKey(r.Result.Session.RecordId), _results.Count > 1 ? r.RecordName + ": " : "",
            r.Item.IsFolder ? r.Item.RelPath : PathUtil.ParentRel(r.Item.RelPath))).ToList();
        var selected = rows.SelectMany(r => r.Leaves).Where(l => !l.Item.IsFolder).Select(l => (CmpKey(l.Result.Session.RecordId), l.Item.RelPath));
        var items = FolderItems(starts, selected, CmpRoots);
        if (items.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "Files right in the compared folder have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnore("Add to ignored folders", "Left out on both sides. Nothing is deleted.",
            items, matchChoice: true, files: false, side: null, CmpTempText, CmpPermText, "Compare", NarrowNote);
        if (picked == null || picked.Picks.Count == 0) return;
        CompareAddIgnores(picked, files: false);
    }

    async void CtxIgnoreFile(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = ResultsGrid.SelectedItems.OfType<ResultRow>().Where(r => !r.Item.IsFolder).ToList();
        var seen = new HashSet<(string, string)>();
        var items = new List<IgnorePickItem>();
        foreach (var r in rows)
        {
            var key = CmpKey(r.Result.Session.RecordId);
            if (seen.Add((key, r.Item.RelPath.ToLowerInvariant())))
                items.Add(new IgnorePickItem { Key = key, Path = r.Item.RelPath, Who = _results.Count > 1 ? r.RecordName + ": " : "" });
        }
        if (items.Count == 0)
        {
            Win.ShowToast(ResultsGrid.SelectedItems.Count == 0 ? "Select a file first." : "Select a file row (for a folder, use Add to ignored folders).", error: true);
            return;
        }
        var picked = await AskIgnore("Add to ignored files", "Left out on both sides. Nothing is deleted.",
            items, matchChoice: true, files: true, side: null, CmpTempText, CmpPermFileText, "Compare");
        if (picked == null || picked.Picks.Count == 0) return;
        CompareAddIgnores(picked, files: true);
    }

    /// <summary>The record id behind a Compare session key ("…:cmp:download" → null).</summary>
    string? CmpRecordOf(string key)
    {
        var id = key[(key.LastIndexOf(':') + 1)..];
        return id == "download" ? null : id;
    }

    /// <summary>The group the picked files go into: a new one, or the chosen existing one (files already in it aren't
    /// added twice). Returns the group and how many files were new to it.</summary>
    (IgnoreGroup Group, int Added) FilesIntoGroup(IgnorePick picked)
    {
        var g = picked.GroupId != null ? _t.IgnoreGroups.First(x => x.Id == picked.GroupId) : null;
        if (g == null)
        {
            g = new IgnoreGroup { Name = picked.NewGroup!, Compare = false, Find = false };
            _t.IgnoreGroups.Add(g);
        }
        var have = new HashSet<string>(g.Files, PathUtil.Cmp);
        int added = 0;
        foreach (var (_, rule) in picked.Picks)
            if (have.Add(rule)) { g.Files.Add(rule); added++; }
        return (g, added);
    }

    /// <summary>Adds the right-click picks to this source's session list (temporary) or to Settings (permanent: folders
    /// as rules, files into a group; the download path's tick, or a link to the folder pair), then filters the
    /// comparison at once.</summary>
    void CompareAddIgnores(IgnorePick picked, bool files)
    {
        int before = _rows.Sum(r => r.Item.FileCount);
        string message;
        if (!picked.Permanent)
        {
            int added = 0;
            foreach (var grp in picked.Picks.GroupBy(p => p.Key))
            {
                var c = CmpIgnoresFor(grp.Key);
                var have = new HashSet<IgnoreSpec>(c.Typed);
                foreach (var (_, rule) in grp)
                    if (have.Add(new IgnoreSpec(rule, files))) { c.Typed.Add(new IgnoreSpec(rule, files)); added++; }
            }
            if (added == 0) { Win.ShowToast("Already ignored."); return; }
            message = "Ignoring in this result: " + Names(picked);
        }
        else if (files && !picked.Individual)
        {
            var (g, added) = FilesIntoGroup(picked);
            foreach (var key in picked.Picks.Select(p => p.Key).Distinct())
            {
                var rec = CmpRecordOf(key) is string id ? _t.Records.FirstOrDefault(x => x.Id == id) : null;
                if (rec == null) g.Compare = true;
                else IgnoreSets.SetLink(rec, true, g.Id, compare: true, find: IgnoreSets.LinkOf(rec, true, g.Id)?.Find ?? false);
            }
            message = $"Saved in the ignore group \"{g.Name}\": {Ui.N(added, "file", "files")}" + (added < picked.Picks.Count ? $" ({picked.Picks.Count - added} already in it)" : "");
        }
        else
        {
            var list = files ? _t.IgnoredFiles : _t.IgnoredFolders;
            var have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in list) have.TryAdd(x, x);
            var names = new List<string>();
            foreach (var (key, rule) in picked.Picks)
            {
                bool isNew = !have.TryGetValue(rule, out var stored);
                if (isNew) { list.Add(rule); have[rule] = stored = rule; }
                var rk = IgnoreSets.RuleKey(stored!, files);
                var rec = CmpRecordOf(key) is string id ? _t.Records.FirstOrDefault(x => x.Id == id) : null;
                bool used;
                if (rec == null)
                {
                    used = !isNew && IgnoreSets.UseOf(_t, stored!, files).Compare;
                    if (!used) IgnoreSets.SetUse(_t, stored!, files, compare: true);
                }
                else
                {
                    var link = IgnoreSets.LinkOf(rec, false, rk);
                    used = link?.Compare == true;
                    if (!used) IgnoreSets.SetLink(rec, false, rk, compare: true, find: link?.Find ?? false);
                }
                if (!used) names.Add(isNew ? rule : rule + " (already in Settings: now used here)");
            }
            if (names.Count == 0) { Win.ShowToast("Already ignored."); return; }
            message = "Saved in Settings: " + Shorten(names);
        }
        if (picked.Permanent) { Store.SaveTargets(); LoadIgnores(); LoadIgnoreGroups(); }
        ShowCmpIgnoreBox();
        ApplyAddedIgnores();
        int hidden = before - _rows.Sum(r => r.Item.FileCount);
        Win.ShowToast(message + (hidden > 0 ? $" · {Ui.N(hidden, "file", "files")} left out" : ""));
    }

    /// <summary>"a, b, c" or "a, b, c and 120 more".</summary>
    static string Shorten(IEnumerable<string> names)
    {
        var l = names.Distinct().ToList();
        return string.Join(", ", l.Take(5)) + (l.Count > 5 ? $" and {l.Count - 5:N0} more" : "");
    }
    static string Names(IgnorePick p) => Shorten(p.Picks.Select(x => x.Rule));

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

    // ---------- Find copies: right-click › Ignore in A / Ignore in B ----------

    void FindCtxIgnoreA(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: true);
    void FindCtxIgnoreB(object? s, RoutedEventArgs e) => _ = FindIgnore(sideA: false);
    void FindCtxIgnoreFileA(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: true);
    void FindCtxIgnoreFileB(object? s, RoutedEventArgs e) => _ = FindIgnoreFile(sideA: false);

    string FindWhoText => _findGrouped ? "each row's folder pair" : FindSource.Kind == "custom" ? "Custom" : "this folder pair";
    string FindTempText => $"Left out of the searches with {FindWhoText}, until the app closes. It's listed under Ignored folders and files….";
    string FindPermText => "Added to Settings › Ignored folders and files and used for this search on the side below: for Custom its Find copies (Custom) tick and side, for a folder pair that pair's own link and side (Settings' Find copies (Custom) stays off). Its Compare (Download path) tick is off.";
    string FindPermFileText => "The files go into an ignore group in Settings (not the individual list), used for this search on the side below: for Custom the group's Find copies (Custom) tick and side, for a folder pair that pair's own link and side. Its Compare (Download path) tick is off for a new group.";

    async Task FindIgnoreFile(bool sideA)
    {
        if (_busy) return;
        var rows = FindGrid.SelectedItems.OfType<FindRow>().ToList();
        var seen = new HashSet<(string, string)>();
        var items = new List<IgnorePickItem>();
        foreach (var r in rows)
        {
            var who = _findGrouped ? r.PairName + ": " : "";
            var paths = sideA ? new List<string> { r.Item.Query.RelPath } : r.Item.Locations;
            bool first = true;
            foreach (var path in paths)
            {
                if (seen.Add((r.IgnoreKey, path.ToLowerInvariant())))
                    items.Add(new IgnorePickItem { Key = r.IgnoreKey, Path = path, Who = who, IsChecked = first });
                first = false;
            }
        }
        if (items.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first." : "No copy was found for the selected rows.", error: true);
            return;
        }
        var picked = await AskIgnore(sideA ? "Ignore files in A" : "Ignore files in B", "Left out of the search on the side chosen below. Nothing is deleted.",
            items, matchChoice: true, files: true, side: sideA ? "A" : "B", FindTempText, FindPermFileText, "Find copies");
        if (picked == null || picked.Picks.Count == 0) return;
        await FindAddIgnores(picked, files: true);
    }

    /// <summary>A Find copies list's folders and rules for a side ("A", "B" or "AB": both, which warns when a folder
    /// isn't on one of them).</summary>
    PickRoots FindRoots(string key, string side)
    {
        var row = _findRows.FirstOrDefault(r => r.IgnoreKey == key);
        if (row == null || _root == null) return new PickRoots(Array.Empty<(string, string)>(), (_, _, _) => false);
        var rec = _findKeyRecord.GetValueOrDefault(key);
        var a = row.ARoot;
        var b = row.BRoot;
        var rulesA = FindRules(key, rec, true).WithRoot(a);
        var rulesB = FindRules(key, rec, false).WithRoot(b);
        var skip = TargetLocator.SkipFor(a, _root);
        bool bAtTargetRoot = PathUtil.Cmp.Equals(PathUtil.Normalize(b), PathUtil.Normalize(_root));
        var roots = new List<(string, string)>();
        if (side != "B") roots.Add((a, "Path A"));
        if (side != "A") roots.Add((b, "Path B"));
        return new PickRoots(roots, (r, rel, folder) =>
        {
            bool isA = PathUtil.Cmp.Equals(r, a);
            if (isA && folder && skip.Count > 0 && skip.Contains(PathUtil.Normalize(Path.Combine(r, rel)), PathUtil.Cmp)) return true;
            if (!isA && folder && bAtTargetRoot && !rel.Contains('\\') && IgnoreRules.TargetRootFolders.Contains(rel, PathUtil.Cmp)) return true;
            var rules = isA ? rulesA : rulesB;
            return folder ? rules.IgnoreFolder(rel) : rules.IgnoreFile(PathUtil.NameOf(rel), rel);
        }, WarnMissing: side == "AB");
    }

    /// <summary>The folder rows for a side. A: the rows' Path A folders; B: their copies' folders in Path B; both: the
    /// folder a row's A and B folders share, or where they differ, A's or B's (<paramref name="follow"/>).</summary>
    (List<IgnorePickItem> Items, bool Differing) FindFolderItems(List<FindRow> rows, string side, string follow)
    {
        var starts = new List<(string, string, string)>();
        var selected = new List<(string, string)>();
        bool differing = false;
        foreach (var r in rows)
        {
            var who = _findGrouped ? r.PairName + ": " : "";
            var fa = PathUtil.ParentRel(r.Item.Query.RelPath);
            if (side != "B") selected.Add((r.IgnoreKey, r.Item.Query.RelPath));
            if (side != "A") foreach (var loc in r.Item.Locations) selected.Add((r.IgnoreKey, loc));
            if (side == "A") { starts.Add((r.IgnoreKey, who, fa)); continue; }
            if (side == "B") { foreach (var loc in r.Item.Locations) starts.Add((r.IgnoreKey, who, PathUtil.ParentRel(loc))); continue; }
            if (r.Item.Locations.Count == 0) { starts.Add((r.IgnoreKey, who, fa)); continue; } // no copy: A's folders
            foreach (var loc in r.Item.Locations)
            {
                var fb = PathUtil.ParentRel(loc);
                var shared = SharedFolder(fa, fb);
                if (shared.Length > 0) { starts.Add((r.IgnoreKey, who, shared)); continue; }
                if (fa.Length == 0 && fb.Length == 0) continue;
                differing = true;
                starts.Add((r.IgnoreKey, who, follow == "B" ? fb : fa));
            }
        }
        return (FolderItems(starts, selected, k => FindRoots(k, side)), differing);
    }

    async Task FindIgnore(bool sideA)
    {
        if (_busy) return;
        var rows = FindGrid.SelectedItems.OfType<FindRow>().ToList();
        var (items, _) = FindFolderItems(rows, sideA ? "A" : "B", "A");
        if (items.Count == 0)
        {
            Win.ShowToast(rows.Count == 0 ? "Select a row first."
                : sideA ? "Files right in Path A have no folder to ignore."
                : rows.All(r => r.Item.Locations.Count == 0) ? "No copy was found for the selected rows." : "Copies right in Path B have no folder to ignore.", error: true);
            return;
        }
        var picked = await AskIgnore(sideA ? "Ignore in A" : "Ignore in B", "Left out of the search on the side chosen below. Nothing is deleted.",
            items, matchChoice: true, files: false, side: sideA ? "A" : "B", FindTempText, FindPermText, "Find copies", NarrowNote,
            rebuild: (side, follow) => FindFolderItems(rows, side, follow));
        if (picked == null || picked.Picks.Count == 0) return;
        await FindAddIgnores(picked, files: false);
    }

    /// <summary>Adds the right-click picks to this session's lists (temporary) or to Settings (permanent: folders as rules,
    /// files into a group; Custom's Find copies (Custom) tick and side, or the folder pair's own link and side), then
    /// updates the results.</summary>
    async Task FindAddIgnores(IgnorePick picked, bool files)
    {
        bool a = picked.Side != "B", b = picked.Side != "A";
        // already used there on another side: the side widens to cover this one too
        string Widen(bool wasOn, string old) => !wasOn ? picked.Side
            : (IgnoreSets.OnSide(old, true) || a) && (IgnoreSets.OnSide(old, false) || b) ? "AB" : IgnoreSets.CleanSide(old);
        Record? RecOf(string key) => _findKeyRecord.TryGetValue(key, out var rid) && rid != null ? _t.Records.FirstOrDefault(x => x.Id == rid) : null;
        string message;
        if (!picked.Permanent)
        {
            // one pass per list: read it once, add all, write it once
            foreach (var grp in picked.Picks.GroupBy(p => p.Key))
                foreach (var side in new[] { true, false })
                {
                    if (side ? !a : !b) continue;
                    var cur = IgnoreList(grp.Key, side, files);
                    var have = new HashSet<string>(cur, PathUtil.Cmp);
                    foreach (var (_, rule) in grp) if (have.Add(rule)) cur.Add(rule);
                    SetIgnoreList(grp.Key, side, cur, files);
                }
            message = "Ignoring in this search: " + Names(picked);
        }
        else if (files && !picked.Individual)
        {
            var (g, added) = FilesIntoGroup(picked);
            foreach (var key in picked.Picks.Select(p => p.Key).Distinct())
            {
                if (RecOf(key) is Record rec)
                {
                    var link = IgnoreSets.LinkOf(rec, true, g.Id);
                    IgnoreSets.SetLink(rec, true, g.Id, compare: link?.Compare ?? false, find: true, findSide: Widen(link?.Find == true, link?.FindSide ?? "A"));
                }
                else
                {
                    g.FindSide = Widen(g.Find, g.FindSide);
                    g.Find = true;
                }
            }
            message = $"Saved in the ignore group \"{g.Name}\": {Ui.N(added, "file", "files")}" + (added < picked.Picks.Count ? $" ({picked.Picks.Count - added} already in it)" : "");
        }
        else
        {
            var list = files ? _t.IgnoredFiles : _t.IgnoredFolders;
            var have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in list) have.TryAdd(x, x);
            var names = new List<string>();
            foreach (var (key, rule) in picked.Picks)
            {
                bool isNew = !have.TryGetValue(rule, out var stored);
                var rec = RecOf(key);
                if (isNew)
                {
                    list.Add(rule);
                    have[rule] = stored = rule;
                    IgnoreSets.SetUse(_t, rule, files, compare: false, find: rec == null, findSide: rec == null ? picked.Side : "A");
                }
                else if (rec == null)
                {
                    var use = IgnoreSets.UseOf(_t, stored!, files);
                    IgnoreSets.SetUse(_t, stored!, files, find: true, findSide: Widen(use.Find, use.FindSide));
                }
                if (rec != null)
                {
                    // a folder pair: its own link and side; Settings' Custom tick and side stay as they are
                    var rk = IgnoreSets.RuleKey(stored!, files);
                    var link = IgnoreSets.LinkOf(rec, false, rk);
                    IgnoreSets.SetLink(rec, false, rk, compare: link?.Compare ?? false, find: true, findSide: Widen(link?.Find == true, link?.FindSide ?? "A"));
                }
                names.Add(isNew ? rule : rule + " (already in Settings: now used here)");
            }
            message = "Saved in Settings: " + Shorten(names);
        }
        if (picked.Permanent) { Store.SaveTargets(); LoadIgnores(); LoadIgnoreGroups(); }
        ShowIgnoreBoxes(FindSource);
        Win.ShowToast(message + $" ({(a && b ? "A + B" : a ? "A" : "B")})");
        await AfterFindIgnoreChange(new IgnoreChange(a, b, false), picked.Picks.Select(p => p.Key).Distinct());
    }
}
