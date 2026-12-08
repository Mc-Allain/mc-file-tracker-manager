using System.Text.Json;
using System.Text.Json.Serialization;

namespace McFileTracker.Core;

/// <summary>Export and import of targets and their settings (records, presets, ignored folders, video limit, download
/// path). Only settings: no history, and nothing on any drive is read or written.</summary>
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
    }

    public static void Export(IEnumerable<Target> targets, string path)
    {
        var model = new FileModel
        {
            Format = Format,
            Version = Version,
            ExportedUtc = DateTime.UtcNow,
            ExportedFrom = Environment.MachineName,
            Targets = targets.Select(Clone).Select(t => { t.DeleteQueue = new(); return t; }).ToList(), // the delete queue stays on this PC
        };
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(model, Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Reads an export file. Throws with a readable message when it isn't one.</summary>
    public static List<Target> Read(string path)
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
            if (t.VideoLimitMb < 1) t.VideoLimitMb = 200;
            if (string.IsNullOrWhiteSpace(t.Label)) t.Label = "Imported target";
        }
        return model.Targets;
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
        existing.VideoLimitMb = t.VideoLimitMb;
        existing.Records = t.Records;
        existing.Presets = t.Presets;
        if (t.LastBackupUtc > existing.LastBackupUtc || existing.LastBackupUtc == null) existing.LastBackupUtc = t.LastBackupUtc;
        if (existing.LastKnownPath.Length == 0) existing.LastKnownPath = t.LastKnownPath;
    }

    static Target Clone(Target t) => JsonSerializer.Deserialize<Target>(JsonSerializer.Serialize(t, Json), Json)!;
}
