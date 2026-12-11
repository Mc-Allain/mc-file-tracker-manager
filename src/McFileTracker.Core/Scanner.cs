using System.IO.Enumeration;

namespace McFileTracker.Core;

public sealed record FileEntry(string RelPath, long Size, DateTime LastWriteUtc);

public sealed class ScanResult
{
    public string Root { get; init; } = "";
    public bool RootExists { get; init; }
    public Dictionary<string, FileEntry> Files { get; } = new(PathUtil.Cmp);
    /// <summary>Every folder found (relative), including empty ones. "" (the root) is not listed.</summary>
    public HashSet<string> Dirs { get; } = new(PathUtil.Cmp);
    public List<string> Errors { get; } = new();
    public int SkippedOnlineOnly { get; set; }
    public int SkippedLinks { get; set; }
    public int IgnoredFolders { get; set; }
    /// <summary>Folders skipped by <see cref="ScanOptions.SkipFolders"/> (the target, inside a PC folder).</summary>
    public List<string> SkippedFolders { get; } = new();
}

public sealed class ScanOptions
{
    public IgnoreRules Rules { get; init; } = new();
    /// <summary>Also leave out the app's own folders (_versions, _MCFileTracker) at the top level. Set when the
    /// compared folder is the target root.</summary>
    public bool IgnoreAppFoldersAtRoot { get; init; }
    /// <summary>Exact folders (full paths) never read: the backup target when it's inside the scanned PC folder.</summary>
    public IReadOnlyList<string> SkipFolders { get; init; } = Array.Empty<string>();
}

/// <summary>Lists files under a folder. Never follows symlinks or junctions, and skips OneDrive "online-only" files,
/// so a scan never triggers downloads or loops.</summary>
public static class Scanner
{
    const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    readonly struct Entry
    {
        public readonly string Name;
        public readonly bool IsDir;
        public readonly long Length;
        public readonly DateTime LastWriteUtc;
        public readonly FileAttributes Attributes;
        public Entry(ref FileSystemEntry e)
        {
            Name = e.FileName.ToString();
            IsDir = e.IsDirectory;
            Length = e.IsDirectory ? 0 : e.Length;
            LastWriteUtc = e.LastWriteTimeUtc.UtcDateTime;
            Attributes = e.Attributes;
        }
    }

    public static ScanResult Scan(string root, ScanOptions opt, CancellationToken ct = default, Action<int>? progress = null)
    {
        root = PathUtil.Normalize(root);
        var result = new ScanResult { Root = root, RootExists = Directory.Exists(root) };
        if (!result.RootExists) return result;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        var stack = new Stack<string>();
        stack.Push("");
        int count = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var rel = stack.Pop();
            var abs = rel.Length == 0 ? root : Path.Combine(root, rel);
            List<Entry> entries;
            try
            {
                entries = new FileSystemEnumerable<Entry>(abs, (ref FileSystemEntry e) => new Entry(ref e), enumOpts).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                result.Errors.Add($"Can't read folder \"{abs}\": {ex.Message}");
                continue;
            }

            foreach (var e in entries)
            {
                var childRel = PathUtil.JoinRel(rel, e.Name);
                if (e.IsDir)
                {
                    if (IsLink(e, Path.Combine(abs, e.Name))) { result.SkippedLinks++; continue; }
                    if (rel.Length == 0 && opt.IgnoreAppFoldersAtRoot && IgnoreRules.TargetRootFolders.Contains(e.Name, PathUtil.Cmp)) continue;
                    if (opt.SkipFolders.Count > 0 && opt.SkipFolders.Contains(PathUtil.Normalize(Path.Combine(abs, e.Name)), PathUtil.Cmp))
                    {
                        result.SkippedFolders.Add(childRel);
                        continue;
                    }
                    if (opt.Rules.IgnoreFolder(childRel)) { result.IgnoredFolders++; continue; }
                    result.Dirs.Add(childRel);
                    stack.Push(childRel);
                }
                else
                {
                    if (opt.Rules.IgnoreFile(e.Name, childRel)) continue;
                    if ((e.Attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0) { result.SkippedOnlineOnly++; continue; }
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(e, Path.Combine(abs, e.Name))) { result.SkippedLinks++; continue; }
                    result.Files[childRel] = new FileEntry(childRel, e.Length, e.LastWriteUtc);
                    if (++count % 500 == 0) progress?.Invoke(count);
                }
            }
        }
        progress?.Invoke(count);
        return result;
    }

    /// <summary>A symlink or junction. Other reparse points (e.g. OneDrive folders that are on this PC) are scanned normally.</summary>
    static bool IsLink(in Entry e, string fullPath)
    {
        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try
        {
            FileSystemInfo fi = e.IsDir ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
            return fi.LinkTarget != null;
        }
        catch { return true; } // unreadable reparse point: safest to leave it alone
    }
}
