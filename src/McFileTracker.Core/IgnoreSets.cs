namespace McFileTracker.Core;

/// <summary>Works out which of a target's ignore rules apply where. A rule or group applies when it's ticked for
/// Compare (comparing, backing up, the restore tree) or Find copies; a group linked to a folder pair also applies
/// whenever that pair is compared or searched. The built-in rules always apply (they're part of <see cref="IgnoreRules"/>).</summary>
public static class IgnoreSets
{
    public static string FolderKey(string rule) => "folder:" + rule;
    public static string FileKey(string rule) => "file:" + rule;

    public static IgnoreUse UseOf(Target t, string rule, bool file) =>
        t.IgnoreUsage.TryGetValue(file ? FileKey(rule) : FolderKey(rule), out var u) ? u : new IgnoreUse();

    public static void SetUse(Target t, string rule, bool file, bool? compare = null, bool? find = null)
    {
        var key = file ? FileKey(rule) : FolderKey(rule);
        var u = UseOf(t, rule, file);
        var copy = new IgnoreUse { Compare = compare ?? u.Compare, Find = find ?? u.Find };
        if (copy.Compare && !copy.Find) t.IgnoreUsage.Remove(key); // the default needs no entry
        else t.IgnoreUsage[key] = copy;
    }

    /// <summary>When a rule is renamed or removed, its usage goes with it.</summary>
    public static void MoveUse(Target t, string oldRule, string? newRule, bool file)
    {
        var oldKey = file ? FileKey(oldRule) : FolderKey(oldRule);
        if (!t.IgnoreUsage.Remove(oldKey, out var u) || newRule == null) return;
        t.IgnoreUsage[file ? FileKey(newRule) : FolderKey(newRule)] = u;
    }

    /// <summary>The groups linked to a folder pair (that still exist).</summary>
    public static List<IgnoreGroup> LinkedGroups(Target t, Record? pair) =>
        pair == null ? new() : pair.IgnoreGroupIds.Select(id => t.IgnoreGroups.FirstOrDefault(g => g.Id == id)).Where(g => g != null).Cast<IgnoreGroup>().ToList();

    /// <summary>The rules for comparing (and backing up) the given folder pair, or the download path when null.</summary>
    public static IgnoreRules ForCompare(Target t, Record? pair = null)
    {
        var (folders, files) = Collect(t, pair, find: false);
        return new IgnoreRules(folders, files);
    }

    /// <summary>The rules for a Find copies search with the given folder pair (null = Custom), plus this session's own lists.</summary>
    public static IgnoreRules ForFind(Target t, Record? pair, IEnumerable<string>? sessionFolders = null, IEnumerable<string>? sessionFiles = null)
    {
        var (folders, files) = Collect(t, pair, find: true);
        return new IgnoreRules(folders.Concat(sessionFolders ?? Array.Empty<string>()), files.Concat(sessionFiles ?? Array.Empty<string>()));
    }

    /// <summary>The rules (folders, files) that apply, from the target's list, its ticked groups and the pair's linked groups.</summary>
    public static (List<string> Folders, List<string> Files) Collect(Target t, Record? pair, bool find)
    {
        var folders = new List<string>();
        var files = new List<string>();
        foreach (var r in t.IgnoredFolders) if (Used(UseOf(t, r, false), find)) folders.Add(r);
        foreach (var r in t.IgnoredFiles) if (Used(UseOf(t, r, true), find)) files.Add(r);
        var groups = t.IgnoreGroups.Where(g => find ? g.Find : g.Compare).Concat(LinkedGroups(t, pair)).Distinct();
        foreach (var g in groups)
        {
            folders.AddRange(g.Folders);
            files.AddRange(g.Files);
        }
        return (folders.Distinct(PathUtil.Cmp).ToList(), files.Distinct(PathUtil.Cmp).ToList());
    }

    /// <summary>Names of the groups that apply (ticked for this use, or linked to the pair), for summaries.</summary>
    public static List<string> GroupNames(Target t, Record? pair, bool find) =>
        t.IgnoreGroups.Where(g => find ? g.Find : g.Compare).Concat(LinkedGroups(t, pair)).Distinct().Select(g => g.Name).ToList();

    static bool Used(IgnoreUse u, bool find) => find ? u.Find : u.Compare;

    /// <summary>The ready-made group every target gets once (off for both until the user ticks it).</summary>
    public static IgnoreGroup StarterGroup() => new()
    {
        Name = "Dev junk",
        Folders = { "node_modules", ".git", "bin", "obj" },
        Files = { "*.tmp" },
        Compare = false,
        Find = false,
    };

    /// <summary>Adds the starter group to a target that never had it. Returns true when it was added.</summary>
    public static bool EnsureStarter(Target t)
    {
        t.IgnoreUsage ??= new();
        t.IgnoreGroups ??= new();
        foreach (var r in t.Records) r.IgnoreGroupIds ??= new();
        if (t.StarterGroupsAdded) return false;
        if (!t.IgnoreGroups.Any(g => PathUtil.Cmp.Equals(g.Name, "Dev junk"))) t.IgnoreGroups.Add(StarterGroup());
        t.StarterGroupsAdded = true;
        return true;
    }
}
