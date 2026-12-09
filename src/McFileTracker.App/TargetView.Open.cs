using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Interactivity;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Right-click › Open PC file / Open backup copy / Open found copy. PC files open directly; files in the backup
/// open as a temporary read-only copy, so the app that opens them can't change the backup.</summary>
public partial class TargetView
{
    /// <summary>Copies bigger than this show progress (and can be cancelled).</summary>
    const long BigOpenBytes = 200L * 1024 * 1024;

    /// <summary>For tests: gets the path instead of starting the file's app. Returns true when it handled it.</summary>
    public static Func<string, bool>? Launcher;

    void Launch(string path)
    {
        if (Launcher?.Invoke(path) == true) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Win.ShowToast($"Couldn't open {Path.GetFileName(path)}: {ex.Message}", error: true); }
    }

    void OpenPcFile(string path)
    {
        if (!File.Exists(path)) { Win.ShowToast("That file isn't on the PC (any more).", error: true); return; }
        Launch(path);
    }

    async Task OpenBackupCopy(string path, string what)
    {
        if (!File.Exists(path)) { Win.ShowToast($"That file isn't in the {what} (any more), or the target isn't connected.", error: true); return; }
        var name = Path.GetFileName(path);
        long size = new FileInfo(path).Length;
        string copy;
        if (size <= BigOpenBytes)
        {
            try { copy = await Task.Run(() => ReadOnlyCopy.Make(path)); }
            catch (Exception ex) { Win.ShowToast($"Couldn't copy {name}: {ex.Message}", error: true); return; }
        }
        else
        {
            if (_busy) { Win.ShowToast("Wait for the current task to finish: big files are copied first.", error: true); return; }
            var ct = BeginWork("Preparing a read-only copy…");
            var p = new CopyProgress { CurrentFile = name, FilesTotal = 1, BytesTotal = size };
            SetProgress(p);
            try { copy = await Task.Run(() => ReadOnlyCopy.Make(path, ct, (done, _) => p.BytesDone = done), ct); }
            catch (OperationCanceledException) { EndWork(); Win.ShowToast("Cancelled: nothing was opened."); return; }
            catch (Exception ex) { EndWork(); Win.ShowToast($"Couldn't copy {name}: {ex.Message}", error: true); return; }
            p.FilesDone = 1;
            EndWork();
        }
        Launch(copy);
        Win.ShowToast($"Opened a read-only copy of {name}: changes can't reach the {what}.");
    }

    // ---------- Compare ----------

    void CmpMenuOpening(object? s, CancelEventArgs e)
    {
        var r = ResultsGrid.SelectedItem as ResultRow;
        bool file = r != null && !r.Item.IsFolder;
        CtxOpenPcFile.IsEnabled = file && File.Exists(r!.SourcePath);
        CtxOpenBackupFile.IsEnabled = file && File.Exists(r!.BackupPath);
    }

    void CtxOpenPcFileClick(object? s, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r && !r.Item.IsFolder) OpenPcFile(r.SourcePath);
    }

    async void CtxOpenBackupFileClick(object? s, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r && !r.Item.IsFolder) await OpenBackupCopy(r.BackupPath, "backup");
    }

    // ---------- Find copies ----------

    void FindMenuOpening(object? s, CancelEventArgs e)
    {
        var r = SelectedFind;
        FindOpenPcFile.IsEnabled = r != null && File.Exists(r.Item.Query.SourcePath);
        FindOpenFoundFile.IsEnabled = r != null && r.Item.Locations.Count > 0 && File.Exists(Path.Combine(r.BRoot, r.Item.Locations[0]));
    }

    void FindOpenPcFileClick(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is FindRow r) OpenPcFile(r.Item.Query.SourcePath);
    }

    async void FindOpenFoundFileClick(object? s, RoutedEventArgs e)
    {
        if (SelectedFind is not FindRow r) return;
        if (r.Item.Locations.Count == 0) { Win.ShowToast("No copy was found for this file.", error: true); return; }
        await OpenBackupCopy(Path.Combine(r.BRoot, r.Item.Locations[0]), "target");
    }
}
