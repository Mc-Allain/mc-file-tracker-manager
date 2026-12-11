using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Compare & back up › "Ignored folders and files… (n)": one-off ignore rules for the compared source (the
/// download path, or each folder pair), typed or added from Settings, until the app closes. Both sides.</summary>
public partial class TargetView
{
    sealed record CmpSource(string Key, string Name, string? RecordId);

    List<CmpSource> CmpSourcesFor(SourceOption? o)
    {
        if (o == null) return new();
        if (o.Kind == "download") return new() { new CmpSource(CmpKey(null), "Download path", null) };
        var recs = o.Kind == "record"
            ? _t.Records.Where(r => r.Id == o.Id)
            : (_t.Presets.FirstOrDefault(p => p.Id == o.Id)?.RecordIds ?? new()).Select(id => _t.Records.FirstOrDefault(r => r.Id == id)).Where(r => r != null).Cast<Record>();
        return recs.Select(r => new CmpSource(CmpKey(r.Id), r.Name, r.Id)).ToList();
    }

    /// <summary>This session's extra rules for a compared source.</summary>
    IEnumerable<IgnoreSpec> CmpSessionSpecs(string? recordId)
    {
        var c = CmpIgnoresFor(CmpKey(recordId));
        return c.Typed.Concat(c.Refs.SelectMany(RefSpecs));
    }

    /// <summary>The one line above the results: a button with the count, and what's ignored.</summary>
    void ShowCmpIgnoreBox()
    {
        if (CmpIgnoreGroup == null) return;
        CmpIgnoreGroup.Children.Clear();
        var sources = CmpSourcesFor(SourceBox.SelectedItem as SourceOption);
        if (sources.Count == 0) return;
        bool many = sources.Count > 1;
        int n = sources.Sum(s => CmpIgnoresFor(s.Key).Count);
        var parts = new List<string>();
        foreach (var s in sources)
        {
            var uses = IgnoreSets.Describe(_t, _t.Records.FirstOrDefault(r => r.Id == s.RecordId), find: false);
            var c = CmpIgnoresFor(s.Key);
            var session = string.Join(", ", c.Typed.Select(x => x.Rule + (x.Within.Length > 0 ? $" (within {x.Within})" : "")).Concat(c.Refs.Select(RefLabel)));
            var bits = new[] { uses.Length > 0 ? (s.RecordId == null ? "From Settings: " : "Uses: ") + uses : "", session.Length > 0 ? "This session: " + session : "" }.Where(x => x.Length > 0).ToList();
            if (bits.Count > 0) parts.Add((many ? s.Name + ": " : "") + string.Join(" · ", bits));
        }
        var summary = parts.Count == 0 ? "Nothing ignored (besides the built-in rules)." : string.Join("  ·  ", parts);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var btn = Ui.Button($"Ignored folders and files… ({n})", "ghost", async (_, _) => await CompareIgnoreDialog(CmpSourcesFor(SourceBox.SelectedItem as SourceOption)));
        btn.Name = "CmpIgnoreDialogBtn";
        btn.Tag = "lock";
        ToolTip.SetTip(btn, "One-off folders and files to leave out of this comparison (both sides), until the app closes");
        row.Children.Add(btn);
        var text = Ui.Text(summary, "muted", "small");
        text.Name = "CmpIgnoreSummary";
        text.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        text.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        text.MaxWidth = 900;
        text.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(text, string.Join("\n", parts));
        row.Children.Add(text);
        CmpIgnoreGroup.Children.Add(row);
    }

    /// <param name="title">another tab's own dialog (Check duplicates), with its <paramref name="intro"/>, what's greyed
    /// in "+ Add from Settings" (<paramref name="settingsUse"/>: why, or null) and what happens after closing
    /// (<paramref name="after"/>: added, removed); by default Compare's</param>
    async Task CompareIgnoreDialog(List<CmpSource> sources, string? title = null, string? intro = null,
        Func<bool, string, string?>? settingsUse = null, Func<bool, bool, Task>? after = null)
    {
        if (_busy || sources.Count == 0) return;
        bool many = sources.Count > 1, added = false, removed = false;
        var d = new DialogWindow(title ?? "Ignored folders and files for Compare", 760);
        d.Body.Children.Add(Ui.Text(intro ?? ((many ? "Left out of this comparison, per folder pair, " : "Left out of this comparison, ")
            + "on both sides, until the app closes. Added to what the " + (many ? "folder pairs use" : sources[0].RecordId == null ? "Settings ticks (Compare (Download path)) give" : "folder pair uses")
            + ". Backing up follows the comparison, so these aren't backed up either."), "muted"));
        var table = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Stretch, Name = "CmpIgnTable" };
        table.Bind(Border.BorderBrushProperty, table.GetResourceObservable("Line"));
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 380, Content = table });
        Action refreshPicker = () => { };
        var cols = many ? ColumnSet.For("cmp-ignores-pairs", new double[] { 140, 70, 240, 170, 44 }, 2) : ColumnSet.For("cmp-ignores", new double[] { 70, 240, 170, 44 }, 1);

        void Rebuild()
        {
            cols.Begin();
            var rows = new StackPanel();
            int i = 0;
            Control Row(int? idx, string pair, string type, string rule, string within, Action? remove)
            {
                var grid = idx == null ? cols.Header(30) : cols.Row(30);
                int c = 0;
                var cells = (many ? new[] { pair } : Array.Empty<string>()).Concat(new[] { type, rule, within });
                foreach (var text in cells)
                {
                    var t = Ui.Text(text, idx == null ? new[] { "small" } : c == (many ? 2 : 1) ? new[] { "mono" } : within == text && text.StartsWith('(') ? new[] { "muted" } : Array.Empty<string>());
                    t.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                    t.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                    t.VerticalAlignment = VerticalAlignment.Center;
                    t.Margin = new Thickness(10, 0, 6, 0);
                    if (idx == null) t.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                    ToolTip.SetTip(t, text);
                    Grid.SetColumn(t, c++);
                    grid.Children.Add(t);
                }
                if (remove != null)
                {
                    var rm = Ui.Button("✕", "plain small danger", (_, _) => remove());
                    rm.Tag = $"cmp-ign-remove:{type}:{rule}";
                    ToolTip.SetTip(rm, $"Stop ignoring {rule} in this comparison");
                    Grid.SetColumn(rm, c);
                    grid.Children.Add(rm);
                }
                var border = new Border { Child = grid };
                border.Bind(Border.BackgroundProperty, border.GetResourceObservable(idx == null || idx % 2 == 1 ? "Panel2" : "Panel"));
                return border;
            }
            rows.Children.Add(Row(null, "Folder pair", "Type", "Rule", "Within", null));
            foreach (var s in sources)
            {
                var c = CmpIgnoresFor(s.Key);
                foreach (var spec in c.Typed.ToList())
                    rows.Children.Add(Row(i++, s.Name, spec.File ? "File" : "Folder", spec.Rule, spec.Within.Length > 0 ? spec.Within : "(anywhere)", () =>
                    {
                        c.Typed.Remove(spec);
                        removed = true;
                        Rebuild();
                        refreshPicker();
                    }));
                foreach (var r in c.Refs.ToList())
                    rows.Children.Add(Row(i++, s.Name, r.Group ? "Group" : "Rule", RefLabel(r), "(from Settings)", () =>
                    {
                        c.Refs.Remove(r);
                        removed = true;
                        Rebuild();
                        refreshPicker();
                    }));
            }
            if (i == 0)
            {
                var none = Ui.Text("Nothing added for this comparison yet. Add a folder or file below, or from Settings.", "muted");
                none.Margin = new Thickness(10, 8);
                rows.Children.Add(none);
            }
            table.Child = cols.Wrap(rows);
        }
        Rebuild();

        // typed: (folder pair), folder or file, rule, Within
        var add = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        add.Bind(Border.BackgroundProperty, add.GetResourceObservable("Panel2"));
        var form = new StackPanel { Spacing = 8 };
        var pairBox = new ComboBox { ItemsSource = sources.Select(s => s.Name).ToList(), SelectedIndex = 0, MinWidth = 220, Name = "CmpIgnPair", IsVisible = many };
        var kindFolder = new RadioButton { GroupName = "cmpkind", Content = "Folder", IsChecked = true, Name = "CmpIgnKindFolder" };
        var kindFile = new RadioButton { GroupName = "cmpkind", Content = "File", Name = "CmpIgnKindFile" };
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ui.Text("+ Add", "h"), pairBox, kindFolder, kindFile } });
        var nameBox = new TextBox { Watermark = "e.g. node_modules, Projects\\old, *.tmp or \\notes.txt", Name = "CmpIgnName" };
        nameBox.Classes.Add("mono");
        var withinBox = new TextBox { Watermark = "Within (optional), e.g. Documents; Videos", Name = "CmpIgnWithin", Width = 230 };
        ToolTip.SetTip(withinBox, WithinTip);
        var err = Ui.Err("");
        err.IsVisible = false;
        CmpSource Source() => sources[Math.Max(0, pairBox.SelectedIndex)];
        void AddNow()
        {
            bool file = kindFile.IsChecked == true;
            var rule = IgnoreRules.Clean(nameBox.Text);
            var e = IgnoreRules.Validate(rule);
            if (e != null && file) e = e.Replace("folder", "file");
            e ??= IgnoreRules.ValidateWithin(withinBox.Text);
            var c = CmpIgnoresFor(Source().Key);
            var spec = new IgnoreSpec(rule, file, IgnoreRules.CleanWithin(withinBox.Text));
            if (e == null && c.Typed.Contains(spec)) e = "That's already in the list.";
            ((TextBlock)err.Child!).Text = e ?? "";
            err.IsVisible = e != null;
            if (e != null) return;
            c.Typed.Add(spec);
            added = true;
            nameBox.Text = "";
            withinBox.Text = "";
            Rebuild();
        }
        nameBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; AddNow(); } };
        var addBtn = Ui.Button("Add", "accent", (_, _) => AddNow());
        addBtn.Name = "CmpIgnAdd";
        var r2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        r2.Children.Add(nameBox);
        Grid.SetColumn(withinBox, 1); r2.Children.Add(withinBox);
        Grid.SetColumn(addBtn, 2); r2.Children.Add(addBtn);
        form.Children.Add(r2);
        var withinErr = WithinError("CmpIgnWithinErr");
        form.Children.Add(withinErr);
        LiveWithinCheck(withinBox, withinErr);
        form.Children.Add(Ui.Text(WithinHint, "muted", "small"));
        form.Children.Add(err);
        add.Child = form;
        d.Body.Children.Add(add);

        // from Settings: greyed when this source already uses it (Settings ticks for the download path, the pair's own ticks), or it's added
        var (pickerView, pickerRefresh) = SettingsPicker((group, key) =>
        {
            var s = Source();
            if (CmpIgnoresFor(s.Key).Refs.Any(r => r.Group == group && r.Key == key)) return "already added";
            if (settingsUse != null) return settingsUse(group, key);
            var rec = _t.Records.FirstOrDefault(r => r.Id == s.RecordId);
            if (rec == null)
            {
                bool on = group ? _t.IgnoreGroups.FirstOrDefault(g => g.Id == key)?.Compare == true
                                : IgnoreSets.UseOf(_t, key[(key.StartsWith("file:") ? 5 : 7)..], key.StartsWith("file:")).Compare;
                return on ? "ticked Compare (Download path) in Settings" : null;
            }
            return IgnoreSets.LinkOf(rec, group, key) is { Compare: true } ? "this folder pair already uses it" : null;
        }, (chosen, _, _) =>
        {
            var c = CmpIgnoresFor(Source().Key);
            foreach (var (group, key) in chosen) c.Refs.Add(new SessionRef { Group = group, Key = key });
            added = true;
            Rebuild();
        }, sides: false);
        refreshPicker = pickerRefresh;
        pairBox.SelectionChanged += (_, _) => pickerRefresh();
        d.Body.Children.Add(pickerView);
        d.AddButton("Close", "accent", () => d.Close(), isCancel: true);
        await d.ShowDialog(Win);

        if (after != null) { await after(added, removed); return; }
        // the comparison follows: fewer ignored = compare again; more = filtered at once
        if (removed)
        {
            if (_results.Count > 0 && _currentSource != null) await RunCompare(_currentSource, keep: true);
            else if (Tree.ItemsSource != null) LoadTree();
        }
        else if (added) ApplyAddedIgnores();
        ShowCmpIgnoreBox();
    }
}
