namespace McFileTracker.Core;

/// <summary>A Not found file from Find copies to back up: the file in Path A, and the folder in the target it goes under.</summary>
public sealed record FindBackupItem(string SourceRoot, string RelPath, long Size, string TargetRoot, string BaseSub);

/// <summary>Where each file goes, and (putting files directly in the folder) which names clash or were changed.</summary>
public sealed class FindBackupPlan
{
    public List<BackupFile> Files { get; } = new();
    /// <summary>File names used more than once among the ticked files in one destination folder, with their folders in Path A.</summary>
    public List<(string Name, List<string> Folders)> Clashes { get; } = new();
    /// <summary>Files that get another name: (path in Path A, new path relative to the target root).</summary>
    public List<(string From, string To)> Renamed { get; } = new();
}

/// <summary>Plans backing up files found missing by Find copies: keeping their folders from Path A under the chosen
/// folder, or putting them directly in it (then names used twice, or already there, get "name (2).ext").</summary>
public static class FindBackup
{
    public static FindBackupPlan Plan(IEnumerable<FindBackupItem> items, bool flat)
    {
        var plan = new FindBackupPlan();
        var list = items.OrderBy(i => i.TargetRoot, PathUtil.Cmp).ThenBy(i => i.BaseSub, PathUtil.Cmp).ThenBy(i => i.RelPath, PathUtil.Cmp).ToList();
        if (!flat)
        {
            foreach (var i in list) plan.Files.Add(new BackupFile(i.SourceRoot, i.TargetRoot, PathUtil.CleanRel(i.BaseSub), i.RelPath, i.Size));
            return plan;
        }
        foreach (var folder in list.GroupBy(i => (Root: PathUtil.Normalize(i.TargetRoot).ToLowerInvariant(), Sub: PathUtil.CleanRel(i.BaseSub).ToLowerInvariant())))
        {
            foreach (var same in folder.GroupBy(i => PathUtil.NameOf(i.RelPath).ToLowerInvariant()).Where(g => g.Count() > 1))
                plan.Clashes.Add((PathUtil.NameOf(same.First().RelPath),
                    same.Select(i => PathUtil.ParentRel(i.RelPath) is { Length: > 0 } p ? p + "\\" : "(top of Path A)").ToList()));
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in folder)
            {
                var sub = PathUtil.CleanRel(i.BaseSub);
                var name = PathUtil.NameOf(i.RelPath);
                var stem = Path.GetFileNameWithoutExtension(name);
                var ext = Path.GetExtension(name);
                var candidate = name;
                for (int n = 2; used.Contains(candidate) || File.Exists(Path.Combine(i.TargetRoot, PathUtil.JoinRel(sub, candidate))) || Directory.Exists(Path.Combine(i.TargetRoot, PathUtil.JoinRel(sub, candidate))); n++)
                    candidate = $"{stem} ({n}){ext}";
                used.Add(candidate);
                var file = new BackupFile(i.SourceRoot, i.TargetRoot, sub, i.RelPath, i.Size, candidate);
                plan.Files.Add(file);
                if (!PathUtil.Cmp.Equals(candidate, name)) plan.Renamed.Add((i.RelPath, file.TargetRel));
            }
        }
        return plan;
    }
}
