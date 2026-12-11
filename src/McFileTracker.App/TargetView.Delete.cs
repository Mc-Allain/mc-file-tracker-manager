using Avalonia.Controls;
using Avalonia.Interactivity;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A row of the Delete queue tab.</summary>
public sealed class DeleteRow
{
    public DeleteEntry Entry { get; init; } = null!;
    public string? FullPath { get; init; }
    public bool Recycle { get; init; }
    public string Where => Entry.Side == DeleteSide.Pc ? "PC" : "Backup";
    public string PathText => Entry.Path + (Entry.IsFolder ? "\\" : "");
    public string FullPathText => FullPath ?? "(target not connected)";
    public string SizeText => Entry.IsFolder ? $"{Ui.N(Entry.FileCount, "file", "files")} · {PathUtil.FormatBytes(Entry.Size)}" : PathUtil.FormatBytes(Entry.Size);
    public bool IsPermanent => !Recycle;
    public string Method => FullPath == null ? "—" : Recycle ? "Recycle Bin" : "⚠ permanently";
    public bool IsRisky => Entry.OnlyCopy || Entry.LastProblem != null;
    public string Note =>
        (Entry.LastProblem != null ? $"Not deleted last time: {Entry.LastProblem} " : "")
        + (Entry.OnlyCopy ? $"⚠ Only copy: {Entry.OnlyCopyReason}" : "Another copy exists")
        + $" · from {Entry.AddedFrom}";
}

public partial class TargetView
{
    readonly DeleteEngine _deleter = new();

    bool _dqFit;

    void LoadDeleteQueue()
    {
        if (!_dqFit)
        {
            _dqFit = true;
            GridFit.Attach(DqGrid, "delete-queue", new() { ["Where"] = "Where", ["Path"] = "PathText", ["Size"] = "SizeText", ["Deleted to"] = "Method", ["Note"] = "Note" });
        }
        var recycle = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // once per drive, not per row
        bool Recycles(string full)
        {
            var drive = Path.GetPathRoot(full) ?? "";
            return recycle.TryGetValue(drive, out var r) ? r : recycle[drive] = _deleter.WillRecycle(full);
        }
        var rows = _t.DeleteQueue.Select(e =>
        {
            var full = DeleteEngine.FullPath(e, _root);
            return new DeleteRow { Entry = e, FullPath = full, Recycle = full != null && Recycles(full) };
        }).ToList();
        DqGrid.ItemsSource = rows;
        DqEmpty.IsVisible = rows.Count == 0;
        DqDeleteBtn.IsEnabled = rows.Count > 0 && !_busy;
        TabDelete.Content = rows.Count > 0 ? $"Delete queue ({rows.Count})" : "Delete queue";
        DqTotals.Text = rows.Count == 0 ? "Empty."
            : $"{Ui.N(rows.Count, "item", "items")} · {PathUtil.FormatBytes(rows.Sum(r => r.Entry.Size))} · only copies: {rows.Count(r => r.Entry.OnlyCopy)} · permanent: {rows.Count(r => r.FullPath != null && !r.Recycle)}"
              + (rows.Any(r => r.FullPath == null) ? $" · {rows.Count(r => r.FullPath == null)} waiting for the target to be connected" : "");
    }

    /// <summary>What to queue: the item's side, full path and, for the backup side, its path inside the target.</summary>
    sealed record QueueAsk(DeleteSide Side, string FullPath, bool IsFolder, bool OnlyCopy, string Reason);

    async Task AddToQueue(List<QueueAsk> asks, string from, int notApplicable, string notApplicableWhy)
    {
        if (asks.Count == 0)
        {
            Win.ShowToast(notApplicable > 0 ? "Nothing added: " + notApplicableWhy + "." : "Select rows first.", error: true);
            return;
        }
        var root = _root;
        List<DeleteEntry> made;
        try
        {
            made = await Task.Run(() => asks.Select(a =>
            {
                var e = new DeleteEntry
                {
                    Side = a.Side,
                    IsFolder = a.IsFolder,
                    OnlyCopy = a.OnlyCopy,
                    OnlyCopyReason = a.Reason,
                    AddedFrom = from,
                    Path = a.Side == DeleteSide.Pc ? a.FullPath : Path.GetRelativePath(root!, a.FullPath),
                };
                if (a.IsFolder)
                {
                    var scan = Scanner.Scan(a.FullPath, new ScanOptions());
                    e.FileCount = scan.Files.Count;
                    e.Size = scan.Files.Values.Sum(f => f.Size);
                }
                else
                {
                    var fi = new FileInfo(a.FullPath);
                    if (!fi.Exists) return null;
                    e.Size = fi.Length;
                    e.LastWriteUtc = fi.LastWriteTimeUtc;
                }
                return e;
            }).Where(e => e != null).Cast<DeleteEntry>().ToList());
        }
        catch (Exception ex) { await Dialogs.Message(Win, "Couldn't add to the delete queue", ex.Message, error: true); return; }

        int added = 0, already = 0;
        var queued = new HashSet<(DeleteSide, string)>(_t.DeleteQueue.Select(q => (q.Side, q.Path.ToLowerInvariant())));
        foreach (var e in made)
        {
            if (!queued.Add((e.Side, e.Path.ToLowerInvariant()))) { already++; continue; }
            _t.DeleteQueue.Add(e);
            added++;
        }
        Store.SaveTargets();
        LoadDeleteQueue();
        Win.ShowToast($"Added {Ui.N(added, "item", "items")} to the delete queue" + (already > 0 ? $" ({already} already there)" : "") + (notApplicable > 0 ? $" · {notApplicable} skipped: {notApplicableWhy}" : ""));
    }

    // ---------- from the Compare results ----------

    void CtxQueuePc(object? s, RoutedEventArgs e) => _ = QueueFromCompare(DeleteSide.Pc);
    void CtxQueueBackup(object? s, RoutedEventArgs e) => _ = QueueFromCompare(DeleteSide.Backup);

    async Task QueueFromCompare(DeleteSide side)
    {
        if (side == DeleteSide.Backup && _root == null) { Win.ShowToast("Connect the target first.", error: true); return; }
        var asks = new List<QueueAsk>();
        int na = 0;
        foreach (var r in SelectedRows)
        {
            var st = r.Item.Status;
            if (side == DeleteSide.Pc)
            {
                if (st is ItemStatus.OnlyInBackup or ItemStatus.OnlyInBackupFolder) { na++; continue; }
                bool foundElsewhere = r.FoundElsewhere?.StartsWith("already") == true;
                var (only, why) = st switch
                {
                    ItemStatus.New or ItemStatus.NewFolder when !foundElsewhere => (true, "not in the backup"),
                    ItemStatus.Modified => (true, "the backup has a different version"),
                    _ => (false, ""),
                };
                asks.Add(new QueueAsk(DeleteSide.Pc, r.SourcePath, r.Item.IsFolder, only, why));
            }
            else
            {
                if (st is ItemStatus.New or ItemStatus.NewFolder) { na++; continue; }
                var (only, why) = st switch
                {
                    ItemStatus.OnlyInBackup or ItemStatus.OnlyInBackupFolder => (true, "not on the PC"),
                    ItemStatus.Modified => (true, "the PC has a different version"),
                    _ => (false, ""),
                };
                asks.Add(new QueueAsk(DeleteSide.Backup, r.BackupPath, r.Item.IsFolder, only, why));
            }
        }
        await AddToQueue(asks, "Compare: " + (_currentSource?.Display ?? ""), na,
            side == DeleteSide.Pc ? "only in the backup, not on the PC" : "not in the backup yet");
    }

    // ---------- from the Find copies results ----------

    void FindQueuePc(object? s, RoutedEventArgs e) => _ = QueueFromFind(DeleteSide.Pc);
    void FindQueueBackup(object? s, RoutedEventArgs e) => _ = QueueFromFind(DeleteSide.Backup);

    async Task QueueFromFind(DeleteSide side)
    {
        if (side == DeleteSide.Backup && _root == null) { Win.ShowToast("Connect the target first.", error: true); return; }
        var asks = new List<QueueAsk>();
        int na = 0;
        foreach (var r in FindGrid.SelectedItems.OfType<FindRow>())
        {
            var st = r.Item.Status;
            if (side == DeleteSide.Pc)
            {
                bool only = st is FindStatus.NotFound or FindStatus.Similar;
                asks.Add(new QueueAsk(DeleteSide.Pc, r.Item.Query.SourcePath, false, only, st == FindStatus.Similar ? "the backup only has a different version" : only ? "not found in Path B" : ""));
            }
            else
            {
                if (r.BackedUp && FoundCopyPath(r) is string backedUp) { asks.Add(new QueueAsk(DeleteSide.Backup, backedUp, false, false, "")); continue; } // the copy just made
                if (r.Item.Locations.Count == 0) { na++; continue; }
                foreach (var loc in r.Item.Locations)
                    asks.Add(new QueueAsk(DeleteSide.Backup, Path.Combine(r.BRoot, loc), false, st == FindStatus.Similar, st == FindStatus.Similar ? "the PC file is a different version" : ""));
            }
        }
        await AddToQueue(asks, "Find copies", na, "no copy found in Path B");
    }

    // ---------- the queue ----------

    List<DeleteRow> SelectedDq => DqGrid.SelectedItems.OfType<DeleteRow>().ToList();

    void DqRemoveClick(object? s, RoutedEventArgs e)
    {
        var sel = SelectedDq;
        if (sel.Count == 0) { Win.ShowToast("Select items to remove from the queue.", error: true); return; }
        foreach (var r in sel) _t.DeleteQueue.Remove(r.Entry);
        Store.SaveTargets();
        LoadDeleteQueue();
        Win.ShowToast($"Removed {Ui.N(sel.Count, "item", "items")} from the queue (nothing deleted)");
    }

    async void DqClearClick(object? s, RoutedEventArgs e)
    {
        if (_t.DeleteQueue.Count == 0) return;
        bool ok = await Dialogs.Confirm(Win, "Clear the delete queue?", "All items are removed from the queue. Nothing is deleted.", okText: "Clear queue");
        if (!ok) return;
        _t.DeleteQueue.Clear();
        Store.SaveTargets();
        LoadDeleteQueue();
    }

    void DqOpenClick(object? s, RoutedEventArgs e)
    {
        if (SelectedDq.FirstOrDefault()?.FullPath is string p) MainWindow.OpenInExplorer(p, select: true);
    }

    async void DqDeleteClick(object? s, RoutedEventArgs e)
    {
        if (_busy || _t.DeleteQueue.Count == 0) return;
        var rows = (DqGrid.ItemsSource as List<DeleteRow>) ?? new();
        var ready = rows.Where(r => r.FullPath != null).ToList();
        var waiting = rows.Count - ready.Count;
        if (ready.Count == 0) { await Dialogs.Message(Win, "Nothing can be deleted now", "The queued backup items need the target to be connected."); return; }
        var only = ready.Where(r => r.Entry.OnlyCopy).ToList();
        var perm = ready.Where(r => !r.Recycle).ToList();

        var d = new DialogWindow("Delete these items?", 720);
        d.Body.Children.Add(Ui.Text($"Delete {Ui.N(ready.Count, "item", "items")} ({PathUtil.FormatBytes(ready.Sum(r => r.Entry.Size))}). Each one is checked first: anything that changed since you queued it is skipped and stays in the queue." + (waiting > 0 ? $" {waiting} backup items wait until the target is connected." : "")));
        if (perm.Count > 0)
            d.Body.Children.Add(Ui.Err($"{Ui.N(perm.Count, "item is", "items are")} on a drive without a Recycle Bin: {(perm.Count == 1 ? "it is" : "they are")} deleted PERMANENTLY and can't be undone."));
        if (only.Count > 0)
            d.Body.Children.Add(Ui.Err($"{Ui.N(only.Count, "item is", "items are")} the ONLY known copy (see the list). Deleting {(only.Count == 1 ? "it" : "them")} may lose {(only.Count == 1 ? "it" : "them")} for good."));
        if (perm.Count == 0 && only.Count == 0)
            d.Body.Children.Add(Ui.Ok("Every item goes to the Recycle Bin and has another copy."));
        d.Body.Children.Add(Ui.List(ready.Select(r => $"{(r.Entry.Side == DeleteSide.Pc ? "PC    " : "Backup")}  {(r.Recycle ? "bin " : "PERM")}  {(r.Entry.OnlyCopy ? "ONLY " : "     ")}  {r.FullPath}{(r.Entry.IsFolder ? "\\  (" + Ui.N(r.Entry.FileCount, "file", "files") + ")" : "")}"), 280));
        CheckBox? understand = null;
        if (perm.Count > 0 || only.Count > 0)
        {
            understand = new CheckBox { Content = "I understand that some of these can't be recovered after deleting" };
            d.Body.Children.Add(understand);
        }
        bool go = false;
        d.AddButton("Cancel", "ghost", () => d.Close(), isDefault: true, isCancel: true);
        var del = d.AddButton($"Delete {Ui.N(ready.Count, "item", "items")}", "dangersolid", () => { go = true; d.Close(); });
        if (understand != null)
        {
            del.IsEnabled = false;
            understand.IsCheckedChanged += (_, _) => del.IsEnabled = understand.IsChecked == true;
        }
        await d.ShowDialog(Win);
        if (!go) return;

        var entries = ready.Select(r => r.Entry).ToList();
        var root = _root;
        var logPath = AppLogPath("delete");
        var log = new RunLog(logPath);
        log.Add($"Delete queue of {_t.Label}: {entries.Count} items");
        BeginWork("Deleting…");
        DeleteReport report;
        try { report = await Task.Run(() => _deleter.Run(entries, root, log)); }
        catch (Exception ex) { EndWork(); log.Dispose(); await Dialogs.Message(Win, "Delete failed", ex.Message, error: true); return; }
        EndWork();
        log.Dispose();

        foreach (var x in report.Deleted.Concat(report.Recycled)) _t.DeleteQueue.Remove(x);
        foreach (var (x, problem) in report.Skipped) x.LastProblem = problem;
        Store.SaveTargets();
        LoadDeleteQueue();
        var summary = $"{report.Recycled.Count:N0} to the Recycle Bin, {report.Deleted.Count:N0} permanently, {report.Skipped.Count:N0} skipped";
        AddHistory(HistoryKind.Delete, "Delete queue", summary, report.Recycled.Count + report.Deleted.Count, report.Recycled.Concat(report.Deleted).Sum(x => x.Size), report.Skipped.Count, false, log, logPath);
        if (_results.Count > 0) ClearResults("Files were deleted. Compare again (F5).");
        if (_findRows.Count > 0) { _findRows = new(); RebuildFind(); FindEmpty.Text = "Files were deleted. Search again (F5)."; }
        if (Tree.ItemsSource != null) LoadTree();
        await Dialogs.Message(Win, report.Skipped.Count > 0 ? "Deleted, some skipped" : "Deleted", summary,
            error: report.Skipped.Count > 0,
            list: report.Skipped.Count > 0 ? report.Skipped.Select(x => $"{DeleteEngine.FullPath(x.Entry, root) ?? x.Entry.Path}: {x.Problem}") : null);
    }
}
