namespace McFileTracker.Core;

/// <summary>Works out which of a target's ignore rules apply where. Without a folder pair (the download path, the
/// restore tree, Search whole backup, Find copies Custom) the rules and groups ticked in Settings apply. A folder pair
/// uses only what's linked to it, with its own Compare / Find copies ticks. The built-in rules always apply.</summary>
public static class IgnoreSets
{
    public static string FolderKey(string rule) => "folder:" + rule;
    public static string FileKey(string rule) => "file:" + rule;
    public static string RuleKey(string rule, bool file) => file ? FileKey(rule) : FolderKey(rule);

    // ---------- folder pair links ----------

    public static PairIgnoreLink? LinkOf(Record pair, bool group, string key) =>
        pair.IgnoreLinks.FirstOrDefault(l => l.Group == group && l.Key == key);

    /// <summary>Sets a pair's ticks for a rule or group (and its own Find side); with both off the link goes. Turning
    /// Find copies on without a side gives A.</summary>
    public static void SetLink(Record pair, bool group, string key, bool compare, bool find, string? findSide = null)
    {
        var old = LinkOf(pair, group, key);
        pair.IgnoreLinks.RemoveAll(l => l.Group == group && l.Key == key);
        var side = CleanSide(findSide ?? (old?.Find == true ? old.FindSide : "A"));
        if (compare || find) pair.IgnoreLinks.Add(new PairIgnoreLink { Group = group, Key = key, Compare = compare, Find = find, FindSide = side });
    }

    /// <summary>The folder pairs that use a rule or group (either tick).</summary>
    public static List<Record> PairsLinking(Target t, bool group, string key) =>
        t.Records.Where(r => r.IgnoreLinks.Any(l => l.Group == group && l.Key == key)).ToList();

    public static void Unlink(Target t, bool group, string key)
    {
        foreach (var r in t.Records) r.IgnoreLinks.RemoveAll(l => l.Group == group && l.Key == key);
    }

    public static IgnoreUse UseOf(Target t, string rule, bool file) =>
        t.IgnoreUsage.TryGetValue(file ? FileKey(rule) : FolderKey(rule), out var u) ? u : new IgnoreUse();

    public static void SetUse(Target t, string rule, bool file, bool? compare = null, bool? find = null, string? within = null, string? findSide = null, bool? dupes = null)
    {
        var key = file ? FileKey(rule) : FolderKey(rule);
        var u = UseOf(t, rule, file);
        var copy = new IgnoreUse
        {
            Compare = compare ?? u.Compare, Find = find ?? u.Find,
            Within = within != null ? IgnoreRules.CleanWithin(within) : u.Within,
            FindSide = findSide != null ? CleanSide(findSide) : CleanSide(u.FindSide),
            Dupes = dupes ?? u.Dupes,
        };
        if (copy.Compare && !copy.Find && !copy.Dupes && copy.Within.Length == 0 && copy.FindSide == "A") t.IgnoreUsage.Remove(key); // the default needs no entry
        else t.IgnoreUsage[key] = copy;
    }

    /// <summary>"A", "B" or "AB" (anything else = "A").</summary>
    public static string CleanSide(string? side) => side?.ToUpperInvariant() switch { "B" => "B", "AB" or "BA" or "A+B" or "A + B" or "BOTH" => "AB", _ => "A" };
    public static string SideText(string side) => CleanSide(side) switch { "B" => "B", "AB" => "A + B", _ => "A" };
    public static bool OnSide(string side, bool sideA) => CleanSide(side) is var s && (s == "AB" || s == (sideA ? "A" : "B"));

    public static string WithinOf(IgnoreGroup g, string rule, bool file) =>
        g.Within != null && g.Within.TryGetValue(file ? FileKey(rule) : FolderKey(rule), out var w) ? w : "";

    /// <summary>The Within a group rule uses: its own if it has one, otherwise the group's.</summary>
    public static string EffectiveWithin(IgnoreGroup g, string rule, bool file) =>
        WithinOf(g, rule, file) is { Length: > 0 } own ? own : g.GroupWithin ?? "";

    public static void SetWithin(IgnoreGroup g, string rule, bool file, string? within)
    {
        g.Within ??= new();
        var key = file ? FileKey(rule) : FolderKey(rule);
        var w = IgnoreRules.CleanWithin(within);
        if (w.Length == 0) g.Within.Remove(key); else g.Within[key] = w;
    }

    /// <summary>When a rule is renamed or removed, its usage and its folder pair links go with it.</summary>
    public static void MoveUse(Target t, string oldRule, string? newRule, bool file)
    {
        var oldKey = RuleKey(oldRule, file);
        if (t.IgnoreUsage.Remove(oldKey, out var u) && newRule != null) t.IgnoreUsage[RuleKey(newRule, file)] = u;
        foreach (var r in t.Records)
            foreach (var l in r.IgnoreLinks.Where(l => !l.Group && l.Key == oldKey).ToList())
            {
                if (newRule == null) r.IgnoreLinks.Remove(l);
                else l.Key = RuleKey(newRule, file);
            }
    }

    /// <summary>The groups a folder pair uses (either tick), that still exist.</summary>
    public static List<IgnoreGroup> LinkedGroups(Target t, Record? pair) =>
        pair == null ? new() : pair.IgnoreLinks.Where(l => l.Group).Select(l => t.IgnoreGroups.FirstOrDefault(g => g.Id == l.Key)).Where(g => g != null).Cast<IgnoreGroup>().ToList();

    /// <summary>The rules for comparing (and backing up) the given folder pair, or the download path when null.
    /// Use <see cref="IgnoreRules.WithRoot"/> with the scanned folder so "Within" rules know where they are.</summary>
    public static IgnoreRules ForCompare(Target t, Record? pair = null) => new(Collect(t, pair, find: false));

    /// <summary>The rules for a Find copies search with the given folder pair (null = Custom), plus this session's own lists.</summary>
    public static IgnoreRules ForFind(Target t, Record? pair, IEnumerable<string>? sessionFolders = null, IEnumerable<string>? sessionFiles = null) =>
        new(Collect(t, pair, find: true)
            .Concat((sessionFolders ?? Array.Empty<string>()).Select(r => new IgnoreSpec(r, false)))
            .Concat((sessionFiles ?? Array.Empty<string>()).Select(r => new IgnoreSpec(r, true))));

    /// <summary>The rules that apply (with their "Within"). Without a pair: the rules and groups ticked in Settings.
    /// With a pair: only the rules and groups linked to it and ticked there for this use.</summary>
    public static List<IgnoreSpec> Collect(Target t, Record? pair, bool find)
    {
        var (rules, groups) = Used(t, pair, find);
        var specs = rules.Select(x => new IgnoreSpec(x.Rule, x.File, UseOf(t, x.Rule, x.File).Within)).ToList();
        foreach (var g in groups)
        {
            specs.AddRange(g.Folders.Select(r => new IgnoreSpec(r, false, EffectiveWithin(g, r, false))));
            specs.AddRange(g.Files.Select(r => new IgnoreSpec(r, true, EffectiveWithin(g, r, true))));
        }
        return specs.Distinct().ToList();
    }

    /// <summary>The target's own rules and the groups that apply for this use (see <see cref="Collect"/>).</summary>
    public static (List<(string Rule, bool File)> Rules, List<IgnoreGroup> Groups) Used(Target t, Record? pair, bool find)
    {
        var all = t.IgnoredFolders.Select(r => (r, false)).Concat(t.IgnoredFiles.Select(r => (r, true))).ToList();
        if (pair == null)
            return (all.Where(x => Used(UseOf(t, x.Item1, x.Item2), find)).ToList(), t.IgnoreGroups.Where(g => find ? g.Find : g.Compare).ToList());
        bool On(PairIgnoreLink l) => find ? l.Find : l.Compare;
        var rules = all.Where(x => LinkOf(pair, false, RuleKey(x.Item1, x.Item2)) is { } l && On(l)).ToList();
        var groups = t.IgnoreGroups.Where(g => LinkOf(pair, true, g.Id) is { } l && On(l)).ToList();
        return (rules, groups);
    }

    /// <summary>The Find side of a rule or group where it's used: Custom's in Settings, or the folder pair's own.</summary>
    public static string FindSideOf(Target t, Record? pair, bool group, string key)
    {
        if (pair != null) return CleanSide(LinkOf(pair, group, key)?.FindSide);
        if (group) return CleanSide(t.IgnoreGroups.FirstOrDefault(g => g.Id == key)?.FindSide);
        return CleanSide(t.IgnoreUsage.TryGetValue(key, out var u) ? u.FindSide : "A");
    }

    /// <summary>The rules for one side of a Find copies search (each rule and group on its Find side there).</summary>
    public static List<IgnoreSpec> CollectFind(Target t, Record? pair, bool sideA)
    {
        var (rules, groups) = Used(t, pair, find: true);
        var specs = rules.Where(x => OnSide(FindSideOf(t, pair, false, RuleKey(x.Rule, x.File)), sideA))
            .Select(x => new IgnoreSpec(x.Rule, x.File, UseOf(t, x.Rule, x.File).Within)).ToList();
        foreach (var g in groups.Where(g => OnSide(FindSideOf(t, pair, true, g.Id), sideA)))
        {
            specs.AddRange(g.Folders.Select(r => new IgnoreSpec(r, false, EffectiveWithin(g, r, false))));
            specs.AddRange(g.Files.Select(r => new IgnoreSpec(r, true, EffectiveWithin(g, r, true))));
        }
        return specs.Distinct().ToList();
    }

    /// <summary>The rules and groups ticked Check duplicates in Settings.</summary>
    public static List<IgnoreSpec> CollectDupes(Target t)
    {
        var specs = t.IgnoredFolders.Where(r => UseOf(t, r, false).Dupes).Select(r => new IgnoreSpec(r, false, UseOf(t, r, false).Within))
            .Concat(t.IgnoredFiles.Where(r => UseOf(t, r, true).Dupes).Select(r => new IgnoreSpec(r, true, UseOf(t, r, true).Within))).ToList();
        foreach (var g in t.IgnoreGroups.Where(g => g.Dupes))
        {
            specs.AddRange(g.Folders.Select(r => new IgnoreSpec(r, false, EffectiveWithin(g, r, false))));
            specs.AddRange(g.Files.Select(r => new IgnoreSpec(r, true, EffectiveWithin(g, r, true))));
        }
        return specs.Distinct().ToList();
    }

    /// <summary>"Dev junk + 3 rules" ticked Check duplicates, or "".</summary>
    public static string DescribeDupes(Target t)
    {
        var parts = t.IgnoreGroups.Where(g => g.Dupes).Select(g => g.Name).ToList();
        int n = t.IgnoredFolders.Count(r => UseOf(t, r, false).Dupes) + t.IgnoredFiles.Count(r => UseOf(t, r, true).Dupes);
        if (n > 0) parts.Add(n == 1 ? "1 rule" : $"{n} rules");
        return string.Join(" + ", parts);
    }

    /// <summary>Names of the groups that apply for this use, for summaries.</summary>
    public static List<string> GroupNames(Target t, Record? pair, bool find) => Used(t, pair, find).Groups.Select(g => g.Name).ToList();

    /// <summary>"Dev junk + 3 rules" (what applies for this use), or "" when nothing does.</summary>
    public static string Describe(Target t, Record? pair, bool find)
    {
        var (rules, groups) = Used(t, pair, find);
        var parts = groups.Select(g => g.Name).ToList();
        if (rules.Count > 0) parts.Add(rules.Count == 1 ? "1 rule" : $"{rules.Count} rules");
        return string.Join(" + ", parts);
    }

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

    /// <summary>Fills in what older settings files don't have, and moves old group links (both uses) into the pair's links.</summary>
    public static void Normalize(Target t)
    {
        t.IgnoreUsage ??= new();
        t.IgnoreGroups ??= new();
        foreach (var g in t.IgnoreGroups) { g.Within ??= new(); g.GroupWithin ??= ""; g.FindSide = CleanSide(g.FindSide); }
        foreach (var r in t.Records)
        {
            r.IgnoreLinks ??= new();
            r.IgnoreGroupIds ??= new();
            foreach (var l in r.IgnoreLinks) l.FindSide = CleanSide(l.FindSide);
            foreach (var id in r.IgnoreGroupIds)
                if (LinkOf(r, true, id) == null) r.IgnoreLinks.Add(new PairIgnoreLink { Group = true, Key = id, Compare = true, Find = true });
            r.IgnoreGroupIds.Clear();
        }
    }

    /// <summary>Adds the starter group to a target that never had it. Returns true when it was added.</summary>
    public static bool EnsureStarter(Target t)
    {
        Normalize(t);
        if (t.StarterGroupsAdded) return false;
        if (!t.IgnoreGroups.Any(g => PathUtil.Cmp.Equals(g.Name, "Dev junk"))) t.IgnoreGroups.Add(StarterGroup());
        t.StarterGroupsAdded = true;
        return true;
    }
}
