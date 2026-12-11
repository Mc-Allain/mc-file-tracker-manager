using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Find copies › Back up ticked…: copies the ticked Not found files into Path B (a folder inside it may be
/// chosen as the base, per folder pair), keeping their folders from Path A or putting them directly in that folder.</summary>
public partial class TargetView
{
    async void FindBackupClick(object? s, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        var ticked = FindTicked;
        if (ticked.Count == 0) { await Dialogs.Message(Win, "Nothing ticked", "Tick the Not found files to back up first (or use Tick all shown)."); return; }
        var root = _root;

        // one base folder per Path B (each folder pair has its own); it starts as Path B itself
        var groups = ticked.GroupBy(r => (r.PairName, r.BRel)).OrderBy(g => g.Key.PairName).ToList();
        var bases = groups.ToDictionary(g => g.Key, g => PathUtil.CleanRel(g.Key.BRel));

        var d = new DialogWindow("Back up Not found files", 760);
        d.Body.Children.Add(Ui.Text($"Copy {Ui.N(ticked.Count, "file", "files")} ({PathUtil.FormatBytes(ticked.Sum(r => r.Item.Query.Size))}) into \"{_t.Label}\". "
            + "They go under the folder below, inside Path B. Copies are checked, and nothing in the target is overwritten.", "muted"));

        // where: per folder pair (or Custom), with Change…
        Action refreshLater = () => { };
        var where = new StackPanel { Spacing = 6 };
        string Shown(string sub) => sub.Length == 0 ? root : Path.Combine(root, sub);
        foreach (var g in groups)
        {
            var key = g.Key;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            var label = Ui.Text((key.PairName.Length > 0 ? key.PairName : "Path B") + $" ({g.Count():N0}):", "small");
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            var path = Ui.Mono(Shown(bases[key]));
            path.Name = "FindBackupBase";
            path.VerticalAlignment = VerticalAlignment.Center;
            path.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            Grid.SetColumn(path, 1);
            row.Children.Add(path);
            var change = Ui.Button("Change…", "ghost small", async (_, _) =>
            {
                var bAbs = Shown(PathUtil.CleanRel(key.BRel));
                var picked = await Dialogs.PickFolder(Win, "Back up into which folder inside Path B?", Directory.Exists(Shown(bases[key])) ? Shown(bases[key]) : bAbs);
                if (picked == null) return;
                if (!PathUtil.IsSameOrInside(picked, bAbs)) { Win.ShowToast("Pick Path B or a folder inside it.", error: true); return; }
                var rel = PathUtil.CleanRel(Path.GetRelativePath(PathUtil.Normalize(root), PathUtil.Normalize(picked)));
                if (rel == ".") rel = "";
                if (rel.Length > 0 && TargetLocator.CheckSubPath(rel) is string bad) { Win.ShowToast(bad, error: true); return; }
                bases[key] = rel;
                path.Text = Shown(rel);
                refreshLater();
            });
            Grid.SetColumn(change, 2);
            row.Children.Add(change);
            where.Children.Add(row);
        }
        d.Body.Children.Add(Ui.Text("Back up into", "h"));
        d.Body.Children.Add(where);

        d.Body.Children.Add(Ui.Text("Folders", "h"));
        var keep = new RadioButton { GroupName = "fbmode", IsChecked = true, Name = "FbKeepFolders", Content = "Keep the folders from Path A (e.g. 2025\\trip\\img.jpg → <folder>\\2025\\trip\\img.jpg)" };
        var flat = new RadioButton { GroupName = "fbmode", Name = "FbFlat", Content = "Put the files directly in the folder, without their folders" };
        d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { keep, flat } });

        var warn = new Border { Name = "FbClashWarn", IsVisible = false };
        warn.Classes.Add("warnbox");
        var warnText = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        warn.Child = warnText;
        d.Body.Children.Add(warn);
        var space = Ui.Text("", "muted", "small");
        d.Body.Children.Add(space);
        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        var listHost = new ContentControl();
        d.Body.Children.Add(listHost);

        FindBackupPlan plan = new();
        Button? goBtn = null;
        void Refresh()
        {
            var items = ticked.Select(r => new FindBackupItem(r.ARoot, r.Item.Query.RelPath, r.Item.Query.Size, root, bases[(r.PairName, r.BRel)])).ToList();
            plan = FindBackup.Plan(items, flat.IsChecked == true);
            if (plan.Clashes.Count > 0)
            {
                warnText.Text = $"{Ui.N(plan.Clashes.Count, "file name is", "file names are")} used more than once. Without their folders, these would land in the same place:\n"
                    + string.Join("\n", plan.Clashes.Take(30).Select(c => $"   {c.Name}:  {string.Join(", ", c.Folders)}"))
                    + (plan.Clashes.Count > 30 ? $"\n   … and {plan.Clashes.Count - 30:N0} more" : "")
                    + $"\nThe later ones get a new name, e.g. {Example(plan)}. To keep them apart by folder instead, choose \"Keep the folders from Path A\".";
                warn.IsVisible = true;
            }
            else if (plan.Renamed.Count > 0)
            {
                warnText.Text = $"{Ui.N(plan.Renamed.Count, "file gets", "files get")} a new name, because a file with that name is already there (it's kept as it is).";
                warn.IsVisible = true;
            }
            else warn.IsVisible = false;
            long after = BackupEngine.SpaceAfter(root, plan.Files);
            var vol = VolumeInfo.ForPath(root);
            space.Text = $"Space needed: {PathUtil.FormatBytes(plan.Files.Sum(f => f.Size))} · free now: {PathUtil.FormatBytes(vol?.FreeBytes ?? 0)}";
            err.IsVisible = after < 0;
            if (after < 0) ((TextBlock)err.Child!).Text = $"Not enough free space on the target. Untick about {PathUtil.FormatBytes(-after)} of files, or free up space on the drive.";
            var renamed = plan.Renamed.Select(x => x.From).ToHashSet(PathUtil.Cmp);
            listHost.Content = Ui.List(plan.Files.Take(3000).Select(f => $"{PathUtil.FormatBytes(f.Size),10}  {f.RelPath}  →  {f.TargetRel}{(renamed.Contains(f.RelPath) ? "   (new name)" : "")}")
                .Concat(plan.Files.Count > 3000 ? new[] { $"… and {plan.Files.Count - 3000:N0} more" } : Array.Empty<string>()), 220);
            if (goBtn != null) goBtn.IsEnabled = after >= 0;
        }
        refreshLater = Refresh;
        keep.IsCheckedChanged += (_, _) => Refresh();
        flat.IsCheckedChanged += (_, _) => Refresh();

        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        goBtn = d.AddButton("Back up " + Ui.N(ticked.Count, "file", "files"), "go", () => { go = true; d.Close(); }, isDefault: true);
        Refresh();
        await d.ShowDialog(Win);
        if (!go) return;

        var files = plan.Files;
        var bySource = new Dictionary<string, FindRow>(PathUtil.Cmp);
        foreach (var r in ticked) bySource[Path.Combine(r.ARoot, r.Item.Query.RelPath)] = r;
        var report = await RunBackup(files, $"Back up Not found · {FindSource.Display}");
        if (report == null) return;
        // the files that made it are marked "Backed up ✓" with where they went
        var done = report.Copied.Concat(report.Replaced).ToHashSet(PathUtil.Cmp);
        foreach (var f in files)
            if (done.Contains(f.TargetRel) && bySource.TryGetValue(f.SourcePath, out var row)) row.BackedUpTo = f.TargetRel;
        RebuildFind();
    }

    static string Example(FindBackupPlan plan)
    {
        var r = plan.Renamed.FirstOrDefault();
        return r.To == null ? "name (2).jpg" : PathUtil.NameOf(r.To);
    }
}
