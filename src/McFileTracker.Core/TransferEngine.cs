namespace McFileTracker.Core;

public sealed record TransferFile(string SourcePath, string DestPath, string DisplayRel, long Size);

public enum ConflictChoice { Skip, KeepBoth }

public sealed class TransferReport
{
    public List<string> Copied { get; } = new();
    public List<string> Skipped { get; } = new();
    public List<string> RenamedCopies { get; } = new();
    public List<string> Errors { get; } = new();
    public long BytesCopied { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>Copies files onto the PC: restores from a target (which is only read) and stages dropped files into the
/// download path. Existing files at the destination are never overwritten.</summary>
public sealed class TransferEngine
{
    public bool Verify { get; init; } = true;
    public PauseGate Pause { get; } = new();
    public event Action<CopyProgress>? Progress;

    /// <summary>Restore plan: every selected file, and every file under each selected folder, goes to the same
    /// relative path under <paramref name="destRoot"/>. Only the folders leading to them are created.</summary>
    public static List<TransferFile> PlanRestore(string targetRoot, IEnumerable<string> selectedRels, IgnoreRules rules, string destRoot, CancellationToken ct = default)
    {
        var plan = new Dictionary<string, TransferFile>(PathUtil.Cmp);
        foreach (var raw in selectedRels)
        {
            var rel = PathUtil.CleanRel(raw);
            var abs = rel.Length == 0 ? targetRoot : Path.Combine(targetRoot, rel);
            if (File.Exists(abs))
            {
                plan[rel] = new TransferFile(abs, Path.Combine(destRoot, rel), rel, new FileInfo(abs).Length);
            }
            else if (Directory.Exists(abs))
            {
                var scan = Scanner.Scan(abs, new ScanOptions { Rules = rules.WithRoot(targetRoot, rel), IgnoreAppFoldersAtRoot = rel.Length == 0 }, ct);
                foreach (var f in scan.Files.Values)
                {
                    var full = PathUtil.JoinRel(rel, f.RelPath);
                    if (IsAppLogs(full)) continue;
                    plan[full] = new TransferFile(Path.Combine(abs, f.RelPath), Path.Combine(destRoot, full), full, f.Size);
                }
            }
        }
        return plan.Values.OrderBy(f => f.DisplayRel, PathUtil.Cmp).ToList();
    }

    /// <summary>Folder-only plan: for each ticked folder, that folder's path; for each ticked file, its folder's path.
    /// Only the path from the target root down to it, never the folders inside it. Paths not in the target are left out.</summary>
    public static List<string> PlanFolders(string targetRoot, IEnumerable<string> selectedRels)
    {
        var set = new SortedSet<string>(PathUtil.Cmp);
        foreach (var raw in selectedRels)
        {
            var rel = PathUtil.CleanRel(raw);
            if (rel.Length == 0) continue;
            var abs = Path.Combine(targetRoot, rel);
            var folder = Directory.Exists(abs) ? rel : File.Exists(abs) ? PathUtil.ParentRel(rel) : null;
            if (string.IsNullOrEmpty(folder) || IsAppLogs(folder + "\\")) continue;
            set.Add(folder);
        }
        // "a\b" is part of "a\b\c": keep only the deepest paths
        return set.Where(f => !set.Any(o => o.Length > f.Length && o.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public sealed record FolderReport(List<string> Created, List<string> AlreadyThere, List<string> Errors);

    /// <summary>Creates the folders (and the folders leading to them) under <paramref name="destRoot"/>. Existing
    /// folders are left as they are; nothing is deleted, and no files are created.</summary>
    public static FolderReport CreateFolders(string destRoot, IEnumerable<string> folderRels)
    {
        var report = new FolderReport(new(), new(), new());
        foreach (var rel in folderRels)
        {
            var path = Path.Combine(destRoot, rel);
            try
            {
                if (File.Exists(path)) throw new IOException("A file with this name is already there.");
                if (Directory.Exists(path)) { report.AlreadyThere.Add(rel); continue; }
                Directory.CreateDirectory(path);
                report.Created.Add(rel);
            }
            catch (Exception ex) { report.Errors.Add($"{rel}: {ex.Message}"); }
        }
        return report;
    }

    static bool IsAppLogs(string rel) =>
        rel.StartsWith(IgnoreRules.AppFolder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Staging plan: dropped files go straight into <paramref name="destRoot"/>; dropped folders keep their name and contents.</summary>
    public static List<TransferFile> PlanStage(IEnumerable<string> dropped, string destRoot, CancellationToken ct = default)
    {
        var plan = new List<TransferFile>();
        var rules = new IgnoreRules();
        foreach (var path in dropped)
        {
            var p = PathUtil.Normalize(path);
            if (File.Exists(p))
            {
                plan.Add(new TransferFile(p, Path.Combine(destRoot, Path.GetFileName(p)), Path.GetFileName(p), new FileInfo(p).Length));
            }
            else if (Directory.Exists(p))
            {
                var name = Path.GetFileName(p);
                if (string.IsNullOrEmpty(name)) continue; // a whole drive
                var scan = Scanner.Scan(p, new ScanOptions { Rules = rules }, ct);
                foreach (var f in scan.Files.Values.OrderBy(f => f.RelPath, PathUtil.Cmp))
                {
                    var rel = PathUtil.JoinRel(name, f.RelPath);
                    plan.Add(new TransferFile(Path.Combine(p, f.RelPath), Path.Combine(destRoot, rel), rel, f.Size));
                }
            }
        }
        return plan;
    }

    public static long SpaceAfter(string destRoot, IEnumerable<TransferFile> files)
    {
        var vol = VolumeInfo.ForPath(destRoot);
        if (vol == null) return -1;
        return vol.FreeBytes - files.Sum(f => f.Size) - 64L * 1024 * 1024;
    }

    /// <param name="ask">for <see cref="ConflictPolicy.Ask"/>: called with the file's path, returns the choice and whether to use it for the rest</param>
    public async Task<TransferReport> RunAsync(IReadOnlyList<TransferFile> files, ConflictPolicy policy, Func<TransferFile, Task<(ConflictChoice Choice, bool ForAll)>>? ask, RunLog log, CancellationToken ct)
    {
        var report = new TransferReport();
        var p = new CopyProgress { FilesTotal = files.Count, BytesTotal = files.Sum(f => f.Size) };
        ConflictChoice? remembered = policy switch { ConflictPolicy.Skip => ConflictChoice.Skip, ConflictPolicy.KeepBoth => ConflictChoice.KeepBoth, _ => null };
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm");
        log.Add($"Started: {files.Count:N0} files, {PathUtil.FormatBytes(p.BytesTotal)}");

        foreach (var f in files)
        {
            if (ct.IsCancellationRequested) { report.Cancelled = true; break; }
            p.CurrentFile = f.DisplayRel;
            Progress?.Invoke(p);
            var dest = f.DestPath;
            if (File.Exists(dest) || Directory.Exists(dest))
            {
                var choice = remembered;
                if (choice == null && ask != null)
                {
                    var (c, all) = await ask(f).ConfigureAwait(false);
                    choice = c;
                    if (all) remembered = c;
                }
                if (choice != ConflictChoice.KeepBoth)
                {
                    report.Skipped.Add(f.DisplayRel);
                    log.Add($"SKIPPED  {f.DisplayRel}: already exists at the destination");
                    p.FilesDone++;
                    p.BytesDone += f.Size;
                    continue;
                }
                dest = FileCopier.FreeName(dest, "copied " + stamp);
            }

            var temp = FileCopier.TempPathFor(dest);
            long before = p.BytesDone;
            try
            {
                await Task.Run(() => FileCopier.CopyToTemp(f.SourcePath, temp, Verify, ct, Pause, n => { p.BytesDone += n; Progress?.Invoke(p); }), CancellationToken.None).ConfigureAwait(false);
                File.Move(temp, dest, overwrite: false);
                report.BytesCopied += f.Size;
                if (dest != f.DestPath)
                {
                    report.RenamedCopies.Add(dest);
                    log.Add($"COPIED   {f.DisplayRel} → {Path.GetFileName(dest)} (kept both)");
                }
                else log.Add($"COPIED   {f.DisplayRel}");
                report.Copied.Add(f.DisplayRel);
            }
            catch (OperationCanceledException)
            {
                FileCopier.TryDelete(temp);
                p.BytesDone = before;
                report.Cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                FileCopier.TryDelete(temp);
                p.BytesDone = before + f.Size;
                report.Errors.Add($"{f.DisplayRel}: {ex.Message}");
                log.Add($"ERROR    {f.DisplayRel}: {ex.Message}");
            }
            p.FilesDone++;
            Progress?.Invoke(p);
        }
        if (report.Cancelled) log.Add("Cancelled by you.");
        log.Add($"Copied {report.Copied.Count:N0}, skipped {report.Skipped.Count:N0}, {report.Errors.Count:N0} errors");
        return report;
    }
}
