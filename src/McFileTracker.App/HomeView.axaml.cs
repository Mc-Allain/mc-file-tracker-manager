using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using McFileTracker.Core;
using Path = System.IO.Path;

namespace McFileTracker.App;

public partial class HomeView : UserControl, IPage
{
    DataStore Store => App.Instance.Store;
    static MainWindow Win => MainWindow.Current!;

    public HomeView()
    {
        InitializeComponent();
        Build(Win.Volumes);
    }

    public bool IsBusy => false;
    public void CancelWork() { }
    public string? DropBlockedReason => "Open a target first: dropped files are copied into that target's download path.";
    public Task DropAsync(IReadOnlyList<string> paths) => Task.CompletedTask;
    public void OnDrivesChanged(IReadOnlyList<VolumeInfo> volumes) => Build(volumes);

    public bool HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.F5) { _ = Win.RefreshDrivesNow(); return true; }
        return false;
    }

    async void RefreshClick(object? s, RoutedEventArgs e) => await Win.RefreshDrivesNow();

    void Build(IReadOnlyList<VolumeInfo> volumes)
    {
        Cards.Children.Clear();
        Empty.IsVisible = Store.Targets.Count == 0;
        foreach (var t in Store.Targets.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
            Cards.Children.Add(Card(t, volumes));
    }

    Control Card(Target t, IReadOnlyList<VolumeInfo> volumes)
    {
        var root = TargetLocator.FindRoot(t, volumes);
        var state = TargetLocator.GetState(t, volumes, root);
        var vol = volumes.FirstOrDefault(v => v.Serial == t.VolumeSerial);
        if (root != null) t.LastKnownPath = root;

        var stack = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        var dot = new Ellipse();
        dot.Classes.Add("dot");
        dot.Classes.Add(state == TargetLocator.State.Connected ? "on" : state == TargetLocator.State.FolderMissing ? "warn" : "off");
        ToolTip.SetTip(dot, state switch { TargetLocator.State.Connected => "Connected", TargetLocator.State.FolderMissing => "Drive connected, folder missing", _ => "Not connected" });
        head.Children.Add(dot);
        var name = Ui.Text(t.Label, "h");
        name.FontSize = 15;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        Grid.SetColumn(name, 1);
        head.Children.Add(name);
        var chip = Ui.Chip(t.Kind == TargetKind.Drive ? "Drive" : "Folder");
        Grid.SetColumn(chip, 2);
        head.Children.Add(chip);
        var more = new Button { Content = "⋯", Padding = new Thickness(8, 0) };
        more.Classes.Add("plain");
        ToolTip.SetTip(more, "More");
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("Rename…", async () => await Rename(t)));
        menu.Items.Add(MenuItem("Re-link to a folder…", async () => await Relink(t)));
        if (root != null) menu.Items.Add(MenuItem("Open in Explorer", () => { MainWindow.OpenInExplorer(root); return Task.CompletedTask; }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Remove from app…", async () => await Remove(t)));
        more.Flyout = menu;
        Grid.SetColumn(more, 3);
        head.Children.Add(more);
        stack.Children.Add(head);

        var path = Ui.Text(root ?? t.LastKnownPath, "mono", "muted");
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.TextWrapping = TextWrapping.NoWrap;
        stack.Children.Add(path);

        if (vol != null)
        {
            var label = vol.VolumeLabel.Length > 0 ? $"{vol.VolumeLabel} · " : "";
            stack.Children.Add(Ui.Text($"{label}{vol.Format} · {PathUtil.FormatBytes(vol.FreeBytes)} free of {PathUtil.FormatBytes(vol.TotalBytes)}", "small"));
            double used = vol.TotalBytes > 0 ? 100.0 * (vol.TotalBytes - vol.FreeBytes) / vol.TotalBytes : 0;
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = used, Height = 6, MinHeight = 6 };
            if (used > 90) bar.Foreground = Ui.Brush("Danger");
            ToolTip.SetTip(bar, $"{used:0}% used");
            stack.Children.Add(bar);
        }
        if (state == TargetLocator.State.NotConnected)
            stack.Children.Add(Ui.Warn("Not connected. Plug in the drive; it's found by itself, whatever letter it gets."));
        else if (state == TargetLocator.State.FolderMissing)
            stack.Children.Add(Ui.Warn("The drive is connected but this folder is gone. Use ⋯ › Re-link if it was moved or renamed."));

        var meta = Ui.Text(t.LastBackupUtc is DateTime lb ? $"Last backup: {PathUtil.Ago(lb)}" : "No backup yet", "muted", "small");
        ToolTip.SetTip(meta, t.LastBackupUtc?.ToLocalTime().ToString("f"));
        stack.Children.Add(meta);
        stack.Children.Add(Ui.Text(string.IsNullOrEmpty(t.DownloadPath) ? "Download path: not set" : $"Download path: {t.DownloadPath}", "muted", "small"));
        var missing = TargetTransfer.MissingPcFolders(t);
        if (missing.Count > 0)
        {
            var w = Ui.Warn($"{Ui.N(missing.Count, "PC folder", "PC folders")} not found on this PC. Open the target to pick {(missing.Count == 1 ? "it" : "them")} again.");
            ToolTip.SetTip(w, string.Join("\n", missing));
            stack.Children.Add(w);
        }

        var card = new Border { Width = 340, Padding = new Thickness(14), Margin = new Thickness(0, 0, 14, 14), Child = stack };
        card.Classes.Add("card");
        card.Classes.Add("target-card");
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (e.Source is Visual v && (v.FindAncestorOfType<Button>(true) != null)) return;
            Win.ShowTarget(t);
        };
        return card;
    }

    static MenuItem MenuItem(string header, Func<Task> act)
    {
        var m = new MenuItem { Header = header };
        m.Click += async (_, _) => await act();
        return m;
    }

    // ---------- export / import ----------

    async void ExportClick(object? s, RoutedEventArgs e)
    {
        if (Store.Targets.Count == 0) { await Dialogs.Message(Win, "Nothing to export", "Add a target first."); return; }
        var d = new DialogWindow("Export targets", 560);
        d.Body.Children.Add(Ui.Text("Pick the targets to save. The file holds their settings: drive, download path, folder pairs, pair groups, ignored folders and video limit. No files and no history.", "muted"));
        var boxes = new List<(Target T, CheckBox C)>();
        var list = new StackPanel { Spacing = 2 };
        foreach (var t in Store.Targets.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            var c = new CheckBox { Content = $"{t.Label}   ({(t.Kind == TargetKind.Drive ? "drive" : "folder")} · {Ui.N(t.Records.Count, "folder pair", "folder pairs")} · {Ui.N(t.Presets.Count, "pair group", "pair groups")})", IsChecked = true };
            boxes.Add((t, c));
            list.Children.Add(c);
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 320, Content = list });
        d.SetFooterLeft(SelectAllRow(boxes.Select(b => b.C).ToList()));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Export…", "accent", () => { if (boxes.Any(b => b.C.IsChecked == true)) { go = true; d.Close(); } }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;
        var chosen = boxes.Where(b => b.C.IsChecked == true).Select(b => b.T).ToList();

        var file = await Win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export targets",
            SuggestedFileName = $"mc-file-tracker-targets_{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExtension = "json",
            FileTypeChoices = new[] { new FilePickerFileType("MC File Tracker export") { Patterns = new[] { "*.json" } } },
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return;
        try
        {
            TargetTransfer.Export(chosen, path);
            Win.ShowToast($"Exported {Ui.N(chosen.Count, "target", "targets")} to {Path.GetFileName(path)}");
        }
        catch (Exception ex) { await Dialogs.Message(Win, "Export failed", ex.Message, error: true); }
    }

    static Control SelectAllRow(List<CheckBox> boxes)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Ui.Button("All", "ghost small", (_, _) => { foreach (var b in boxes) b.IsChecked = true; }));
        row.Children.Add(Ui.Button("None", "ghost small", (_, _) => { foreach (var b in boxes) b.IsChecked = false; }));
        return row;
    }

    async void ImportClick(object? s, RoutedEventArgs e)
    {
        if (Win.BlockedByWork()) return;
        var files = await Win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import targets",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("MC File Tracker export") { Patterns = new[] { "*.json" } } },
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path == null) return;
        List<Target> imported;
        try { imported = TargetTransfer.Read(path); }
        catch (Exception ex) { await Dialogs.Message(Win, "Can't import", ex.Message, error: true); return; }
        if (imported.Count == 0) { await Dialogs.Message(Win, "Nothing to import", "The file has no targets."); return; }
        await ImportChoose(imported, Path.GetFileName(path));
    }

    /// <summary>Lets the user pick which targets to import; for ones already in the app, Skip (default) or Replace.</summary>
    public async Task ImportChoose(List<Target> imported, string fileName)
    {
        var d = new DialogWindow("Import targets", 680);
        d.Body.Children.Add(Ui.Text($"From {fileName}. Pick the targets to add. Only settings are imported: nothing on any drive is touched.", "muted"));
        var rows = new List<(Target T, Target? Existing, CheckBox C, RadioButton? Replace)>();
        var list = new StackPanel { Spacing = 10 };
        int i = 0;
        foreach (var t in imported)
        {
            var existing = TargetTransfer.FindExisting(Store.Targets, t);
            var panel = new StackPanel { Spacing = 3 };
            var c = new CheckBox { Content = $"{t.Label}   ({(t.Kind == TargetKind.Drive ? "drive" : "folder")} · {Ui.N(t.Records.Count, "folder pair", "folder pairs")} · {Ui.N(t.Presets.Count, "pair group", "pair groups")})", IsChecked = true };
            panel.Children.Add(c);
            var info = new StackPanel { Spacing = 3, Margin = new Thickness(28, 0, 0, 0) };
            var connected = TargetLocator.FindRoot(t, Win.Volumes);
            info.Children.Add(Ui.Text(connected != null ? $"Drive connected: {connected}" : $"Drive not connected now (last seen at {t.LastKnownPath}). It's found by itself when plugged in.", "muted", "small"));
            RadioButton? replace = null;
            if (existing != null)
            {
                var skip = new RadioButton { GroupName = "imp" + i, Content = "Skip (keep the one in the app)", IsChecked = true };
                replace = new RadioButton { GroupName = "imp" + i, Content = "Replace its settings (its history is kept)" };
                info.Children.Add(Ui.Warn($"Already in the app as \"{existing.Label}\"."));
                var choice = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
                choice.Children.Add(skip);
                choice.Children.Add(replace);
                info.Children.Add(choice);
            }
            var missing = TargetTransfer.MissingPcFolders(t);
            if (missing.Count > 0)
                info.Children.Add(Ui.Text($"{Ui.N(missing.Count, "PC folder doesn't", "PC folders don't")} exist on this PC; {(missing.Count == 1 ? "it's" : "they're")} kept and marked so you can pick {(missing.Count == 1 ? "it" : "them")} again:\n" + string.Join("\n", missing.Select(m => "   " + m)), "small", "warn"));
            c.IsCheckedChanged += (_, _) => info.IsEnabled = c.IsChecked == true;
            panel.Children.Add(info);
            list.Children.Add(panel);
            rows.Add((t, existing, c, replace));
            i++;
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 420, Content = list });
        d.SetFooterLeft(SelectAllRow(rows.Select(r => r.C).ToList()));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Import", "accent", () => { go = true; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;

        int added = 0, replaced = 0, skipped = 0;
        foreach (var r in rows)
        {
            if (r.C.IsChecked != true) continue;
            if (r.Existing == null) { TargetTransfer.AddNew(Store.Targets, r.T); added++; }
            else if (r.Replace?.IsChecked == true) { TargetTransfer.Replace(r.Existing, r.T); replaced++; }
            else skipped++;
        }
        Store.SaveTargets();
        Build(Win.Volumes);
        Win.ShowToast($"Imported: {added} added, {replaced} replaced, {skipped} skipped");
    }

    async void AddDriveClick(object? s, RoutedEventArgs e)
    {
        if (Win.BlockedByWork()) return;
        var vols = await Task.Run(VolumeInfo.All);
        var d = new DialogWindow("Add a drive", 600);
        d.Body.Children.Add(Ui.Text("Pick the drive to back up to. It's recognised by its serial number, so it keeps working if its letter changes.", "muted"));
        var list = new StackPanel { Spacing = 4 };
        RadioButton? first = null;
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        foreach (var v in vols)
        {
            var taken = Store.Targets.FirstOrDefault(t => t.VolumeSerial == v.Serial && t.PathInVolume.Length == 0);
            var kind = v.Type == DriveType.Removable ? "removable" : "fixed";
            var label = v.VolumeLabel.Length > 0 ? v.VolumeLabel : "(no label)";
            var rb = new RadioButton
            {
                GroupName = "drv",
                Content = $"{v.Root}   {label}   {v.Format}   {PathUtil.FormatBytes(v.FreeBytes)} free of {PathUtil.FormatBytes(v.TotalBytes)}   ({kind}){(PathUtil.Cmp.Equals(v.Root, system) ? "   — Windows drive" : "")}{(taken != null ? $"   — already added as \"{taken.Label}\"" : "")}",
                Tag = v,
                IsEnabled = taken == null,
            };
            first ??= taken == null ? rb : null;
            list.Children.Add(rb);
        }
        if (first != null) first.IsChecked = true;
        d.Body.Children.Add(list);
        d.Body.Children.Add(Ui.Text("Label (your name for it)", "muted"));
        var labelBox = new TextBox { Watermark = "e.g. Samsung T7 backup" };
        d.Body.Children.Add(labelBox);
        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);

        void Fill()
        {
            var sel = list.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as VolumeInfo;
            if (sel != null && string.IsNullOrWhiteSpace(labelBox.Text)) labelBox.Watermark = sel.VolumeLabel.Length > 0 ? sel.VolumeLabel : "e.g. Samsung T7 backup";
        }
        foreach (var rb in list.Children.OfType<RadioButton>()) rb.IsCheckedChanged += (_, _) => Fill();
        Fill();

        Target? added = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Add drive", "accent", () =>
        {
            var sel = list.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as VolumeInfo;
            if (sel == null) { ShowErr(err, "Pick a drive."); return; }
            var t = TargetLocator.Create(sel.Root, labelBox.Text ?? "", TargetKind.Drive, Store.Targets, out var error);
            if (t == null) { ShowErr(err, error!); return; }
            added = t;
            d.Close();
        }, isDefault: true);
        await d.ShowDialog(Win);
        if (added != null) await Add(added);
    }

    static void ShowErr(Border err, string text)
    {
        ((TextBlock)err.Child!).Text = text;
        err.IsVisible = true;
    }

    async void AddFolderClick(object? s, RoutedEventArgs e)
    {
        if (Win.BlockedByWork()) return;
        var path = await Dialogs.PickFolder(Win, "Pick the folder to back up to");
        if (path == null) return;
        var vol = VolumeInfo.ForPath(path);
        var d = new DialogWindow("Add a folder", 560);
        d.Body.Children.Add(Ui.Mono(path));
        if (vol != null) d.Body.Children.Add(Ui.Text($"On {vol.Root} {(vol.VolumeLabel.Length > 0 ? $"({vol.VolumeLabel}) " : "")}· {vol.Format} · {PathUtil.FormatBytes(vol.FreeBytes)} free of {PathUtil.FormatBytes(vol.TotalBytes)}", "muted"));
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        if (vol != null && PathUtil.Cmp.Equals(vol.Root, system))
            d.Body.Children.Add(Ui.Warn("This folder is on your Windows drive. Backups here are lost together with your files if that drive fails. An external drive is safer."));
        d.Body.Children.Add(Ui.Text("Label (your name for it)", "muted"));
        var labelBox = new TextBox { Text = Path.GetFileName(PathUtil.Normalize(path)) };
        d.Body.Children.Add(labelBox);
        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        Target? added = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Add folder", "accent", () =>
        {
            var t = TargetLocator.Create(path, labelBox.Text ?? "", TargetKind.Folder, Store.Targets, out var error);
            if (t == null) { ShowErr(err, error!); return; }
            added = t;
            d.Close();
        }, isDefault: true);
        d.Opened += (_, _) => { labelBox.Focus(); labelBox.SelectAll(); };
        await d.ShowDialog(Win);
        if (added != null) await Add(added);
    }

    async Task Add(Target t)
    {
        Store.Targets.Add(t);
        Store.SaveTargets();
        var root = TargetLocator.FindRoot(t, Win.Volumes) ?? t.LastKnownPath;
        TargetLocator.WriteMarker(root, t);
        Build(Win.Volumes);
        Win.ShowToast($"Added \"{t.Label}\"");
        await Task.CompletedTask;
        Win.ShowTarget(t);
    }

    async Task Rename(Target t)
    {
        if (Win.BlockedByWork()) return;
        var name = await Dialogs.Prompt(Win, "Rename target", "Label", t.Label);
        if (name == null) return;
        t.Label = name;
        Store.SaveTargets();
        Build(Win.Volumes);
    }

    async Task Relink(Target t)
    {
        if (Win.BlockedByWork()) return;
        bool go = await Dialogs.Confirm(Win, "Re-link target",
            $"Use this if \"{t.Label}\" isn't found any more, e.g. the drive was reformatted or the folder moved. Pick where it is now; its folder pairs, pair groups, history and settings are kept.",
            okText: "Pick folder…");
        if (!go) return;
        var path = await Dialogs.PickFolder(Win, $"Where is \"{t.Label}\" now?");
        if (path == null) return;
        var err = TargetLocator.Relink(t, path, Store.Targets);
        if (err != null) { await Dialogs.Message(Win, "Can't re-link", err, error: true); return; }
        Store.SaveTargets();
        TargetLocator.WriteMarker(t.LastKnownPath, t);
        Build(Win.Volumes);
        Win.ShowToast($"\"{t.Label}\" now points to {t.LastKnownPath}");
    }

    async Task Remove(Target t)
    {
        if (Win.BlockedByWork()) return;
        bool ok = await Dialogs.Confirm(Win, "Remove from app",
            $"Remove \"{t.Label}\" from this app, together with its folder pairs, pair groups and history?\n\nNothing on the drive is deleted: your backups stay exactly as they are, and you can add the drive again later.",
            okText: "Remove from app");
        if (!ok) return;
        Store.RemoveTarget(t);
        try { File.Delete(Path.Combine(Store.Folder, "history", t.Id + ".json")); } catch { }
        Build(Win.Volumes);
    }
}
