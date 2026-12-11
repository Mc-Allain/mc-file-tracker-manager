using System.Text.Json;
using System.Text.Json.Serialization;

namespace McFileTracker.Core;

/// <summary>One target's history in an export file, and (optionally) the full text of its runs' log files.</summary>
public sealed class TargetHistory
{
    public string TargetId { get; set; } = "";
    public List<HistoryEntry> Entries { get; set; } = new();
    /// <summary>History entry id → the full log file's text (only when "include full log files" was ticked).</summary>
    public Dictionary<string, string> Logs { get; set; } = new();
}

/// <summary>What to export for a target: its settings, and optionally its history and log files.</summary>
public sealed record ExportItem(Target Target, List<HistoryEntry>? History = null, bool Logs = false);

public sealed class ExportReport
{
    public int Targets { get; set; }
    public int HistoryEntries { get; set; }
    public int LogsIncluded { get; set; }
    /// <summary>Log files the history points to that no longer exist on this PC.</summary>
    public int LogsMissing { get; set; }
}

/// <summary>An export file as read: its targets and the history saved with them (by target id).</summary>
public sealed class ImportFile
{
    public List<Target> Targets { get; init; } = new();
    public Dictionary<string, TargetHistory> History { get; init; } = new();
}

/// <summary>Export and import of targets and their settings (records, presets, ignored folders and files, video limit,
/// download path), and optionally their history and full log files. Nothing on any drive is read or written.</summary>
public static class TargetTransfer
{
    public const string Format = "mcfiletracker-targets";
    public const int Version = 1;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    sealed class FileModel
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public DateTime ExportedUtc { get; set; }
        public string ExportedFrom { get; set; } = "";
        public List<Target> Targets { get; set; } = new();
        /// <summary>Only for the targets whose history was ticked. Older versions of the app ignore it.</summary>
        public List<TargetHistory> History { get; set; } = new();
    }

    public static void Export(IEnumerable<Target> targets, string path) => Export(targets.Select(t => new ExportItem(t)), path);

    public static ExportReport Export(IEnumerable<ExportItem> items, string path)
    {
        var report = new ExportReport();
        var model = new FileModel
        {
            Format = Format,
            Version = Version,
            ExportedUtc = DateTime.UtcNow,
            ExportedFrom = Environment.MachineName,
        };
        foreach (var item in items)
        {
            var t = Clone(item.Target);
            t.DeleteQueue = new(); // the delete queue stays on this PC
            model.Targets.Add(t);
            report.Targets++;
            if (item.History is not { Count: > 0 } hist) continue;
            var th = new TargetHistory { TargetId = t.Id };
            foreach (var e in hist)
            {
                var copy = JsonSerializer.Deserialize<HistoryEntry>(JsonSerializer.Serialize(e, Json), Json)!;
                if (item.Logs && !string.IsNullOrEmpty(e.LogFile))
                {
                    if (File.Exists(e.LogFile)) { th.Logs[e.Id] = File.ReadAllText(e.LogFile); report.LogsIncluded++; }
                    else report.LogsMissing++;
                }
                // a log path only means something on this PC; the importer sets its own
                copy.LogFile = copy.LogFile == null ? null : Path.GetFileName(copy.LogFile);
                th.Entries.Add(copy);
            }
            report.HistoryEntries += th.Entries.Count;
            model.History.Add(th);
        }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(model, Json));
        File.Move(tmp, path, overwrite: true);
        return report;
    }

    /// <summary>The size of the log files the history points to (for the "large export" warning).</summary>
    public static (int Count, long Bytes) LogFilesSize(IEnumerable<HistoryEntry> history)
    {
        int n = 0; long bytes = 0;
        foreach (var e in history)
            if (!string.IsNullOrEmpty(e.LogFile) && File.Exists(e.LogFile)) { n++; bytes += new FileInfo(e.LogFile).Length; }
        return (n, bytes);
    }

    /// <summary>Reads an export file's targets. Throws with a readable message when it isn't one.</summary>
    public static List<Target> Read(string path) => ReadFile(path).Targets;

    /// <summary>Reads an export file: targets and any history saved with them.</summary>
    public static ImportFile ReadFile(string path)
    {
        FileModel? model;
        try { model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), Json); }
        catch (JsonException) { throw new InvalidDataException("This isn't an MC File Tracker export file (it can't be read)."); }
        if (model == null || model.Format != Format) throw new InvalidDataException("This isn't an MC File Tracker export file.");
        if (model.Version > Version) throw new InvalidDataException("This file was made by a newer version of the app. Update the app to import it.");
        foreach (var t in model.Targets)
        {
            if (string.IsNullOrWhiteSpace(t.VolumeSerial)) throw new InvalidDataException($"\"{t.Label}\" in the file has no drive serial number.");
            t.PathInVolume = PathUtil.CleanRel(t.PathInVolume ?? "");
            t.Records ??= new();
            t.Presets ??= new();
            t.IgnoredFolders ??= new();
            t.IgnoredFiles ??= new();
            t.IgnoreUsage ??= new();
            t.IgnoreGroups ??= new();
            foreach (var r in t.Records) r.IgnoreGroupIds ??= new();
            if (t.VideoLimitMb < 1) t.VideoLimitMb = 200;
            if (string.IsNullOrWhiteSpace(t.Label)) t.Label = "Imported target";
        }
        var history = new Dictionary<string, TargetHistory>();
        foreach (var h in model.History ?? new())
        {
            if (h == null || string.IsNullOrEmpty(h.TargetId) || !model.Targets.Any(t => t.Id == h.TargetId)) continue;
            h.Entries ??= new();
            h.Logs ??= new();
            h.Entries.RemoveAll(e => e == null || string.IsNullOrEmpty(e.Id));
            history[h.TargetId] = h;
        }
        return new ImportFile { Targets = model.Targets, History = history };
    }

    /// <summary>The target already in the app for the same drive and folder, if any.</summary>
    public static Target? FindExisting(IEnumerable<Target> existing, Target imported) =>
        existing.FirstOrDefault(t => t.VolumeSerial == imported.VolumeSerial && PathUtil.Cmp.Equals(t.PathInVolume, imported.PathInVolume));

    /// <summary>PC folders in the target's settings that don't exist on this PC.</summary>
    public static List<string> MissingPcFolders(Target t)
    {
        var list = new List<string>();
        if (!string.IsNullOrEmpty(t.DownloadPath) && !Directory.Exists(t.DownloadPath)) list.Add($"Download path: {t.DownloadPath}");
        foreach (var r in t.Records)
            if (!Directory.Exists(r.PcFolder)) list.Add($"Folder pair \"{r.Name}\": {r.PcFolder}");
        return list;
    }

    /// <summary>Adds an imported target to the list. Its id is kept unless another target already uses it.</summary>
    public static Target AddNew(List<Target> targets, Target imported)
    {
        var t = Clone(imported);
        if (targets.Any(x => x.Id == t.Id)) t.Id = Guid.NewGuid().ToString("N");
        targets.Add(t);
        return t;
    }

    /// <summary>Replaces an existing target's settings with the imported ones. Its id (and so its history) stays.</summary>
    public static void Replace(Target existing, Target imported)
    {
        var t = Clone(imported);
        existing.Label = t.Label;
        existing.Kind = t.Kind;
        existing.DownloadPath = t.DownloadPath;
        existing.IgnoredFolders = t.IgnoredFolders;
        existing.IgnoredFiles = t.IgnoredFiles;
        existing.IgnoreUsage = t.IgnoreUsage;
        existing.IgnoreGroups = t.IgnoreGroups;
        existing.StarterGroupsAdded = existing.StarterGroupsAdded || t.StarterGroupsAdded;
        existing.VideoLimitMb = t.VideoLimitMb;
        existing.Records = t.Records;
        existing.Presets = t.Presets;
        if (t.LastBackupUtc > existing.LastBackupUtc || existing.LastBackupUtc == null) existing.LastBackupUtc = t.LastBackupUtc;
        if (existing.LastKnownPath.Length == 0) existing.LastKnownPath = t.LastKnownPath;
    }

    static Target Clone(Target t) => JsonSerializer.Deserialize<Target>(JsonSerializer.Serialize(t, Json), Json)!;
}
