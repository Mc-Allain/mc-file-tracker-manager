using McFileTracker.Core;

namespace McFileTracker.Tests;

public class FolderNarrowingTests
{
    static List<string> Narrow(TempDir d, IEnumerable<string> folders, IEnumerable<string>? files = null, IgnoreRules? rules = null)
    {
        var r = (rules ?? new IgnoreRules()).WithRoot(d.P("pc"));
        return FolderNarrowing.Narrow(new[] { d.P("pc") }, folders, files ?? Array.Empty<string>(),
            (_, rel, folder) => folder ? r.IgnoreFolder(rel) : r.IgnoreFile(PathUtil.NameOf(rel), rel));
    }

    [Fact]
    public void Folders_go_up_only_while_nothing_unselected_is_included()
    {
        using var d = new TempDir();
        foreach (var m in new[] { "Jan", "Feb", "Mar" }) d.File($@"pc\Photos\2025\{m}\a.jpg");
        d.File(@"pc\Photos\2024\x.jpg");
        d.File(@"pc\Music\A\1.mp3");
        d.File(@"pc\Music\B\2.mp3");
        d.File(@"pc\Music\cover.jpg");
        d.File(@"pc\Docs\Work\old\o.txt");

        // all of 2025's folders → 2025, but not Photos (2024 isn't selected)
        Assert.Equal(new[] { @"Photos\2025" }, Narrow(d, new[] { @"Photos\2025\Jan", @"Photos\2025\Feb", @"Photos\2025\Mar" }));
        // Mar not selected: stays one level below
        Assert.Equal(new[] { @"Photos\2025\Feb", @"Photos\2025\Jan" }, Narrow(d, new[] { @"Photos\2025\Jan", @"Photos\2025\Feb" }));
        // a loose file that wasn't selected blocks the merge; selected, it doesn't
        Assert.Equal(new[] { @"Music\A", @"Music\B" }, Narrow(d, new[] { @"Music\A", @"Music\B" }));
        Assert.Equal(new[] { "Music" }, Narrow(d, new[] { @"Music\A", @"Music\B" }, new[] { @"Music\cover.jpg" }));
        // a single folder stays itself; a folder inside another chosen one is dropped
        // a single folder climbs while it's the only thing there (Docs holds only Work, Work only old)...
        Assert.Equal(new[] { "Docs" }, Narrow(d, new[] { @"Docs\Work\old" }));
        // ...and stays where something else is next to it
        d.File(@"pc\Docs\Work\plan.txt");
        Assert.Equal(new[] { @"Docs\Work\old" }, Narrow(d, new[] { @"Docs\Work\old" }));
        Assert.Equal(new[] { @"Photos\2025" }, Narrow(d, new[] { @"Photos\2025", @"Photos\2025\Jan" }));
        // the compared folder itself is never offered
        Assert.Equal(new[] { "Docs", "Music", "Photos" }, Narrow(d, new[] { "Docs", "Music", "Photos" }));
    }

    [Fact]
    public void What_is_already_ignored_does_not_block_the_merge()
    {
        using var d = new TempDir();
        d.File(@"pc\Code\a\x.cs");
        d.File(@"pc\Code\b\y.cs");
        d.File(@"pc\Code\node_modules\m.js");
        d.File(@"pc\Code\notes.tmp");
        Assert.Equal(new[] { @"Code\a", @"Code\b" }, Narrow(d, new[] { @"Code\a", @"Code\b" }));
        var rules = new IgnoreRules(new[] { "node_modules" }, new[] { "*.tmp" });
        Assert.Equal(new[] { "Code" }, Narrow(d, new[] { @"Code\a", @"Code\b" }, rules: rules));
    }

    [Fact]
    public void Thousands_of_exact_rules_are_looked_up_quickly_and_still_match_exactly()
    {
        var files = Enumerable.Range(0, 20000).Select(i => $@"\Photos\IMG_{i:D5}.jpg").ToList();
        var rules = new IgnoreRules(new[] { "Cache", @"Docs\old", @"\Top" }, files.Append("*.bak").Append("notes.txt")).WithRoot(@"C:\pc");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20000; i++) Assert.True(rules.IgnoreFile($"IMG_{i:D5}.jpg", $@"Photos\IMG_{i:D5}.jpg"));
        Assert.True(sw.ElapsedMilliseconds < 3000, $"took {sw.ElapsedMilliseconds} ms");
        Assert.False(rules.IgnoreFile("IMG_00001.jpg", @"Other\IMG_00001.jpg")); // "this file only": not the same name elsewhere
        Assert.True(rules.IgnoreFile("NOTES.TXT", @"a\NOTES.TXT"));             // a name, any case
        Assert.True(rules.IgnoreFile("x.bak", "x.bak"));                         // wildcards still work
        Assert.True(rules.IgnoreFolder(@"a\Cache"));
        Assert.True(rules.IgnoreFolder(@"Docs\old"));
        Assert.False(rules.IgnoreFolder(@"x\Docs\old"));
        Assert.True(rules.IgnoreFolder("Top"));
        Assert.False(rules.IgnoreFolder(@"a\Top"));
    }
}
