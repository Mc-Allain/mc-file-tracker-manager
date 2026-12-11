using McFileTracker.Core;

namespace McFileTracker.Tests;

public class WithinTests
{
    static IgnoreRules Rules(params IgnoreSpec[] specs) => new(specs);

    [Fact]
    public void A_rule_within_folders_counts_only_inside_them_including_the_compared_folder_itself()
    {
        var r = Rules(new IgnoreSpec("node_modules", false, @"\Documents\; Videos/"));
        // the compared folder is Documents: everywhere inside it
        Assert.True(r.WithRoot(@"C:\Users\me\Documents").IgnoreFolder(@"Proj\node_modules"));
        Assert.True(r.WithRoot(@"D:\BKUP\Documents").IgnoreFolder("node_modules"));
        Assert.True(r.WithRoot(@"C:\Users\me\Videos").IgnoreFolder(@"a\b\node_modules"));
        // Pictures: never
        Assert.False(r.WithRoot(@"C:\Users\me\Pictures").IgnoreFolder(@"Proj\node_modules"));
        // the compared folder holds Documents somewhere inside: only under it
        var dl = r.WithRoot(@"C:\Users\me\BKUP");
        Assert.True(dl.IgnoreFolder(@"2026\Documents\Proj\node_modules"));
        Assert.False(dl.IgnoreFolder(@"2026\Pictures\node_modules"));
        Assert.False(dl.IgnoreFolder("node_modules"));
        // a folder above the compared folder doesn't count
        Assert.False(r.WithRoot(@"C:\Users\me\Documents\Coding Projects").IgnoreFolder("node_modules"));
        // the parent itself isn't ignored, only what's inside it
        Assert.False(Rules(new IgnoreSpec("Documents", false, "Documents")).WithRoot(@"C:\x").IgnoreFolder("Documents"));
    }

    [Fact]
    public void Paths_and_top_level_rules_count_from_the_parent()
    {
        var top = Rules(new IgnoreSpec(@"\Release Day", false, "Azur"));
        Assert.True(top.WithRoot(@"C:\Videos").IgnoreFolder(@"Azur\Release Day"));
        Assert.False(top.WithRoot(@"C:\Videos").IgnoreFolder(@"Azur\x\Release Day")); // not right inside it
        Assert.False(top.WithRoot(@"C:\Videos").IgnoreFolder("Release Day"));

        var path = Rules(new IgnoreSpec(@"OBS\App BK", false, "Documents"));
        Assert.True(path.WithRoot(@"C:\Users\me\Documents").IgnoreFolder(@"OBS\App BK"));
        Assert.True(path.WithRoot(@"C:\Users\me").IgnoreFolder(@"Documents\OBS\App BK"));
        Assert.False(path.WithRoot(@"C:\Users\me").IgnoreFolder(@"Pictures\OBS\App BK"));

        // a parent of several levels, with wildcards
        var deep = Rules(new IgnoreSpec("bin", false, @"Documents\Proj*"));
        Assert.True(deep.WithRoot(@"C:\me").IgnoreFolder(@"Documents\Project1\src\bin"));
        Assert.True(deep.WithRoot(@"C:\me\Documents").IgnoreFolder(@"Project2\bin"));
        Assert.False(deep.WithRoot(@"C:\me").IgnoreFolder(@"Documents\Other\bin"));
    }

    [Fact]
    public void Files_scans_of_subfolders_and_reapplying_use_the_same_rule()
    {
        var files = Rules(new IgnoreSpec("*.tmp", true, "Documents"));
        Assert.True(files.WithRoot(@"C:\Documents").IgnoreFile("a.tmp", @"x\a.tmp"));
        Assert.False(files.WithRoot(@"C:\Pictures").IgnoreFile("a.tmp", @"x\a.tmp"));
        Assert.False(files.WithRoot(@"C:\Pictures").IsUnderIgnored(@"x\a.tmp", false));
        // a restore scans a folder inside the target: the rules know where it is
        var sub = Rules(new IgnoreSpec("node_modules", false, "Documents")).WithRoot(@"D:\", @"BKUP\Documents");
        Assert.True(sub.IgnoreFolder(@"Proj\node_modules"));
        // without a compared folder only folders below count
        Assert.True(Rules(new IgnoreSpec("node_modules", false, "Documents")).IgnoreFolder(@"Documents\node_modules"));
        // rules without Within work as before
        Assert.True(Rules(new IgnoreSpec("node_modules", false)).WithRoot(@"C:\Pictures").IgnoreFolder("node_modules"));

        Assert.Equal("Documents; Videos", IgnoreRules.CleanWithin(@" \Documents\ ;; Videos/ ; documents "));
        Assert.Null(IgnoreRules.ValidateWithin("Documents; Videos"));
        Assert.NotNull(IgnoreRules.ValidateWithin(@"C:\Users\Documents"));
    }

    [Fact]
    public void A_comparison_of_two_folder_pairs_applies_the_rule_only_within_its_folders()
    {
        using var d = new TempDir();
        d.File(@"pc\Documents\Proj\node_modules\a.js");
        d.File(@"pc\Documents\keep.txt");
        d.File(@"pc\Pictures\node_modules\b.js");
        d.Dir(@"ssd\Documents");
        d.Dir(@"ssd\Pictures");
        var t = TargetLocator.Create(d.P("ssd"), "SSD", TargetKind.Folder, Array.Empty<Target>(), out _)!;
        t.IgnoredFolders.Add("node_modules");
        IgnoreSets.SetUse(t, "node_modules", false, within: "Documents");
        Assert.Equal("Documents", IgnoreSets.UseOf(t, "node_modules", false).Within);
        List<string> Files(string pair)
        {
            var s = new CompareSession { Name = pair, SourceRoot = d.P(@"pc\" + pair), TargetRoot = d.P("ssd"), TargetSubPath = pair };
            var rules = IgnoreSets.ForCompare(t);
            var r = Comparer.Compare(s, new ScanOptions { Rules = rules.WithRoot(s.SourceRoot) }, new ScanOptions { Rules = rules.WithRoot(s.TargetCompareRoot) });
            return r.Items.SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i }).Select(i => i.RelPath).ToList();
        }
        Assert.Equal(new[] { "keep.txt" }, Files("Documents"));
        Assert.Equal(new[] { @"node_modules\b.js" }, Files("Pictures"));

        // groups keep a Within per rule
        var g = new IgnoreGroup { Name = "G", Folders = { "bin" } };
        IgnoreSets.SetWithin(g, "bin", false, "Documents");
        Assert.Equal("Documents", IgnoreSets.WithinOf(g, "bin", false));
        var t2 = new Target { IgnoreGroups = { g } }; // g is ticked for Compare (new groups are)
        Assert.Contains(new IgnoreSpec("bin", false, "Documents"), IgnoreSets.Collect(t2, null, find: false));
        Assert.False(IgnoreSets.ForCompare(t2).WithRoot(@"C:\Pictures").IgnoreFolder("bin"));
        Assert.True(IgnoreSets.ForCompare(t2).WithRoot(@"C:\Documents").IgnoreFolder("bin"));
    }

    [Fact]
    public void A_groups_Within_is_used_by_its_rules_unless_a_rule_has_its_own()
    {
        var g = new IgnoreGroup { Name = "G", Folders = { "node_modules", "bin", "obj" }, GroupWithin = "Documents" };
        IgnoreSets.SetWithin(g, "bin", false, "Projects");   // its own Within overrides the group's
        IgnoreSets.SetWithin(g, "obj", false, " * ");        // * = anywhere, despite the group's
        Assert.Equal("Documents", IgnoreSets.EffectiveWithin(g, "node_modules", false));
        Assert.Equal("Projects", IgnoreSets.EffectiveWithin(g, "bin", false));
        Assert.Equal("*", IgnoreSets.EffectiveWithin(g, "obj", false));
        var t = new Target { IgnoreGroups = { g } }; // g.Compare is on (new groups are)
        var pics = IgnoreSets.ForCompare(t).WithRoot(@"C:\me\Pictures");
        var docs = IgnoreSets.ForCompare(t).WithRoot(@"C:\me\Documents");
        Assert.True(docs.IgnoreFolder(@"a\node_modules"));
        Assert.False(pics.IgnoreFolder(@"a\node_modules"));
        Assert.False(docs.IgnoreFolder(@"a\bin"));             // not within Projects
        Assert.True(docs.IgnoreFolder(@"Projects\x\bin"));
        Assert.True(pics.IgnoreFolder(@"Projects\bin"));       // the group's Documents doesn't apply to it
        Assert.True(pics.IgnoreFolder(@"a\obj"));              // anywhere
        Assert.True(IgnoreRules.IsAnywhere("Documents; *"));
        Assert.Equal("*", IgnoreRules.CleanWithin(" * "));
        // a top-level rule with * counts from the compared folder, like no Within
        var top = new IgnoreRules(new[] { new IgnoreSpec(@"\Old", false, "*") }).WithRoot(@"C:\x");
        Assert.True(top.IgnoreFolder("Old"));
        Assert.False(top.IgnoreFolder(@"a\Old"));
    }

    [Fact]
    public void A_Within_of_several_levels_may_start_above_the_compared_folder_when_it_ends_at_it()
    {
        var r = new IgnoreRules(new[] { new IgnoreSpec("*.tmp", true, @"Medal\Screenshots\"), new IgnoreSpec("Raw", false, @"Medal\Screenshots") });
        // comparing the Screenshots folder itself (PC side and backup side)
        Assert.True(r.WithRoot(@"C:\Medal\Screenshots").IgnoreFile("a.tmp", @"2025\a.tmp"));
        Assert.True(r.WithRoot(@"D:\BKUP-2026-09-28\Medal\Screenshots").IgnoreFile("a.tmp", "a.tmp"));
        Assert.True(r.WithRoot(@"C:\Medal\Screenshots").IgnoreFolder(@"x\Raw"));
        // comparing Medal: under its Screenshots folder only
        Assert.True(r.WithRoot(@"C:\Medal").IgnoreFile("a.tmp", @"Screenshots\a.tmp"));
        Assert.False(r.WithRoot(@"C:\Medal").IgnoreFile("a.tmp", @"Clips\a.tmp"));
        // another Screenshots folder, or one further down, doesn't count
        Assert.False(r.WithRoot(@"C:\Other\Screenshots").IgnoreFile("a.tmp", "a.tmp"));
        Assert.False(r.WithRoot(@"C:\Medal\Screenshots\2025").IgnoreFile("a.tmp", "a.tmp")); // the Within ends above the compared folder
        // a single level still never counts a folder above the compared folder
        var one = new IgnoreRules(new[] { new IgnoreSpec("*.tmp", true, "Medal") });
        Assert.False(one.WithRoot(@"C:\Medal\Screenshots").IgnoreFile("a.tmp", "a.tmp"));
        Assert.True(one.WithRoot(@"C:\Medal").IgnoreFile("a.tmp", @"Screenshots\a.tmp"));
        // a drive root as the compared folder
        Assert.True(r.WithRoot(@"D:\").IgnoreFile("a.tmp", @"Medal\Screenshots\a.tmp"));
    }
}
