using System.Runtime.InteropServices;

namespace McFileTracker.Core;

public sealed class DeleteReport
{
    public List<DeleteEntry> Deleted { get; } = new();
    public List<DeleteEntry> Recycled { get; } = new();
    public List<(DeleteEntry Entry, string Problem)> Skipped { get; } = new();
}

/// <summary>Deletes the queued files and folders the user confirmed. Each one is checked first: it must still exist and
/// be unchanged since it was queued, otherwise it's skipped. Goes to the Recycle Bin where the drive has one.</summary>
public sealed class DeleteEngine
{
    /// <summary>False forces permanent deletion (used by the tests, so they don't fill the Recycle Bin).</summary>
    public bool AllowRecycle { get; init; } = Environment.GetEnvironmentVariable("MCFT_NO_RECYCLE") != "1";

    /// <summary>Full path of an entry now; null for a backup entry when the target isn't connected.</summary>
    public static string? FullPath(DeleteEntry e, string? targetRoot) =>
        e.Side == DeleteSide.Pc ? e.Path : targetRoot == null ? null : System.IO.Path.Combine(targetRoot, e.Path);

    /// <summary>True when Windows has a Recycle Bin for the drive (fixed drives). Removable drives usually don't:
    /// deleting there is permanent.</summary>
    public bool WillRecycle(string fullPath)
    {
        if (!AllowRecycle || !OperatingSystem.IsWindows()) return false;
        var vol = VolumeInfo.ForPath(fullPath);
        return vol?.Type == DriveType.Fixed;
    }

    /// <summary>Why the entry can't be deleted now, or null when it's still exactly as queued.</summary>
    public static string? Check(DeleteEntry e, string? full, string? targetRoot)
    {
        if (full == null) return "The target isn't connected.";
        var root = System.IO.Path.GetPathRoot(full);
        if (PathUtil.Cmp.Equals(PathUtil.Normalize(full), PathUtil.Normalize(root ?? ""))) return "That's a whole drive.";
        if (e.Side == DeleteSide.Backup)
        {
            var rel = PathUtil.CleanRel(e.Path);
            if (rel.Length == 0) return "That's the whole target.";
            if (rel.Split('\\')[0].Equals(IgnoreRules.AppFolder, StringComparison.OrdinalIgnoreCase)) return "That's the app's log folder.";
        }
        else if (targetRoot != null && PathUtil.IsSameOrInside(targetRoot, full)) return "The backup target is inside it.";

        if (e.IsFolder)
        {
            if (!Directory.Exists(full)) return "It's gone already.";
            var scan = Scanner.Scan(full, new ScanOptions());
            if (scan.Files.Count != e.FileCount || scan.Files.Values.Sum(f => f.Size) != e.Size)
                return $"It changed since you queued it (now {scan.Files.Count:N0} files, {PathUtil.FormatBytes(scan.Files.Values.Sum(f => f.Size))}).";
            return null;
        }
        if (!File.Exists(full)) return "It's gone already.";
        var fi = new FileInfo(full);
        if (fi.Length != e.Size) return $"Its size changed since you queued it ({PathUtil.FormatBytes(e.Size)} → {PathUtil.FormatBytes(fi.Length)}).";
        if (e.LastWriteUtc is DateTime t && (fi.LastWriteTimeUtc - t).Duration() > Comparer.Tolerance) return "It was modified since you queued it.";
        return null;
    }

    public DeleteReport Run(IEnumerable<DeleteEntry> entries, string? targetRoot, RunLog log)
    {
        var report = new DeleteReport();
        foreach (var e in entries)
        {
            var full = FullPath(e, targetRoot);
            var problem = Check(e, full, targetRoot);
            if (problem != null)
            {
                report.Skipped.Add((e, problem));
                log.Add($"SKIPPED  {full ?? e.Path}: {problem}");
                continue;
            }
            try
            {
                if (WillRecycle(full!))
                {
                    RecycleBin.Send(full!);
                    if (File.Exists(full) || Directory.Exists(full)) throw new IOException("Windows didn't move it to the Recycle Bin.");
                    report.Recycled.Add(e);
                    log.Add($"RECYCLED {full}");
                }
                else
                {
                    if (e.IsFolder)
                    {
                        foreach (var f in Directory.EnumerateFiles(full!, "*", SearchOption.AllDirectories))
                            File.SetAttributes(f, FileAttributes.Normal);
                        Directory.Delete(full!, recursive: true);
                    }
                    else
                    {
                        File.SetAttributes(full!, FileAttributes.Normal);
                        File.Delete(full!);
                    }
                    report.Deleted.Add(e);
                    log.Add($"DELETED  {full} (permanently)");
                }
            }
            catch (Exception ex)
            {
                report.Skipped.Add((e, ex.Message));
                log.Add($"ERROR    {full}: {ex.Message}");
            }
        }
        return report;
    }
}

/// <summary>Moves a file or folder to the Windows Recycle Bin. If Windows can't recycle it (too big, no bin), it asks
/// before deleting it permanently instead of doing that silently.</summary>
public static class RecycleBin
{
    const uint FO_DELETE = 0x0003;
    const ushort FOF_SILENT = 0x0004;
    const ushort FOF_NOCONFIRMATION = 0x0010;
    const ushort FOF_ALLOWUNDO = 0x0040;
    const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    public static void Send(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING,
        };
        int r = SHFileOperation(ref op);
        if (r != 0) throw new IOException($"Couldn't move it to the Recycle Bin (error {r}).");
        if (op.fAnyOperationsAborted) throw new IOException("Cancelled: it was not deleted.");
    }
}
