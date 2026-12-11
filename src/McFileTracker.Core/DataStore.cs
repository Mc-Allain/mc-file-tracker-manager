using System.Text.Json;
using System.Text.Json.Serialization;

namespace McFileTracker.Core;

/// <summary>Saves the app's data as JSON in %APPDATA%\MCFileTracker (or the folder in MCFT_DATA_DIR, used for testing).
/// Files are written to a temporary name and then swapped in, so a crash never leaves a half-written file.</summary>
public sealed class DataStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
    const int MaxHistory = 500;
    /// <summary>Earlier versions of targets.json kept in backups\, newest first.</summary>
    public const int MaxBackups = 10;
    /// <summary>A new backup at most this often while the app runs (plus one per run), so ten of them reach back a while.</summary>
    static readonly TimeSpan BackupEvery = TimeSpan.FromMinutes(10);
    bool _backedUpThisRun;

    /// <summary>Raised after targets.json is saved (the app copies the settings onto the connected targets).</summary>
    public event Action? TargetsSaved;
    /// <summary>Raised after a target's history changed.</summary>
    public event Action<string>? HistoryChanged;

    public string Folder { get; }
    public AppSettings Settings { get; private set; } = new();
    public List<Target> Targets { get; private set; } = new();

    public DataStore(string? folder = null)
    {
        Folder = folder
            ?? Environment.GetEnvironmentVariable("MCFT_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MCFileTracker");
        Directory.CreateDirectory(Folder);
        Settings = Read<AppSettings>("settings.json") ?? new();
        Targets = Read<List<Target>>("targets.json") ?? new();
        foreach (var t in Targets) IgnoreSets.EnsureStarter(t); // saved with the next change
    }

    public string LogsFolder => Path.Combine(Folder, "logs");

    T? Read<T>(string name) where T : class
    {
        var path = Path.Combine(Folder, name);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch
        {
            // unreadable: keep it aside instead of overwriting it, and start empty
            try { File.Copy(path, path + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: false); } catch { }
            return null;
        }
    }

    void Write<T>(string name, T value)
    {
        var path = Path.Combine(Folder, name);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, path, overwrite: true);
    }

    public void SaveSettings() => Write("settings.json", Settings);

    public void SaveTargets()
    {
        BackUpTargets(force: false);
        Write("targets.json", Targets);
        TargetsSaved?.Invoke();
    }

    public string BackupsFolder => Path.Combine(Folder, "backups");

    /// <summary>Keeps a copy of targets.json as it is now (before a save changes it): once per run, then at most every
    /// 10 minutes, only when it differs from the newest copy. The newest 10 are kept.</summary>
    public void BackUpTargets(bool force)
    {
        try
        {
            var current = Path.Combine(Folder, "targets.json");
            if (!File.Exists(current)) return;
            var backups = ListBackupFiles();
            if (!force && _backedUpThisRun && backups.Count > 0 && DateTime.Now - File.GetLastWriteTime(backups[0]) < BackupEvery) return;
            var text = File.ReadAllText(current);
            if (backups.Count > 0 && File.ReadAllText(backups[0]) == text) { _backedUpThisRun = true; return; }
            Directory.CreateDirectory(BackupsFolder);
            var name = Path.Combine(BackupsFolder, $"targets_{DateTime.Now:yyyy-MM-dd_HHmmss}.json");
            if (File.Exists(name)) name = FileCopier.FreeName(name, "2");
            File.WriteAllText(name, text);
            _backedUpThisRun = true;
            foreach (var old in ListBackupFiles().Skip(MaxBackups)) { try { File.Delete(old); } catch { } }
        }
        catch { /* a backup must never stop a save */ }
    }

    List<string> ListBackupFiles() =>
        Directory.Exists(BackupsFolder)
            ? Directory.GetFiles(BackupsFolder, "targets_*.json").OrderByDescending(File.GetLastWriteTimeUtc).ThenByDescending(f => f, StringComparer.Ordinal).ToList()
            : new();

    /// <summary>The kept versions of targets.json, newest first, with what's in each (null when unreadable).</summary>
    public List<(string Path, DateTime Time, List<Target>? Targets)> ListBackups() =>
        ListBackupFiles().Select(f =>
        {
            List<Target>? targets = null;
            try { targets = JsonSerializer.Deserialize<List<Target>>(File.ReadAllText(f), Json); } catch { }
            return (f, File.GetLastWriteTime(f), targets);
        }).ToList();

    /// <summary>Puts a kept version back as targets.json (the current one is kept as a version first) and reloads.</summary>
    public void RestoreBackup(string backupPath)
    {
        var targets = JsonSerializer.Deserialize<List<Target>>(File.ReadAllText(backupPath), Json)
            ?? throw new InvalidDataException("That version can't be read.");
        BackUpTargets(force: true);
        Targets = targets;
        Write("targets.json", Targets);
        TargetsSaved?.Invoke();
    }

    string HistoryFile(string targetId) => Path.Combine("history", targetId + ".json");

    public List<HistoryEntry> LoadHistory(string targetId)
    {
        Directory.CreateDirectory(Path.Combine(Folder, "history"));
        return Read<List<HistoryEntry>>(HistoryFile(targetId)) ?? new();
    }

    public void AddHistory(string targetId, HistoryEntry entry)
    {
        var list = LoadHistory(targetId);
        list.Insert(0, entry);
        if (list.Count > MaxHistory) list.RemoveRange(MaxHistory, list.Count - MaxHistory);
        Write(HistoryFile(targetId), list);
        HistoryChanged?.Invoke(targetId);
    }

    public void ClearHistory(string targetId)
    {
        Write(HistoryFile(targetId), new List<HistoryEntry>());
        HistoryChanged?.Invoke(targetId);
    }

    /// <summary>Merges imported history into a target's: entries already here (same run) are kept once, the rest are
    /// added; newest first, at most 500. With <paramref name="logs"/>, each new entry's log text is written to the logs
    /// folder (a new name if one is already there) and the entry points to it; otherwise it has no log file here.
    /// Returns how many entries and log files were added.</summary>
    public (int Entries, int Logs) ImportHistory(string targetId, IEnumerable<HistoryEntry> imported, IReadOnlyDictionary<string, string>? logs)
    {
        var list = LoadHistory(targetId);
        var have = new HashSet<string>(list.Select(e => e.Id));
        int entries = 0, logCount = 0;
        foreach (var src in imported)
        {
            if (!have.Add(src.Id)) continue;
            var e = JsonSerializer.Deserialize<HistoryEntry>(JsonSerializer.Serialize(src, Json), Json)!;
            var name = string.IsNullOrEmpty(e.LogFile) ? null : Path.GetFileName(e.LogFile);
            e.LogFile = null;
            if (logs != null && logs.TryGetValue(e.Id, out var text))
            {
                Directory.CreateDirectory(LogsFolder);
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) name = $"imported_{e.Id}.log";
                var dest = Path.Combine(LogsFolder, name);
                if (File.Exists(dest)) dest = FileCopier.FreeName(dest, "imported");
                File.WriteAllText(dest, text);
                e.LogFile = dest;
                logCount++;
            }
            list.Add(e);
            entries++;
        }
        list = list.OrderByDescending(e => e.TimeUtc).Take(MaxHistory).ToList();
        Write(HistoryFile(targetId), list);
        if (entries > 0) HistoryChanged?.Invoke(targetId);
        return (entries, logCount);
    }

    /// <summary>Removes the target from the app only. Nothing on the drive is touched.</summary>
    public void RemoveTarget(Target t)
    {
        Targets.RemoveAll(x => x.Id == t.Id);
        SaveTargets();
    }
}

/// <summary>Finds where a target is right now, and checks folder choices against it.</summary>
public static class TargetLocator
{
    public enum State { Connected, NotConnected, FolderMissing }

    /// <summary>The target's current full path, or null when its drive isn't connected.</summary>
    public static string? FindRoot(Target t, IReadOnlyList<VolumeInfo>? volumes = null)
    {
        volumes ??= VolumeInfo.All();
        var vol = volumes.FirstOrDefault(v => v.Serial == t.VolumeSerial);
        if (vol == null) return null;
        return t.PathInVolume.Length == 0 ? vol.Root : Path.Combine(vol.Root, t.PathInVolume);
    }

    public static State GetState(Target t, IReadOnlyList<VolumeInfo>? volumes = null, string? root = null)
    {
        root ??= FindRoot(t, volumes);
        if (root == null) return State.NotConnected;
        return Directory.Exists(root) ? State.Connected : State.FolderMissing;
    }

    /// <summary>Builds a target for a folder (or drive root). Returns null and an error when it can't be used.</summary>
    public static Target? Create(string path, string label, TargetKind kind, IEnumerable<Target> existing, out string? error)
    {
        error = null;
        string full;
        try { full = PathUtil.Normalize(path); } catch (Exception ex) { error = ex.Message; return null; }
        if (!Directory.Exists(full)) { error = "That folder doesn't exist."; return null; }
        var vol = VolumeInfo.ForPath(full);
        if (vol == null) { error = "Can't read that drive's information (is it a network drive?). Only local and external drives are supported."; return null; }
        var inVolume = Path.GetRelativePath(vol.Root, full);
        if (inVolume == ".") inVolume = "";
        if (kind == TargetKind.Drive && inVolume.Length != 0) { error = "Pick the drive itself, not a folder on it."; return null; }
        if (kind == TargetKind.Folder && inVolume.Length == 0) { error = "That's a whole drive. Use Add drive for it, or pick a folder on it."; return null; }
        var dupe = existing.FirstOrDefault(t => t.VolumeSerial == vol.Serial && PathUtil.Cmp.Equals(t.PathInVolume, inVolume));
        if (dupe != null) { error = $"This is already added as \"{dupe.Label}\"."; return null; }
        var created = new Target
        {
            Label = string.IsNullOrWhiteSpace(label) ? (kind == TargetKind.Drive ? (vol.VolumeLabel.Length > 0 ? vol.VolumeLabel : vol.Root) : Path.GetFileName(full)) : label.Trim(),
            Kind = kind,
            VolumeSerial = vol.Serial,
            PathInVolume = inVolume,
            LastKnownPath = full,
        };
        IgnoreSets.EnsureStarter(created);
        return created;
    }

    /// <summary>Points an existing target at a new folder (e.g. after the drive was reformatted). Keeps everything else.</summary>
    public static string? Relink(Target t, string path, IEnumerable<Target> existing)
    {
        var other = existing.Where(x => x.Id != t.Id);
        var created = Create(path, t.Label, t.Kind, other, out var error);
        if (created == null) return error;
        t.VolumeSerial = created.VolumeSerial;
        t.PathInVolume = created.PathInVolume;
        t.LastKnownPath = created.LastKnownPath;
        return null;
    }

    /// <summary>Checks a PC folder used as a download path or a record source against the target. Returns an error when
    /// one is inside the other (the app would compare or copy a folder into itself), or null when fine.</summary>
    public static string? CheckNotNested(string pcFolder, string targetRoot)
    {
        if (PathUtil.IsSameOrInside(pcFolder, targetRoot)) return "This folder is inside the backup target. Pick a folder outside it.";
        if (PathUtil.IsSameOrInside(targetRoot, pcFolder)) return "The backup target is inside this folder. Pick a folder that doesn't contain the target.";
        return null;
    }

    /// <summary>For folder pairs and Find copies: only a PC folder inside the target (or the target itself) is refused. A PC
    /// folder that contains the target is fine; the target is skipped when it's read (see <see cref="SkipFor"/>).</summary>
    public static string? CheckNotInside(string pcFolder, string targetRoot) =>
        PathUtil.IsSameOrInside(pcFolder, targetRoot) ? "This folder is inside the backup target. Pick a folder outside it." : null;

    /// <summary>True when the target is somewhere inside the PC folder (not the same folder).</summary>
    public static bool Contains(string pcFolder, string targetRoot) =>
        PathUtil.IsSameOrInside(targetRoot, pcFolder) && !PathUtil.IsSameOrInside(pcFolder, targetRoot);

    /// <summary>The folders to skip when reading a PC folder: the target, when it's inside.</summary>
    public static IReadOnlyList<string> SkipFor(string pcFolder, string targetRoot) =>
        Contains(pcFolder, targetRoot) ? new[] { PathUtil.Normalize(targetRoot) } : Array.Empty<string>();

    /// <summary>True when the PC folder is on the same drive as the target: if that drive fails, both copies are lost.</summary>
    public static bool SameDrive(string pcFolder, string targetRoot)
    {
        var a = VolumeInfo.ForPath(pcFolder);
        var b = VolumeInfo.ForPath(targetRoot);
        return a != null && b != null && a.Serial == b.Serial;
    }

    /// <summary>Checks a record's folder inside the target.</summary>
    public static string? CheckSubPath(string subPath)
    {
        var s = PathUtil.CleanRel(subPath);
        if (s.Contains(':') || s.Split('\\').Any(p => p == "..")) return "Pick a folder inside the target.";
        var first = s.Split('\\')[0];
        if (IgnoreRules.TargetRootFolders.Contains(first, PathUtil.Cmp)) return $"\"{first}\" is the app's own folder in the target. Pick another folder.";
        return null;
    }

    public static void WriteMarker(string root, Target t)
    {
        try
        {
            var path = Path.Combine(root, IgnoreRules.MarkerFile);
            if (File.Exists(path)) return;
            File.WriteAllText(path, JsonSerializer.Serialize(new { app = "MC File Tracker Manager", note = "Marks this folder as a backup target. Safe to keep.", label = t.Label, id = t.Id }, new JsonSerializerOptions { WriteIndented = true }));
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
        catch { /* read-only drive: the volume serial still identifies it */ }
    }
}
