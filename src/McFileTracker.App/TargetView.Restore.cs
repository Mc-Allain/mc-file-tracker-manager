using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.Core;

namespace McFileTracker.App;

public partial class TargetView
{
    List<TreeNode> _treeRoots = new();
    bool _selQueued;

    void InitRestore() => UpdateRestoreSelection();

    void ReloadTreeClick(object? s, RoutedEventArgs e) => LoadTree();

    void ClearTree()
    {
        _treeRoots = new();
        Tree.ItemsSource = null;
        TreeEmpty.Text = "Connect the target to see what's in it.";
        TreeEmpty.IsVisible = true;
        UpdateRestoreSelection();
    }

    void LoadTree()
    {
        if (!Connected || _root == null) { ClearTree(); return; }
        _treeRoots = LoadChildren(null);
        Tree.ItemsSource = _treeRoots;
        TreeEmpty.IsVisible = _treeRoots.Count == 0;
        TreeEmpty.Text = "The target is empty.";
        UpdateRestoreSelection();
    }

    /// <summary>The contents of one folder of the target, folders first. The app's log folder and temp files are hidden; _versions is shown so old versions can be restored.</summary>
    List<TreeNode> LoadChildren(TreeNode? parent)
    {
        var list = new List<TreeNode>();
        if (_root == null) return list;
        var rel = parent?.RelPath ?? "";
        var abs = rel.Length == 0 ? _root : Path.Combine(_root, rel);
        var rules = Rules.WithRoot(_root); // the tree counts from the target root
        try
        {
            var dir = new DirectoryInfo(abs);
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var d in dir.EnumerateDirectories("*", opts).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var childRel = PathUtil.JoinRel(rel, d.Name);
                if (d.LinkTarget != null) continue;
                if (rel.Length == 0 && PathUtil.Cmp.Equals(d.Name, IgnoreRules.AppFolder)) continue;
                if (rules.IgnoreFolder(childRel)) continue;
                list.Add(new TreeNode(d.Name, childRel, true, 0, parent, QueueRestoreSelection) { Loader = LoadChildren });
            }
            foreach (var f in dir.EnumerateFiles("*", opts).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (rules.IgnoreFile(f.Name, PathUtil.JoinRel(rel, f.Name))) continue;
                list.Add(new TreeNode(f.Name, PathUtil.JoinRel(rel, f.Name), false, f.Length, parent, QueueRestoreSelection));
            }
        }
        catch (Exception ex)
        {
            Win.ShowToast($"Can't read {abs}: {ex.Message}", error: true);
        }
        return list;
    }

    // ---------- folder path box: jump to a folder or file in the tree ----------

    bool _goingTo;

    void RestorePathKeyDown(object? s, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != Avalonia.Input.Key.Enter) return;
        e.Handled = true;
        GoToPath(RestorePathBox.Text ?? "");
    }

    void RestorePathGoClick(object? s, RoutedEventArgs e) => GoToPath(RestorePathBox.Text ?? "");

    /// <summary>Clicking a folder or file shows its path in the box.</summary>
    void TreeSelectionChanged(object? s, SelectionChangedEventArgs e)
    {
        if (_goingTo) return;
        if (Tree.SelectedItem is TreeNode n && n.IsReal) RestorePathBox.Text = n.RelPath;
    }

    /// <summary>Opens the tree down to a path inside the target (relative, or full with this target's drive), selects it and
    /// scrolls to it. Doesn't tick anything. Returns false when (part of) the path isn't there.</summary>
    public bool GoToPath(string input)
    {
        if (!Connected || _root == null) { Win.ShowToast("Connect the target first.", error: true); return false; }
        var text = input.Trim().Trim('"').Replace('/', '\\');
        if (text.Length == 0) return false;
        string rel;
        if (Path.IsPathFullyQualified(text))
        {
            if (!PathUtil.IsSameOrInside(text, _root)) { Win.ShowToast($"That path isn't inside this target ({_root}).", error: true); return false; }
            rel = Path.GetRelativePath(PathUtil.Normalize(_root), PathUtil.Normalize(text));
            if (rel == ".") rel = "";
        }
        else rel = PathUtil.CleanRel(text);
        if (Tree.ItemsSource == null) LoadTree();

        var parts = rel.Length == 0 ? Array.Empty<string>() : rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<TreeNode> level = _treeRoots;
        TreeNode? node = null;
        var path = new List<TreeNode>();
        foreach (var part in parts)
        {
            var next = level.FirstOrDefault(n => n.IsReal && PathUtil.Cmp.Equals(n.Name, part));
            if (next == null)
            {
                var found = node == null ? "the target root" : node.RelPath;
                Win.ShowToast($"\"{part}\" isn't in {found}.", error: true);
                if (node != null) Select(node, path);
                return false;
            }
            node = next;
            path.Add(node);
            if (node.IsDir) { node.IsExpanded = true; level = node.Children; }
            else level = Array.Empty<TreeNode>();
        }
        if (node != null) Select(node, path);
        return node != null;

        void Select(TreeNode n, List<TreeNode> chain)
        {
            foreach (var c in chain) if (c.IsDir && c != n) c.IsExpanded = true;
            _goingTo = true;
            Tree.SelectedItem = n;
            _goingTo = false;
            RestorePathBox.Text = n.RelPath;
            Dispatcher.UIThread.Post(() =>
            {
                var item = Tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => i.DataContext == n);
                item?.BringIntoView();
            }, DispatcherPriority.Background);
        }
    }

    void QueueRestoreSelection()
    {
        if (_selQueued) return;
        _selQueued = true;
        Dispatcher.UIThread.Post(() => { _selQueued = false; UpdateRestoreSelection(); }, DispatcherPriority.Background);
    }

    List<string> RestoreSelection()
    {
        var sel = new List<string>();
        foreach (var n in _treeRoots) n.CollectSelected(sel);
        return sel;
    }

    void UpdateRestoreSelection()
    {
        var sel = RestoreSelection();
        RestoreSelText.Text = sel.Count == 0 ? "Nothing ticked yet" : $"{sel.Count:N0} ticked item{(sel.Count == 1 ? "" : "s")} (a ticked folder includes everything in it)";
        RestoreSelList.Text = sel.Count == 0 ? "Tick files or folders on the left." : string.Join("\n", sel.Take(500)) + (sel.Count > 500 ? $"\n… and {sel.Count - 500:N0} more" : "");
        RestoreBtn.IsEnabled = !_busy && Connected && sel.Count > 0 && !string.IsNullOrEmpty(_t.DownloadPath);
        FoldersBtn.IsEnabled = RestoreBtn.IsEnabled;
    }

    /// <summary>Creates, in the download path, the folder path from the target root down to each ticked folder (or
    /// ticked file's folder). No files, and not the folders inside a ticked folder.</summary>
    async void CreateFoldersClick(object? s, RoutedEventArgs? e)
    {
        if (_busy) return;
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        if (string.IsNullOrEmpty(_t.DownloadPath)) { await AskDownloadPath(firstTime: true); return; }
        var sel = RestoreSelection();
        if (sel.Count == 0) { Win.ShowToast("Tick folders (or files) first.", error: true); return; }
        var dest = _t.DownloadPath;
        if (TargetLocator.CheckNotNested(dest, _root) is string nested) { await Dialogs.Message(Win, "Can't create folders", nested, error: true); return; }
        var explicitSel = new List<string>();
        foreach (var n in _treeRoots) n.CollectExplicit(explicitSel);
        var folders = TransferEngine.PlanFolders(_root, explicitSel);
        if (folders.Count == 0) { await Dialogs.Message(Win, "Nothing to create", "The ticked items are at the top of the target, so there's no folder path to create."); return; }

        int exist = folders.Count(f => Directory.Exists(Path.Combine(dest, f)));
        var d = new DialogWindow("Create folders only", 640);
        d.Body.Children.Add(Ui.Text($"Create {Ui.N(folders.Count, "folder path", "folder paths")} in the download path, from the target root down to each ticked folder (for a ticked file, down to its folder). No files are copied, and folders inside the ticked ones are not created."));
        d.Body.Children.Add(Ui.Mono(dest));
        if (exist > 0) d.Body.Children.Add(Ui.Text($"{Ui.N(exist, "path already exists", "paths already exist")} and will be left as {(exist == 1 ? "it is" : "they are")}.", "muted"));
        d.Body.Children.Add(Ui.List(folders.Select(f => f + "\\" + (Directory.Exists(Path.Combine(dest, f)) ? "   (exists)" : ""))));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Create folders", "accent", () => { go = true; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        if (!go) return;

        var report = TransferEngine.CreateFolders(dest, folders);
        var summary = $"{Ui.N(report.Created.Count, "folder path", "folder paths")} created" + (report.AlreadyThere.Count > 0 ? $", {report.AlreadyThere.Count} already there" : "");
        var log = new RunLog(null);
        foreach (var f in report.Created) log.Add($"CREATED  {f}\\");
        foreach (var f in report.AlreadyThere) log.Add($"EXISTS   {f}\\");
        foreach (var x in report.Errors) log.Add($"ERROR    {x}");
        AddHistory(HistoryKind.Restore, $"Folders only → {dest}", summary, 0, 0, report.Errors.Count, false, log, null);
        if (report.Errors.Count > 0) await Dialogs.Message(Win, "Some folders couldn't be created", summary, error: true, list: report.Errors);
        else Win.ShowToast(summary);
    }

    async void RestoreClick(object? s, RoutedEventArgs? e)
    {
        if (_busy) return;
        if (!Connected || _root == null) { await Dialogs.Message(Win, "Not connected", "Connect the target first."); return; }
        if (string.IsNullOrEmpty(_t.DownloadPath)) { await AskDownloadPath(firstTime: true); return; }
        var sel = RestoreSelection();
        if (sel.Count == 0) { Win.ShowToast("Tick files or folders to restore first.", error: true); return; }
        var dest = _t.DownloadPath;
        if (TargetLocator.CheckNotNested(dest, _root) is string nested) { await Dialogs.Message(Win, "Can't restore", nested, error: true); return; }

        var root = _root;
        var rules = Rules;
        var ct = BeginWork("Listing files to restore…");
        List<TransferFile> plan;
        try { plan = await Task.Run(() => TransferEngine.PlanRestore(root, sel, rules, dest, ct), ct); }
        catch (OperationCanceledException) { EndWork(); return; }
        catch (Exception ex) { EndWork(); await Dialogs.Message(Win, "Can't restore", ex.Message, error: true); return; }
        EndWork();
        if (plan.Count == 0) { await Dialogs.Message(Win, "Nothing to restore", "The ticked folders have no files (empty folders aren't restored)."); return; }

        var policy = ConflictBoth.IsChecked == true ? ConflictPolicy.KeepBoth : ConflictAsk.IsChecked == true ? ConflictPolicy.Ask : ConflictPolicy.Skip;
        int existing = plan.Count(p => File.Exists(p.DestPath));
        long after = TransferEngine.SpaceAfter(dest, plan);
        var d = new DialogWindow("Restore to the download path", 680);
        d.Body.Children.Add(Ui.Text($"Copy {plan.Count:N0} files ({PathUtil.FormatBytes(plan.Sum(p => p.Size))}) from \"{_t.Label}\" to:"));
        d.Body.Children.Add(Ui.Mono(dest));
        d.Body.Children.Add(Ui.Text("Each file keeps its folder path from the target; only the folders leading to the ticked files are created. The backup is only read.", "muted"));
        if (existing > 0)
            d.Body.Children.Add(Ui.Warn($"{existing:N0} files already exist in the download path. They're never overwritten: " + policy switch
            {
                ConflictPolicy.Skip => "they'll be skipped.",
                ConflictPolicy.KeepBoth => "the restored copies get a new name.",
                _ => "you'll be asked for each.",
            }));
        if (after < 0) d.Body.Children.Add(Ui.Err($"Not enough free space on the PC drive: about {PathUtil.FormatBytes(-after)} short."));
        d.Body.Children.Add(Ui.List(plan.Take(3000).Select(p => $"{PathUtil.FormatBytes(p.Size),10}  {p.DisplayRel}{(File.Exists(p.DestPath) ? "   (exists)" : "")}")
            .Concat(plan.Count > 3000 ? new[] { $"… and {plan.Count - 3000:N0} more" } : Array.Empty<string>()), 260));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        var goBtn = d.AddButton("Restore " + Ui.N(plan.Count, "file", "files"), "go", () => { go = true; d.Close(); }, isDefault: true);
        goBtn.IsEnabled = after >= 0;
        await d.ShowDialog(Win);
        if (!go) return;

        await RunTransfer(plan, policy, HistoryKind.Restore, $"Restoring from {_t.Label}…", "restore",
            $"Restore · {sel.Count} item{(sel.Count == 1 ? "" : "s")} → {dest}");
    }

    async Task RunTransfer(List<TransferFile> plan, ConflictPolicy policy, HistoryKind kind, string title, string logKind, string historyTitle)
    {
        var engine = new TransferEngine { Verify = Store.Settings.VerifyCopies };
        engine.Progress += SetProgress;
        var logPath = AppLogPath(logKind);
        var log = new RunLog(logPath);
        log.Add(historyTitle);
        var ct = BeginWork(title, engine.Pause);
        TransferReport report;
        try
        {
            report = await engine.RunAsync(plan, policy, AskConflict, log, ct);
        }
        catch (Exception ex)
        {
            EndWork();
            log.Dispose();
            await Dialogs.Message(Win, "Copy failed", ex.Message, error: true);
            return;
        }
        var took = EndWork();
        log.Dispose();
        var summary = $"{report.Copied.Count:N0} copied · {PathUtil.FormatBytes(report.BytesCopied)}" + (report.Skipped.Count > 0 ? $" · {report.Skipped.Count:N0} skipped (already there)" : "") + (report.RenamedCopies.Count > 0 ? $" · {report.RenamedCopies.Count:N0} kept both" : "");
        AddHistory(kind, historyTitle, summary, report.Copied.Count, report.BytesCopied, report.Errors.Count, report.Cancelled, log, logPath);
        var what = kind == HistoryKind.Restore ? "Restore" : "Copy";
        NotifyIfLong(took, report.Errors.Count > 0 ? $"{what} finished with errors" : report.Cancelled ? $"{what} cancelled" : $"{what} finished", $"{_t.Label}: {summary}", report.Errors.Count > 0);
        var lines = new List<string>();
        if (report.Errors.Count > 0) { lines.Add("Errors:"); lines.AddRange(report.Errors.Select(x => "  " + x)); lines.Add(""); }
        if (report.Skipped.Count > 0) { lines.Add("Skipped (already in the download path):"); lines.AddRange(report.Skipped.Take(300).Select(x => "  " + x)); }
        await Dialogs.Message(Win, report.Cancelled ? $"{what} cancelled" : $"{what} finished", summary, error: report.Errors.Count > 0, list: lines.Count > 0 ? lines : null);
        if (kind == HistoryKind.Stage && _currentSource?.Kind == "download") await RunCompare(_currentSource);
    }

    Task<(ConflictChoice, bool)> AskConflict(TransferFile f) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        ExpandProgress(); // a question: bring the task back into view
        _pause?.Pause();
        var d = new DialogWindow("File already exists", 560);
        d.Body.Children.Add(Ui.Text("This file is already in the download path. It won't be overwritten."));
        d.Body.Children.Add(Ui.Mono(f.DestPath));
        var all = new CheckBox { Content = "Do this for the rest" };
        d.SetFooterLeft(all);
        var choice = ConflictChoice.Skip;
        d.AddButton("Skip", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Keep both", "accent", () => { choice = ConflictChoice.KeepBoth; d.Close(); }, isDefault: true);
        await d.ShowDialog(Win);
        _pause?.Resume();
        return (choice, all.IsChecked == true);
    });

    // ---------- drag and drop into the download path ----------

    public string? DropBlockedReason =>
        _busy ? "Wait for the current task to finish."
        : string.IsNullOrEmpty(_t.DownloadPath) ? "Pick a download path for this target first."
        : !Directory.Exists(_t.DownloadPath) ? "The download path folder doesn't exist."
        : null;

    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        var dest = _t.DownloadPath;
        var inside = paths.Where(p => PathUtil.IsSameOrInside(p, dest)).ToList();
        var holder = paths.Where(p => PathUtil.IsSameOrInside(dest, p)).ToList();
        var use = paths.Except(inside).Except(holder).ToList();
        if (use.Count == 0)
        {
            await Dialogs.Message(Win, "Nothing to copy", inside.Count > 0 ? "Those are already in the download path." : "The download path is inside what you dropped, so it can't be copied into itself.");
            return;
        }
        var ct = BeginWork("Listing dropped files…");
        List<TransferFile> plan;
        try { plan = await Task.Run(() => TransferEngine.PlanStage(use, dest, ct), ct); }
        catch (OperationCanceledException) { EndWork(); return; }
        EndWork();
        if (plan.Count == 0) { await Dialogs.Message(Win, "Nothing to copy", "The dropped folders have no files (empty folders aren't copied)."); return; }
        int existing = plan.Count(p => File.Exists(p.DestPath));
        long after = TransferEngine.SpaceAfter(dest, plan);
        var d = new DialogWindow("Copy into the download path", 640);
        d.Body.Children.Add(Ui.Text($"Copy {plan.Count:N0} files ({PathUtil.FormatBytes(plan.Sum(p => p.Size))}) into:"));
        d.Body.Children.Add(Ui.Mono(dest));
        d.Body.Children.Add(Ui.Text("They're copied, not moved: the originals stay where they are.", "muted"));
        if (inside.Count + holder.Count > 0) d.Body.Children.Add(Ui.Text($"{inside.Count + holder.Count} dropped items are left out (already in the download path, or containing it).", "muted"));
        if (existing > 0) d.Body.Children.Add(Ui.Warn($"{existing:N0} files are already there and will be skipped (never overwritten)."));
        if (after < 0) d.Body.Children.Add(Ui.Err($"Not enough free space: about {PathUtil.FormatBytes(-after)} short."));
        d.Body.Children.Add(Ui.List(plan.Take(2000).Select(p => $"{PathUtil.FormatBytes(p.Size),10}  {p.DisplayRel}")));
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        var goBtn = d.AddButton("Copy " + Ui.N(plan.Count, "file", "files"), "go", () => { go = true; d.Close(); }, isDefault: true);
        goBtn.IsEnabled = after >= 0;
        await d.ShowDialog(Win);
        if (!go) return;
        await RunTransfer(plan, ConflictPolicy.Skip, HistoryKind.Stage, "Copying into the download path…", "copy-in", $"Copied into download path · {use.Count} dropped item{(use.Count == 1 ? "" : "s")}");
    }
}
