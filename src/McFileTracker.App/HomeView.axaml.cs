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

    /// <summary>Saved settings the user said "Not now" to, until the app closes.</summary>
    static readonly HashSet<string> DismissedSaved = new();
    /// <summary>Folders checked for saved settings besides the drive roots (folder targets; used by tests).</summary>
    public static readonly List<string> ExtraScanRoots = new();
    /// <summary>Look at the roots of connected drives (off in tests, so they never offer a real drive's settings).</summary>
    public static bool ScanDriveRoots = true;

    void Build(IReadOnlyList<VolumeInfo> volumes)
    {
        Cards.Children.Clear();
        Found.Children.Clear();
        List<SavedTarget> found;
        try { found = DriveCopy.FindUnknown(volumes, Store.Targets, ExtraScanRoots, ScanDriveRoots).Where(f => !DismissedSaved.Contains(f.Target.Id)).ToList(); }
        catch { found = new(); }
        foreach (var f in found) Found.Children.Add(FoundCard(f));
        Empty.IsVisible = Store.Targets.Count == 0 && found.Count == 0;
        foreach (var t in Store.Targets.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
            Cards.Children.Add(Card(t, volumes));
    }

    static string SavedSummary(SavedTarget f) =>
        $"{Ui.N(f.Target.Records.Count, "folder pair", "folder pairs")} · {Ui.N(f.Target.Presets.Count, "pair group", "pair groups")} · "
        + $"{Ui.N(f.Target.IgnoredFolders.Count, "ignored folder", "ignored folders")} · {Ui.N(f.Target.IgnoredFiles.Count, "ignored file", "ignored files")} · "
        + $"{Ui.N(f.History.Count, "history entry", "history entries")}"
        + (string.IsNullOrEmpty(f.Target.DownloadPath) ? "" : $"\nDownload path: {f.Target.DownloadPath}");

    /// <summary>"Saved settings found on D:\": restore them, or not now.</summary>
    Control FoundCard(SavedTarget f)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Ui.Text($"Saved settings found for \"{f.Target.Label}\" on {f.Root}", "h"));
        stack.Children.Add(Ui.Text($"This {(f.Target.Kind == TargetKind.Drive ? "drive" : "folder")} has its settings saved on it "
            + $"(saved {PathUtil.Ago(f.SavedUtc)}{(f.SavedFrom.Length > 0 ? " on " + f.SavedFrom : "")}), but it isn't in the app on this PC. "
            + "Restore them to get the target back with everything below.", "muted"));
        stack.Children.Add(Ui.Text(SavedSummary(f), "small"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var restore = Ui.Button("Restore settings", "accent", async (_, _) => await RestoreSaved(f, open: false));
        restore.Name = "RestoreSavedBtn";
        var later = Ui.Button("Not now", "ghost", (_, _) => { DismissedSaved.Add(f.Target.Id); Build(Win.Volumes); });
        buttons.Children.Add(restore);
        buttons.Children.Add(later);
        stack.Children.Add(buttons);
        var card = new Border { Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 4), Child = stack, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        card.Classes.Add("card");
        card.BorderThickness = new Thickness(2);
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Accent"));
        return card;
    }

    /// <summary>Adds the target from the settings saved on its drive (keeping its id), with its history.</summary>
    public async Task RestoreSaved(SavedTarget f, bool open)
    {
        if (Win.BlockedByWork()) return;
        if (TargetTransfer.FindExisting(Store.Targets, f.Target) is Target already)
        {
            Win.ShowToast($"\"{already.Label}\" is already in the app.");
            Build(Win.Volumes);
            return;
        }
        var t = TargetTransfer.AddNew(Store.Targets, f.Target);
        Store.SaveTargets();
        int hist = 0;
        try { if (f.History.Count > 0) hist = Store.ImportHistory(t.Id, f.History, null).Entries; }
        catch (Exception ex) { Program.LogError("Restore history from the drive", ex); }
        Build(Win.Volumes);
        Win.ShowToast($"Restored \"{t.Label}\" from {f.Root}: {Ui.N(t.Records.Count, "folder pair", "folder pairs")}, "
            + $"{Ui.N(t.IgnoredFolders.Count + t.IgnoredFiles.Count, "ignore rule", "ignore rules")}, {Ui.N(hist, "history entry", "history entries")}");
        await Task.CompletedTask;
        if (open) Win.ShowTarget(t);
    }

    /// <summary>When a drive or folder being added has settings saved on it: restore them (default) or start empty.
    /// Null when cancelled.</summary>
    async Task<bool?> AskRestoreSaved(SavedTarget f)
    {
        var d = new DialogWindow("Saved settings found", 600);
        d.Body.Children.Add(Ui.Text($"\"{f.Target.Label}\" has its settings saved on it (saved {PathUtil.Ago(f.SavedUtc)}{(f.SavedFrom.Length > 0 ? " on " + f.SavedFrom : "")}):", "muted"));
        d.Body.Children.Add(Ui.Text(SavedSummary(f), "small"));
        var restore = new RadioButton { GroupName = "saved", IsChecked = true, Content = "Restore the saved settings and history (recommended)", Name = "SavedRestore" };
        var empty = new RadioButton { GroupName = "saved", Content = "Start with empty settings (the saved ones are replaced the next time it's saved)", Name = "SavedEmpty" };
        d.Body.Children.Add(new StackPanel { Spacing = 4, Children = { restore, empty } });
        bool? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Continue", "accent", () => { result = restore.IsChecked == true; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        return result;
    }

    /// <summary>Adding a drive or folder: if it has settings saved on it, offer them first.</summary>
    async Task AddOrRestore(Target added)
    {
        var root = TargetLocator.FindRoot(added, Win.Volumes) ?? added.LastKnownPath;
        var saved = DriveCopy.Read(root);
        if (saved != null && TargetLocator.FindRoot(saved.Target, Win.Volumes) is string at && PathUtil.Cmp.Equals(PathUtil.Normalize(at), PathUtil.Normalize(root))
            && TargetTransfer.FindExisting(Store.Targets, saved.Target) == null)
        {
            var choice = await AskRestoreSaved(saved);
            if (choice == null) return;
            if (choice == true) { await RestoreSaved(saved, open: true); return; }
        }
        await Add(added);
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
        var d = new DialogWindow("Export targets", 640);
        d.Body.Children.Add(Ui.Text("Pick the targets to save. The file holds their settings: drive, download path, folder pairs, pair groups, ignored folders and files, and video limit. No files from the drives. "
            + "History and full log files are optional, per target. They list file and folder names, and the export file is plain text: keep that in mind if you share it.", "muted"));
        var rows = new List<(Target T, CheckBox C, CheckBox Hist, CheckBox Logs, List<HistoryEntry> History, long LogBytes)>();
        var list = new StackPanel { Spacing = 10 };
        foreach (var t in Store.Targets.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            var history = Store.LoadHistory(t.Id);
            var (logCount, logBytes) = TargetTransfer.LogFilesSize(history);
            var c = new CheckBox { Content = Ui.Label($"{t.Label}   ({(t.Kind == TargetKind.Drive ? "drive" : "folder")} · {Ui.N(t.Records.Count, "folder pair", "folder pairs")} · {Ui.N(t.Presets.Count, "pair group", "pair groups")})"), IsChecked = true };
            var hist = new CheckBox { Content = history.Count > 0 ? $"Include history ({Ui.N(history.Count, "entry", "entries")})" : "Include history (none yet)", IsChecked = false, IsEnabled = history.Count > 0, Tag = "hist" };
            var logs = new CheckBox { Content = logCount > 0 ? $"Include full log files ({Ui.N(logCount, "file", "files")}, {PathUtil.FormatBytes(logBytes)})" : "Include full log files (none on this PC)", IsChecked = false, IsEnabled = false, Tag = "logs" };
            void Sync()
            {
                hist.IsEnabled = c.IsChecked == true && history.Count > 0;
                if (!hist.IsEnabled) hist.IsChecked = false;
                logs.IsEnabled = hist.IsChecked == true && logCount > 0;
                if (!logs.IsEnabled) logs.IsChecked = false;
            }
            c.IsCheckedChanged += (_, _) => Sync();
            hist.IsCheckedChanged += (_, _) => Sync();
            Sync();
            var sub = new StackPanel { Spacing = 2, Margin = new Thickness(28, 0, 0, 0), Children = { hist, logs } };
            list.Children.Add(new StackPanel { Spacing = 3, Children = { c, sub } });
            rows.Add((t, c, hist, logs, history, logBytes));
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 380, Content = list });
        d.SetFooterLeft(TickAllRow(
            ("Targets", rows.Select(r => r.C).ToList()),
            ("History", rows.Select(r => r.Hist).ToList()),
            ("Logs", rows.Select(r => r.Logs).ToList())));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Export…", "accent", () => { if (rows.Any(b => b.C.IsChecked == true)) { go = true; d.Close(); } }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;
        var chosen = rows.Where(r => r.C.IsChecked == true).ToList();
        long logTotal = chosen.Where(r => r.Logs.IsChecked == true).Sum(r => r.LogBytes);
        if (logTotal > 50L * 1024 * 1024)
        {
            bool big = await Dialogs.Confirm(Win, "Large export file",
                $"The ticked log files add about {PathUtil.FormatBytes(logTotal)} to the export file. Export them anyway?", okText: "Export with logs", cancelText: "Go back");
            if (!big) return;
        }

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
            var items = chosen.Select(r => new ExportItem(r.T, r.Hist.IsChecked == true ? r.History : null, r.Logs.IsChecked == true)).ToList();
            var report = TargetTransfer.Export(items, path);
            Win.ShowToast(ExportSummary(report, Path.GetFileName(path)));
        }
        catch (Exception ex) { await Dialogs.Message(Win, "Export failed", ex.Message, error: true); }
    }

    public static string ExportSummary(ExportReport r, string fileName) =>
        $"Exported {Ui.N(r.Targets, "target", "targets")} to {fileName}"
        + (r.HistoryEntries > 0 ? $" · {Ui.N(r.HistoryEntries, "history entry", "history entries")}" : "")
        + (r.LogsIncluded > 0 ? $" · {Ui.N(r.LogsIncluded, "log file", "log files")}" : "")
        + (r.LogsMissing > 0 ? $" · {Ui.N(r.LogsMissing, "log file was", "log files were")} no longer on this PC (skipped)" : "");

    /// <summary>"Targets: All · None   History: All · None …" for the export and import dialogs.</summary>
    static Control TickAllRow(params (string Label, List<CheckBox> Boxes)[] groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (label, boxes) in groups)
        {
            if (boxes.Count == 0) continue;
            var l = Ui.Text(label + ":", "muted", "small");
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(row.Children.Count > 0 ? 8 : 0, 0, 0, 0);
            row.Children.Add(l);
            var all = Ui.Button("All", "ghost small", (_, _) => { foreach (var b in boxes) if (b.IsEnabled) b.IsChecked = true; });
            all.Name = $"All{label}";
            var none = Ui.Button("None", "ghost small", (_, _) => { foreach (var b in boxes) b.IsChecked = false; });
            none.Name = $"None{label}";
            row.Children.Add(all);
            row.Children.Add(none);
        }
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
        ImportFile imported;
        try { imported = TargetTransfer.ReadFile(path); }
        catch (Exception ex) { await Dialogs.Message(Win, "Can't import", ex.Message, error: true); return; }
        if (imported.Targets.Count == 0) { await Dialogs.Message(Win, "Nothing to import", "The file has no targets."); return; }
        await ImportChoose(imported, Path.GetFileName(path));
    }

    public Task ImportChoose(List<Target> imported, string fileName) => ImportChoose(new ImportFile { Targets = imported }, fileName);

    /// <summary>Lets the user pick which targets to import; for ones already in the app, Skip (default) or Replace.
    /// History and log files in the file are offered per target (unticked); on Replace they're merged.</summary>
    public async Task ImportChoose(ImportFile file, string fileName)
    {
        var imported = file.Targets;
        var d = new DialogWindow("Import targets", 700);
        d.Body.Children.Add(Ui.Text($"From {fileName}. Pick the targets to add. Settings are imported, and history if you tick it: nothing on any drive is touched.", "muted"));
        var rows = new List<(Target T, Target? Existing, CheckBox C, RadioButton? Replace, CheckBox? Hist, CheckBox? Logs, TargetHistory? H)>();
        var list = new StackPanel { Spacing = 10 };
        int i = 0;
        foreach (var t in imported)
        {
            var existing = TargetTransfer.FindExisting(Store.Targets, t);
            file.History.TryGetValue(t.Id, out var h);
            var panel = new StackPanel { Spacing = 3 };
            var c = new CheckBox { Content = Ui.Label($"{t.Label}   ({(t.Kind == TargetKind.Drive ? "drive" : "folder")} · {Ui.N(t.Records.Count, "folder pair", "folder pairs")} · {Ui.N(t.Presets.Count, "pair group", "pair groups")})"), IsChecked = true };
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

            CheckBox? hist = null, logs = null;
            if (h is { Entries.Count: > 0 })
            {
                hist = new CheckBox { Content = $"Also import history ({Ui.N(h.Entries.Count, "entry", "entries")})" + (existing != null ? ", merged with the history already here" : ""), IsChecked = false, Tag = "hist" };
                info.Children.Add(hist);
                if (h.Logs.Count > 0)
                {
                    logs = new CheckBox { Content = $"Also import full log files ({Ui.N(h.Logs.Count, "file", "files")})", IsChecked = false, Tag = "logs" };
                    info.Children.Add(logs);
                }
                var hb = hist; var lb = logs; var rp = replace;
                void Sync()
                {
                    // history goes with an added target, or a replaced one; Skip changes nothing
                    hb.IsEnabled = c.IsChecked == true && (existing == null || rp?.IsChecked == true);
                    if (!hb.IsEnabled) hb.IsChecked = false;
                    if (lb != null)
                    {
                        lb.IsEnabled = hb.IsChecked == true;
                        if (!lb.IsEnabled) lb.IsChecked = false;
                    }
                }
                c.IsCheckedChanged += (_, _) => Sync();
                hb.IsCheckedChanged += (_, _) => Sync();
                if (rp != null) rp.IsCheckedChanged += (_, _) => Sync();
                Sync();
            }
            c.IsCheckedChanged += (_, _) => { foreach (var ch in info.Children.Where(x => x is not CheckBox)) ch.IsEnabled = c.IsChecked == true; };
            panel.Children.Add(info);
            list.Children.Add(panel);
            rows.Add((t, existing, c, replace, hist, logs, h));
            i++;
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 420, Content = list });
        d.SetFooterLeft(TickAllRow(
            ("Targets", rows.Select(r => r.C).ToList()),
            ("History", rows.Where(r => r.Hist != null).Select(r => r.Hist!).ToList()),
            ("Logs", rows.Where(r => r.Logs != null).Select(r => r.Logs!).ToList())));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Import", "accent", () => { go = true; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;

        int added = 0, replaced = 0, skipped = 0, histAdded = 0, logsAdded = 0;
        foreach (var r in rows)
        {
            if (r.C.IsChecked != true) continue;
            Target? into = null;
            if (r.Existing == null) { into = TargetTransfer.AddNew(Store.Targets, r.T); added++; }
            else if (r.Replace?.IsChecked == true) { TargetTransfer.Replace(r.Existing, r.T); into = r.Existing; replaced++; }
            else skipped++;
            if (into != null && r.H != null && r.Hist?.IsChecked == true)
            {
                try
                {
                    var (n, l) = Store.ImportHistory(into.Id, r.H.Entries, r.Logs?.IsChecked == true ? r.H.Logs : null);
                    histAdded += n;
                    logsAdded += l;
                }
                catch (Exception ex) { Win.ShowToast($"History for \"{into.Label}\" couldn't be imported: {ex.Message}", error: true); }
            }
        }
        Store.SaveTargets();
        Build(Win.Volumes);
        Win.ShowToast($"Imported: {added} added, {replaced} replaced, {skipped} skipped"
            + (histAdded > 0 ? $" · {Ui.N(histAdded, "history entry", "history entries")}" : "")
            + (logsAdded > 0 ? $" · {Ui.N(logsAdded, "log file", "log files")}" : ""));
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
        if (added != null) await AddOrRestore(added);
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
        if (added != null) await AddOrRestore(added);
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
