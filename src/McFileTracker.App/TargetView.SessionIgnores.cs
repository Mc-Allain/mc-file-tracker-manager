using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A rule or group from Settings added to this session's ignore lists (Find copies or Compare), by reference:
/// a group brings its rules, a rule its Within. In Find copies it applies to Path A, Path B or both.</summary>
public sealed class SessionRef
{
    public bool Group { get; init; }
    /// <summary>A rule's key ("folder:rule" / "file:rule") or a group's id.</summary>
    public string Key { get; init; } = "";
    public bool A { get; set; } = true;
    public bool B { get; set; } = true;
}

/// <summary>Compare's one-off ignore lists for a source (the download path or a folder pair), until the app closes.</summary>
public sealed class CompareSessionIgnores
{
    public List<IgnoreSpec> Typed { get; } = new();
    public List<SessionRef> Refs { get; } = new();
    public int Count => Typed.Count + Refs.Count;
}

/// <summary>Session ignore lists shared by Find copies and Compare: references to Settings' rules and groups, and the
/// "+ Add from Settings" picker (already-used ones greyed out).</summary>
public partial class TargetView
{
    /// <summary>Find copies: Settings rules and groups added to a folder pair's (or Custom's) lists, by the same keys.</summary>
    static readonly Dictionary<string, List<SessionRef>> FindRefs = new();
    /// <summary>Compare: per source ("targetId:cmp:download" or ":cmp:recordId").</summary>
    static readonly Dictionary<string, CompareSessionIgnores> CmpIgnores = new();

    List<SessionRef> FindRefsFor(string key) => FindRefs.TryGetValue(key, out var l) ? l : FindRefs[key] = new();
    string CmpKey(string? recordId) => $"{_t.Id}:cmp:{recordId ?? "download"}";
    CompareSessionIgnores CmpIgnoresFor(string key) => CmpIgnores.TryGetValue(key, out var c) ? c : CmpIgnores[key] = new();

    /// <summary>The rules a reference stands for (nothing when the rule or group was deleted since).</summary>
    IEnumerable<IgnoreSpec> RefSpecs(SessionRef r)
    {
        if (r.Group)
        {
            var g = _t.IgnoreGroups.FirstOrDefault(x => x.Id == r.Key);
            if (g == null) yield break;
            foreach (var f in g.Folders) yield return new IgnoreSpec(f, false, IgnoreSets.EffectiveWithin(g, f, false));
            foreach (var f in g.Files) yield return new IgnoreSpec(f, true, IgnoreSets.EffectiveWithin(g, f, true));
            yield break;
        }
        bool file = r.Key.StartsWith("file:");
        var rule = r.Key[(file ? 5 : 7)..];
        if ((file ? _t.IgnoredFiles : _t.IgnoredFolders).Contains(rule))
            yield return new IgnoreSpec(rule, file, IgnoreSets.UseOf(_t, rule, file).Within);
    }

    /// <summary>"Dev junk (group)" or "node_modules (within Docs)".</summary>
    string RefLabel(SessionRef r)
    {
        if (r.Group) return (_t.IgnoreGroups.FirstOrDefault(x => x.Id == r.Key)?.Name ?? "(deleted group)") + " (group)";
        bool file = r.Key.StartsWith("file:");
        var rule = r.Key[(file ? 5 : 7)..];
        var w = IgnoreSets.UseOf(_t, rule, file).Within;
        return rule + (w.Length > 0 ? $" (within {w})" : "");
    }

    /// <summary>"+ Add from Settings": every rule and group of Settings with a tick; <paramref name="greyed"/> ones (already
    /// used, or already added) can't be ticked. With sides, A / B / Both (default Both). <paramref name="add"/> gets the
    /// ticked ones and the sides; the returned refresh redraws the list (e.g. when another folder pair is picked).</summary>
    (Control View, Action Refresh) SettingsPicker(Func<bool, string, string?> greyed, Action<List<(bool Group, string Key)>, bool, bool> add, bool sides)
    {
        var box = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(8), Name = "FromSettings" };
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("Panel2"));
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Ui.Text("+ Add from Settings", "h"));
        panel.Children.Add(Ui.Text("Rules and groups from Settings › Ignored folders and files, for this session (they keep their Within; a group brings all its rules). Greyed out: already used here, or already added.", "muted", "small"));
        var list = new StackPanel { Spacing = 2 };
        panel.Children.Add(new ScrollViewer { MaxHeight = 180, Content = list });
        RadioButton? sideA = null, sideB = null;
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (sides)
        {
            sideA = new RadioButton { GroupName = "fromside", Content = "A (PC side)", Name = "FromSideA" };
            sideB = new RadioButton { GroupName = "fromside", Content = "B (target side)", Name = "FromSideB" };
            var both = new RadioButton { GroupName = "fromside", Content = "Both", IsChecked = true, Name = "FromSideBoth" };
            var l = Ui.Text("Side:", "muted");
            l.VerticalAlignment = VerticalAlignment.Center;
            bottom.Children.Add(l);
            bottom.Children.Add(both);
            bottom.Children.Add(sideA);
            bottom.Children.Add(sideB);
        }
        var addBtn = Ui.Button("Add ticked", "accent", (_, _) => { });
        addBtn.Name = "FromSettingsAdd";
        bottom.Children.Insert(0, addBtn);
        panel.Children.Add(bottom);
        box.Child = panel;

        var picks = new List<(bool Group, string Key, CheckBox Box)>();
        void Refresh()
        {
            list.Children.Clear();
            picks.Clear();
            void Item(bool group, string key, string text, string tag)
            {
                var why = greyed(group, key);
                var b = new CheckBox { Content = Ui.Label(text + (why != null ? "   — " + why : "")), IsEnabled = why == null, Tag = "from-settings:" + tag };
                picks.Add((group, key, b));
                list.Children.Add(b);
            }
            foreach (var r in _t.IgnoredFolders)
                Item(false, IgnoreSets.FolderKey(r), $"Folder   {r}{(IgnoreSets.UseOf(_t, r, false).Within is { Length: > 0 } w ? "   (within " + w + ")" : "")}", "folder:" + r);
            foreach (var r in _t.IgnoredFiles)
                Item(false, IgnoreSets.FileKey(r), $"File   {r}{(IgnoreSets.UseOf(_t, r, true).Within is { Length: > 0 } w ? "   (within " + w + ")" : "")}", "file:" + r);
            foreach (var g in _t.IgnoreGroups)
                Item(true, g.Id, $"Group   {g.Name}   ({GroupSummary(g)})", "group:" + g.Name);
            if (picks.Count == 0) list.Children.Add(Ui.Text("Settings has no rules or groups yet.", "muted", "small"));
            addBtn.IsEnabled = picks.Any(p => p.Box.IsEnabled);
        }
        addBtn.Click += (_, _) =>
        {
            var chosen = picks.Where(p => p.Box.IsEnabled && p.Box.IsChecked == true).Select(p => (p.Group, p.Key)).ToList();
            if (chosen.Count == 0) { Win.ShowToast("Tick the rules or groups to add.", error: true); return; }
            bool a = sideB?.IsChecked != true, b = sideA?.IsChecked != true;
            add(chosen, a, b);
            Refresh();
        };
        Refresh();
        return (box, Refresh);
    }
}
