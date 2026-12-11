namespace McFileTracker.Core;

/// <summary>One line of a comparison: a file, or a whole folder that exists on only one side.</summary>
public sealed class CompareItem
{
    public ItemStatus Status { get; init; }
    /// <summary>Path relative to the two compared folders.</summary>
    public string RelPath { get; init; } = "";
    /// <summary>Source size for New/Modified/Unchanged, backup size for Only-in-backup; total size for folders.</summary>
    public long Size { get; set; }
    public long? BackupSize { get; init; }
    public DateTime? SourceTimeUtc { get; init; }
    public DateTime? BackupTimeUtc { get; init; }
    /// <summary>Modified, and the copy in the backup is the newer one: copying would replace newer with older.</summary>
    public bool BackupIsNewer { get; init; }
    public List<CompareItem> Children { get; } = new();
    public int FileCount => Children.Count == 0 ? 1 : Children.Count;
    public bool IsFolder => Status is ItemStatus.NewFolder or ItemStatus.OnlyInBackupFolder;
    public bool CanBackUp => Status is ItemStatus.New or ItemStatus.NewFolder or ItemStatus.Modified;
}

/// <summary>What is compared: a PC folder against a folder inside a target.</summary>
public sealed class CompareSession
{
    public string Name { get; init; } = "";
    /// <summary>The folder pair compared (null for the download path).</summary>
    public string? RecordId { get; init; }
    public string SourceRoot { get; init; } = "";
    /// <summary>The target's root folder (where _versions and _MCFileTracker live).</summary>
    public string TargetRoot { get; init; } = "";
    /// <summary>Compared folder inside the target, relative to <see cref="TargetRoot"/> ("" = the root).</summary>
    public string TargetSubPath { get; init; } = "";
    public string TargetCompareRoot => TargetSubPath.Length == 0 ? TargetRoot : Path.Combine(TargetRoot, TargetSubPath);
}

public sealed class CompareResult
{
    public CompareSession Session { get; init; } = new();
    public List<CompareItem> Items { get; } = new();
    public ScanResult Source { get; init; } = new();
    public ScanResult Backup { get; init; } = new();
    public bool FatTimes { get; init; }

    public int Count(ItemStatus s) => Items.Where(i => i.Status == s).Sum(i => i.FileCount);
    public long Bytes(ItemStatus s) => Items.Where(i => i.Status == s).Sum(i => i.Size);
}

public static class Comparer
{
    /// <summary>FAT/exFAT store times in 2-second steps; NTFS copies keep them exactly. 2 s covers both.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2);

    public static bool SameTime(DateTime a, DateTime b, bool fat)
    {
        var diff = (a - b).Duration();
        if (diff <= Tolerance) return true;
        // FAT/exFAT drives can show times shifted by exactly one hour around daylight-saving changes
        return fat && (diff - TimeSpan.FromHours(1)).Duration() <= Tolerance;
    }

    public static CompareResult Compare(CompareSession session, ScanOptions sourceOpts, ScanOptions backupOpts, CancellationToken ct = default, Action<string>? progress = null)
    {
        progress?.Invoke($"Scanning {session.SourceRoot}…");
        var src = Scanner.Scan(session.SourceRoot, sourceOpts, ct, n => progress?.Invoke($"Scanning {session.SourceRoot}… {n:N0} files"));
        progress?.Invoke($"Scanning {session.TargetCompareRoot}…");
        var dst = Scanner.Scan(session.TargetCompareRoot, backupOpts, ct, n => progress?.Invoke($"Scanning {session.TargetCompareRoot}… {n:N0} files"));
        bool fat = (VolumeInfo.ForPath(session.SourceRoot)?.IsFat ?? false) || (VolumeInfo.ForPath(session.TargetRoot)?.IsFat ?? false);
        return Build(session, src, dst, fat);
    }

    /// <summary>The same comparison with more folders ignored, without scanning again: files and folders under an
    /// ignored folder are dropped from both sides and the result is built again.</summary>
    public static CompareResult Reapply(CompareResult r, IgnoreRules rules, IgnoreRules? backupRules = null) =>
        Build(r.Session, Without(r.Source, rules), Without(r.Backup, backupRules ?? rules), r.FatTimes);

    static ScanResult Without(ScanResult s, IgnoreRules rules)
    {
        var o = new ScanResult { Root = s.Root, RootExists = s.RootExists, SkippedOnlineOnly = s.SkippedOnlineOnly, SkippedLinks = s.SkippedLinks, IgnoredFolders = s.IgnoredFolders };
        o.Errors.AddRange(s.Errors);
        o.SkippedFolders.AddRange(s.SkippedFolders);
        foreach (var (k, v) in s.Files) if (!rules.IsUnderIgnored(k, false)) o.Files[k] = v;
        foreach (var d in s.Dirs) if (!rules.IsUnderIgnored(d, true)) o.Dirs.Add(d);
        return o;
    }

    public static CompareResult Build(CompareSession session, ScanResult src, ScanResult dst, bool fat)
    {
        var result = new CompareResult { Session = session, Source = src, Backup = dst, FatTimes = fat };
        var newGroups = new Dictionary<string, CompareItem>(PathUtil.Cmp);
        var goneGroups = new Dictionary<string, CompareItem>(PathUtil.Cmp);

        foreach (var f in src.Files.Values)
        {
            if (dst.Files.TryGetValue(f.RelPath, out var b))
            {
                bool same = f.Size == b.Size && SameTime(f.LastWriteUtc, b.LastWriteUtc, fat);
                result.Items.Add(new CompareItem
                {
                    Status = same ? ItemStatus.Unchanged : ItemStatus.Modified,
                    RelPath = f.RelPath, Size = f.Size, BackupSize = b.Size,
                    SourceTimeUtc = f.LastWriteUtc, BackupTimeUtc = b.LastWriteUtc,
                    BackupIsNewer = !same && b.LastWriteUtc > f.LastWriteUtc + Tolerance && !SameTime(f.LastWriteUtc, b.LastWriteUtc, fat),
                });
                continue;
            }
            var item = new CompareItem { Status = ItemStatus.New, RelPath = f.RelPath, Size = f.Size, SourceTimeUtc = f.LastWriteUtc };
            var top = TopMissingFolder(f.RelPath, dst.Dirs);
            if (top == null) { result.Items.Add(item); continue; }
            if (!newGroups.TryGetValue(top, out var g))
                newGroups[top] = g = new CompareItem { Status = ItemStatus.NewFolder, RelPath = top };
            g.Children.Add(item);
            g.Size += item.Size;
        }

        foreach (var b in dst.Files.Values)
        {
            if (src.Files.ContainsKey(b.RelPath)) continue;
            var item = new CompareItem { Status = ItemStatus.OnlyInBackup, RelPath = b.RelPath, Size = b.Size, BackupSize = b.Size, BackupTimeUtc = b.LastWriteUtc };
            var top = TopMissingFolder(b.RelPath, src.Dirs);
            if (top == null) { result.Items.Add(item); continue; }
            if (!goneGroups.TryGetValue(top, out var g))
                goneGroups[top] = g = new CompareItem { Status = ItemStatus.OnlyInBackupFolder, RelPath = top };
            g.Children.Add(item);
            g.Size += item.Size;
        }

        foreach (var g in newGroups.Values.Concat(goneGroups.Values))
        {
            g.Children.Sort((x, y) => PathUtil.Cmp.Compare(x.RelPath, y.RelPath));
            result.Items.Add(g);
        }
        result.Items.Sort((x, y) => PathUtil.Cmp.Compare(x.RelPath, y.RelPath));
        return result;
    }

    /// <summary>The highest folder in the file's path that the other side doesn't have, or null when its folder exists there.</summary>
    static string? TopMissingFolder(string fileRel, HashSet<string> otherDirs)
    {
        var parent = PathUtil.ParentRel(fileRel);
        if (parent.Length == 0) return null;
        int idx = 0;
        while (true)
        {
            int next = parent.IndexOf('\\', idx);
            var ancestor = next < 0 ? parent : parent[..next];
            if (!otherDirs.Contains(ancestor)) return ancestor;
            if (next < 0) return null;
            idx = next + 1;
        }
    }
}
