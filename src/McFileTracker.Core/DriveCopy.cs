using System.Text.Json;
using System.Text.Json.Serialization;

namespace McFileTracker.Core;

/// <summary>A target's settings and history as saved on its own drive.</summary>
public sealed record SavedTarget(Target Target, DateTime SavedUtc, string SavedFrom, List<HistoryEntry> History, string Root);

/// <summary>Keeps a copy of each target's settings (and history) on the target itself, in _MCFileTracker\target.json and
/// _MCFileTracker\history.json, so they travel with the drive: if this PC's app data is lost, or the app runs on another
/// PC, they can be restored from the drive. Never deletes anything; writes only those two files.</summary>
public static class DriveCopy
{
    public const string Format = "mcfiletracker-drive-settings";
    public const int Version = 1;
    public const string SettingsName = "target.json";
    public const string HistoryName = "history.json";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    sealed class SettingsModel
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public DateTime SavedUtc { get; set; }
        public string SavedFrom { get; set; } = "";
        public string Note { get; set; } = "";
        public Target? Target { get; set; }
    }

    public static string FolderFor(string root) => Path.Combine(root, IgnoreRules.AppFolder);

    /// <summary>A deep copy (the delete queue stays on the PC).</summary>
    public static Target Clone(Target t)
    {
        var c = JsonSerializer.Deserialize<Target>(JsonSerializer.Serialize(t, Json), Json)!;
        c.DeleteQueue = new();
        return c;
    }

    /// <summary>Writes the target's settings and, when given, its history to <paramref name="root"/>\_MCFileTracker.
    /// A file whose content hasn't changed isn't written again. Returns false when the drive can't be written.</summary>
    public static bool Write(string root, Target target, IEnumerable<HistoryEntry>? history)
    {
        try
        {
            if (!Directory.Exists(root)) return false;
            var folder = FolderFor(root);
            Directory.CreateDirectory(folder);
            var t = Clone(target);
            var settingsPath = Path.Combine(folder, SettingsName);
            var targetJson = JsonSerializer.Serialize(t, Json);
            var old = ReadModel(settingsPath);
            if (old?.Target == null || JsonSerializer.Serialize(old.Target, Json) != targetJson)
            {
                var model = new SettingsModel
                {
                    Format = Format, Version = Version, SavedUtc = DateTime.UtcNow, SavedFrom = Environment.MachineName,
                    Note = "MC File Tracker Manager: this target's settings, kept on the drive so they can be restored. Safe to keep.",
                    Target = t,
                };
                WriteAtomic(settingsPath, JsonSerializer.Serialize(model, Json));
            }
            if (history != null)
            {
                // log file paths only mean something on the PC that made them
                var list = history.Select(e =>
                {
                    var c = JsonSerializer.Deserialize<HistoryEntry>(JsonSerializer.Serialize(e, Json), Json)!;
                    c.LogFile = c.LogFile == null ? null : Path.GetFileName(c.LogFile);
                    return c;
                }).ToList();
                var historyPath = Path.Combine(folder, HistoryName);
                var text = JsonSerializer.Serialize(list, Json);
                if (!File.Exists(historyPath) || File.ReadAllText(historyPath) != text) WriteAtomic(historyPath, text);
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Reads the settings saved on a drive (or target folder), or null when there are none (or they can't be read).</summary>
    public static SavedTarget? Read(string root)
    {
        try
        {
            var folder = FolderFor(root);
            var model = ReadModel(Path.Combine(folder, SettingsName));
            if (model?.Target == null || model.Format != Format || model.Version > Version) return null;
            var t = model.Target;
            if (string.IsNullOrWhiteSpace(t.Id) || string.IsNullOrWhiteSpace(t.VolumeSerial)) return null;
            t.PathInVolume = PathUtil.CleanRel(t.PathInVolume ?? "");
            t.Records ??= new();
            t.Presets ??= new();
            t.IgnoredFolders ??= new();
            t.IgnoredFiles ??= new();
            t.IgnoreUsage ??= new();
            t.IgnoreGroups ??= new();
            foreach (var r in t.Records) r.IgnoreGroupIds ??= new();
            t.DeleteQueue = new();
            if (t.VideoLimitMb < 1) t.VideoLimitMb = 200;
            List<HistoryEntry> history = new();
            var hp = Path.Combine(folder, HistoryName);
            if (File.Exists(hp))
            {
                try { history = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(hp), Json) ?? new(); }
                catch { history = new(); }
                history.RemoveAll(e => e == null || string.IsNullOrEmpty(e.Id));
            }
            return new SavedTarget(t, model.SavedUtc, model.SavedFrom ?? "", history, root);
        }
        catch { return null; }
    }

    /// <summary>Settings saved on connected drives (or the extra folders given) that belong right there and that the app
    /// doesn't know yet: candidates to restore.</summary>
    public static List<SavedTarget> FindUnknown(IReadOnlyList<VolumeInfo> volumes, IEnumerable<Target> known, IEnumerable<string>? extraRoots = null, bool driveRoots = true)
    {
        var found = new List<SavedTarget>();
        var knownList = known.ToList();
        var roots = (driveRoots ? volumes.Select(v => v.Root) : Enumerable.Empty<string>()).Concat(extraRoots ?? Array.Empty<string>());
        foreach (var root in roots.Distinct(PathUtil.Cmp))
        {
            var saved = Read(root);
            if (saved == null) continue;
            // it must describe this very place (the same drive serial and folder), not a copy of the files from elsewhere
            var at = TargetLocator.FindRoot(saved.Target, volumes);
            if (at == null || !PathUtil.Cmp.Equals(PathUtil.Normalize(at), PathUtil.Normalize(root))) continue;
            if (TargetTransfer.FindExisting(knownList, saved.Target) != null) continue;
            found.Add(saved);
        }
        return found;
    }

    static SettingsModel? ReadModel(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<SettingsModel>(File.ReadAllText(path), Json) : null; }
        catch { return null; }
    }

    static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
