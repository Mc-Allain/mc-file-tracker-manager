namespace McFileTracker.Core;

/// <summary>One file to back up: from the PC folder to the same relative place in the target (or, with
/// <paramref name="DestRelPath"/>, to another place under <paramref name="TargetSubPath"/>).</summary>
public sealed record BackupFile(string SourceRoot, string TargetRoot, string TargetSubPath, string RelPath, long Size, string? DestRelPath = null)
{
    public string SourcePath => Path.Combine(SourceRoot, RelPath);
    /// <summary>Path relative to the target root.</summary>
    public string TargetRel => PathUtil.JoinRel(TargetSubPath, DestRelPath ?? RelPath);
    public string DestPath => Path.Combine(TargetRoot, TargetRel);
}

/// <summary>A new version of a large video that has been copied (under a temporary name) but not put in place:
/// the user decides first whether the old version is deleted or kept.</summary>
public sealed class PendingVideo
{
    public BackupFile File { get; init; } = null!;
    public string TempPath { get; init; } = "";
    public long OldSize { get; init; }
    public DateTime OldTimeUtc { get; init; }
    public long NewSize { get; init; }
    /// <summary>Set by the user in the review. False (keep) unless they tick Delete.</summary>
    public bool DeleteOld { get; set; }
}

public sealed class BackupReport
{
    public List<string> Copied { get; } = new();
    public List<string> Replaced { get; } = new();
    public List<string> VersionsKept { get; } = new();
    public List<string> OldVideosDeleted { get; } = new();
    public List<string> Errors { get; } = new();
    public List<PendingVideo> PendingVideos { get; } = new();
    public List<string> VideosDiscarded { get; } = new();
    public long BytesCopied { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>Copies files to a target. Nothing in the target is ever overwritten or deleted by this class on its own:
/// a changed file's old version is moved to _versions, and an old large video is only deleted through
/// <see cref="FinishVideos"/> after the user ticked it.</summary>
public sealed class BackupEngine
{
    public bool Verify { get; init; } = true;
    public long VideoLimitBytes { get; init; } = 200L * 1024 * 1024;
    public PauseGate Pause { get; } = new();
    public event Action<CopyProgress>? Progress;

    public static long RequiredSpace(IEnumerable<BackupFile> files) => files.Sum(f => f.Size);

    /// <summary>Free space left on the target's drive after the copy, minus a 64 MB safety margin; negative = not enough.</summary>
    public static long SpaceAfter(string targetRoot, IEnumerable<BackupFile> files)
    {
        var vol = VolumeInfo.ForPath(targetRoot);
        if (vol == null) return -1;
        return vol.FreeBytes - RequiredSpace(files) - 64L * 1024 * 1024;
    }

    public static string VersionPathFor(string targetRoot, string targetRel, DateTime oldTimeUtc)
    {
        var dest = Path.Combine(targetRoot, IgnoreRules.VersionsFolder, targetRel);
        return FileCopier.FreeName(dest, oldTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss"));
    }

    public static string LogPathFor(string targetRoot, string kind) =>
        Path.Combine(targetRoot, IgnoreRules.AppFolder, "logs", $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{kind}.log");

    public BackupReport Run(IReadOnlyList<BackupFile> files, RunLog log, CancellationToken ct)
    {
        var report = new BackupReport();
        var p = new CopyProgress { FilesTotal = files.Count, BytesTotal = RequiredSpace(files) };
        log.Add($"Backup started: {files.Count:N0} files, {PathUtil.FormatBytes(p.BytesTotal)}");
        foreach (var f in files)
        {
            if (ct.IsCancellationRequested) { report.Cancelled = true; break; }
            p.CurrentFile = f.RelPath;
            Progress?.Invoke(p);
            var dest = f.DestPath;
            var temp = FileCopier.TempPathFor(dest);
            long before = p.BytesDone;
            try
            {
                if (!File.Exists(f.SourcePath)) throw new FileNotFoundException("The file is no longer on the PC.");
                if (Directory.Exists(dest)) throw new IOException("The backup has a folder with this file's name.");
                FileCopier.CopyToTemp(f.SourcePath, temp, Verify, ct, Pause, n => { p.BytesDone += n; Progress?.Invoke(p); });
                long newSize = new FileInfo(temp).Length;

                if (!File.Exists(dest))
                {
                    File.Move(temp, dest, overwrite: false);
                    report.Copied.Add(f.TargetRel);
                    log.Add($"COPIED   {f.TargetRel} ({PathUtil.FormatBytes(newSize)})");
                }
                else
                {
                    var old = new FileInfo(dest);
                    if (VideoTypes.IsVideo(dest) && old.Length > VideoLimitBytes)
                    {
                        report.PendingVideos.Add(new PendingVideo { File = f, TempPath = temp, OldSize = old.Length, OldTimeUtc = old.LastWriteTimeUtc, NewSize = newSize });
                        log.Add($"WAITING  {f.TargetRel}: new version copied; old version ({PathUtil.FormatBytes(old.Length)}) waits for your decision");
                    }
                    else
                    {
                        var version = ReplaceKeepingOld(f, temp, old.LastWriteTimeUtc);
                        report.Replaced.Add(f.TargetRel);
                        report.VersionsKept.Add(version);
                        log.Add($"UPDATED  {f.TargetRel}; old version kept as {Path.GetRelativePath(f.TargetRoot, version)}");
                    }
                }
                report.BytesCopied += newSize;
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
                report.Errors.Add($"{f.RelPath}: {ex.Message}");
                log.Add($"ERROR    {f.TargetRel}: {ex.Message}");
            }
            p.FilesDone++;
            Progress?.Invoke(p);
        }
        if (report.Cancelled) log.Add("Cancelled by you. Files finished before that are in the backup; the one in progress was not copied.");
        log.Add($"Copied {report.Copied.Count:N0} new, updated {report.Replaced.Count:N0}, {report.PendingVideos.Count:N0} large videos waiting, {report.Errors.Count:N0} errors");
        return report;
    }

    /// <summary>Moves the old file to _versions, then puts the new copy in place. If that fails, the old file goes back.</summary>
    static string ReplaceKeepingOld(BackupFile f, string temp, DateTime oldTimeUtc)
    {
        var dest = f.DestPath;
        var version = VersionPathFor(f.TargetRoot, f.TargetRel, oldTimeUtc);
        Directory.CreateDirectory(Path.GetDirectoryName(version)!);
        File.Move(dest, version, overwrite: false);
        try
        {
            File.Move(temp, dest, overwrite: false);
        }
        catch
        {
            File.Move(version, dest, overwrite: false);
            throw;
        }
        return version;
    }

    /// <summary>Applies the user's decisions for the large videos: Delete → the old version is removed and the new one
    /// takes its place; otherwise the old one is kept in _versions. Called only from the review the user confirmed.</summary>
    public void FinishVideos(BackupReport report, RunLog log)
    {
        foreach (var v in report.PendingVideos)
        {
            var dest = v.File.DestPath;
            try
            {
                if (!File.Exists(v.TempPath)) throw new IOException("The new copy is gone.");
                if (v.DeleteOld)
                {
                    // old → .mcft-old, new → real name, then delete the old one: the real name always holds a full file
                    var oldTemp = dest + IgnoreRules.OldSuffix;
                    if (File.Exists(oldTemp)) throw new IOException($"\"{oldTemp}\" already exists.");
                    File.Move(dest, oldTemp, overwrite: false);
                    try { File.Move(v.TempPath, dest, overwrite: false); }
                    catch { File.Move(oldTemp, dest, overwrite: false); throw; }
                    File.SetAttributes(oldTemp, FileAttributes.Normal);
                    File.Delete(oldTemp);
                    report.OldVideosDeleted.Add(v.File.TargetRel);
                    report.Replaced.Add(v.File.TargetRel);
                    log.Add($"UPDATED  {v.File.TargetRel}; old version ({PathUtil.FormatBytes(v.OldSize)}) DELETED as you chose");
                }
                else
                {
                    var version = ReplaceKeepingOld(v.File, v.TempPath, v.OldTimeUtc);
                    report.Replaced.Add(v.File.TargetRel);
                    report.VersionsKept.Add(version);
                    log.Add($"UPDATED  {v.File.TargetRel}; old version kept as {Path.GetRelativePath(v.File.TargetRoot, version)}");
                }
            }
            catch (Exception ex)
            {
                FileCopier.TryDelete(v.TempPath);
                report.Errors.Add($"{v.File.RelPath}: {ex.Message}");
                log.Add($"ERROR    {v.File.TargetRel}: {ex.Message} (the old version was left as it was)");
            }
        }
        report.PendingVideos.Clear();
    }

    /// <summary>The user cancelled the review: the new copies are removed and the old videos stay exactly as they were.</summary>
    public static void DiscardVideos(BackupReport report, RunLog log)
    {
        foreach (var v in report.PendingVideos)
        {
            FileCopier.TryDelete(v.TempPath);
            report.VideosDiscarded.Add(v.File.TargetRel);
            log.Add($"SKIPPED  {v.File.TargetRel}: review cancelled, the backup keeps its old version");
        }
        report.PendingVideos.Clear();
    }
}
