using System.Text.Json.Serialization;

namespace McFileTracker.Core;

public enum TargetKind { Drive, Folder }

/// <summary>A backup destination: a whole drive, or one folder on a drive. Found again by its volume serial number,
/// so it keeps working when Windows gives the drive another letter.</summary>
public sealed class Target
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public TargetKind Kind { get; set; }
    /// <summary>Volume serial number (hex) of the drive the target lives on.</summary>
    public string VolumeSerial { get; set; } = "";
    /// <summary>Path inside the drive, without the drive letter ("" = drive root). Example: "Backups\Work".</summary>
    public string PathInVolume { get; set; } = "";
    /// <summary>Last known full path, shown when the drive isn't connected.</summary>
    public string LastKnownPath { get; set; } = "";
    /// <summary>The PC folder files are restored into and staged in for backup. Empty until chosen.</summary>
    public string DownloadPath { get; set; } = "";
    /// <summary>"Don't show again" on the download path question when this target is opened.</summary>
    public bool SkipDownloadPrompt { get; set; }
    /// <summary>Folders the user chose to ignore for this target (names, relative paths, wildcards * and ?).</summary>
    public List<string> IgnoredFolders { get; set; } = new();
    /// <summary>The user's ignored files: a name (anywhere) or a path from the compared folder (that file only).</summary>
    public List<string> IgnoredFiles { get; set; } = new();
    /// <summary>Where each of the rules above is used (key "folder:rule" or "file:rule"). A rule without an entry is
    /// used in Compare only.</summary>
    public Dictionary<string, IgnoreUse> IgnoreUsage { get; set; } = new();
    /// <summary>Named sets of ignore rules, used in Compare and/or Find copies, or linked to folder pairs.</summary>
    public List<IgnoreGroup> IgnoreGroups { get; set; } = new();
    /// <summary>The starter group ("Dev junk") was added once; it isn't added again after the user deletes it.</summary>
    public bool StarterGroupsAdded { get; set; }
    /// <summary>Old versions of videos larger than this (in MB) can be deleted instead of kept, after the user confirms.</summary>
    public double VideoLimitMb { get; set; } = 200;
    public List<Record> Records { get; set; } = new();
    public List<Preset> Presets { get; set; } = new();
    public DateTime? LastBackupUtc { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Files and folders waiting to be deleted after the user confirms.</summary>
    public List<DeleteEntry> DeleteQueue { get; set; } = new();
}

public enum DeleteSide { Pc, Backup }

/// <summary>A file or folder in the delete queue. Backup-side paths are stored relative to the target root, so they
/// still point to the right place when the drive gets another letter.</summary>
public sealed class DeleteEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DeleteSide Side { get; set; }
    /// <summary>PC side: the full path. Backup side: the path relative to the target root.</summary>
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public long Size { get; set; }
    public int FileCount { get; set; } = 1;
    /// <summary>File's last-write time when queued; it's checked again before deleting.</summary>
    public DateTime? LastWriteUtc { get; set; }
    /// <summary>No other copy of this (version of the) file is known: deleting it may lose it.</summary>
    public bool OnlyCopy { get; set; }
    public string OnlyCopyReason { get; set; } = "";
    public string AddedFrom { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Why it wasn't deleted last time (kept in the queue).</summary>
    public string? LastProblem { get; set; }
}

/// <summary>A folder pair: a folder on the PC compared with a folder inside the target.</summary>
public sealed class Record
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string PcFolder { get; set; } = "";
    /// <summary>Folder inside the target, relative to the target root ("" = the root itself).</summary>
    public string TargetSubPath { get; set; } = "";
    /// <summary>The ignore rules and groups this folder pair uses, each with its own Compare / Find copies ticks
    /// (separate from the ticks in Settings, which never reach folder pairs).</summary>
    public List<PairIgnoreLink> IgnoreLinks { get; set; } = new();
    /// <summary>Older versions linked groups here (both uses); moved into <see cref="IgnoreLinks"/> when loaded.</summary>
    public List<string> IgnoreGroupIds { get; set; } = new();
}

/// <summary>A rule (key "folder:rule" / "file:rule") or a group (its id) used by a folder pair, and where.</summary>
public sealed class PairIgnoreLink
{
    public bool Group { get; set; }
    public string Key { get; set; } = "";
    public bool Compare { get; set; } = true;
    public bool Find { get; set; } = true;
    /// <summary>This pair's own Find side ("A", "B" or "AB"), apart from the Custom side in Settings.</summary>
    public string FindSide { get; set; } = "A";
}

/// <summary>Where an ignore rule or group is used.</summary>
public sealed class IgnoreUse
{
    public bool Compare { get; set; } = true;
    public bool Find { get; set; }
    /// <summary>The folders the rule counts within ("Documents; Videos"); empty = from the compared folder.</summary>
    public string Within { get; set; } = "";
    /// <summary>Find copies (Custom): which side it leaves files out of ("A", "B" or "AB"); only when Find is on.
    /// Folder pairs have their own side on their link. Compare always uses both.</summary>
    public string FindSide { get; set; } = "A";
    /// <summary>Used in Check duplicates.</summary>
    public bool Dupes { get; set; }
}

/// <summary>A named set of folder and file rules (same syntax as the target's own list).</summary>
public sealed class IgnoreGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> Folders { get; set; } = new();
    public List<string> Files { get; set; } = new();
    /// <summary>Used in every comparison (and backup, restore) of the target.</summary>
    public bool Compare { get; set; } = true;
    /// <summary>Used in every Find copies search of the target.</summary>
    public bool Find { get; set; }
    /// <summary>A rule's own "Within" folders (key "folder:rule" or "file:rule"); it overrides <see cref="GroupWithin"/>.</summary>
    public Dictionary<string, string> Within { get; set; } = new();
    /// <summary>The "Within" for every rule of the group that has none of its own ("" = from the compared folder).</summary>
    public string GroupWithin { get; set; } = "";
    /// <summary>Find copies (Custom): which side the group leaves files out of ("A", "B" or "AB"); only when Find is on.</summary>
    public string FindSide { get; set; } = "A";
    /// <summary>Used in Check duplicates.</summary>
    public bool Dupes { get; set; }
}

/// <summary>A named set of records that can be compared and backed up together.</summary>
public sealed class Preset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> RecordIds { get; set; } = new();
}

public enum HistoryKind { Compare, Backup, Restore, Stage, Delete }

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TimeUtc { get; set; } = DateTime.UtcNow;
    public HistoryKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public int Files { get; set; }
    public long Bytes { get; set; }
    public int Errors { get; set; }
    public bool Cancelled { get; set; }
    public string? LogFile { get; set; }
    /// <summary>The first lines of the run's log, shown in the History tab.</summary>
    public List<string> Details { get; set; } = new();
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public bool VerifyCopies { get; set; } = true;
    public bool Notifications { get; set; } = true;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }
    public Dictionary<string, double> ColumnWidths { get; set; } = new();
    public string SortColumn { get; set; } = "Path";
    public bool SortDescending { get; set; }
}

public enum ItemStatus
{
    New,
    NewFolder,
    Modified,
    Unchanged,
    OnlyInBackup,
    OnlyInBackupFolder,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConflictPolicy { Skip, KeepBoth, Ask }

public static class VideoTypes
{
    public static readonly string[] Extensions = { ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".m4v", ".webm", ".ts", ".flv" };
    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}

public static class FileTypes
{
    public static readonly (string Name, string[] Ext)[] Groups =
    {
        ("Images", new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".arw", ".dng", ".svg", ".ico", ".psd" }),
        ("Videos", VideoTypes.Extensions),
        ("Audio", new[] { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus" }),
        ("Documents", new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".odt", ".ods", ".csv", ".epub" }),
        ("Archives", new[] { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso" }),
        ("Code", new[] { ".cs", ".js", ".ts", ".py", ".java", ".cpp", ".c", ".h", ".json", ".xml", ".html", ".css", ".sql", ".sh", ".ps1", ".yml", ".yaml" }),
    };

    public static string GroupOf(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var g in Groups)
            if (g.Ext.Contains(ext, StringComparer.OrdinalIgnoreCase)) return g.Name;
        return "Other";
    }
}
