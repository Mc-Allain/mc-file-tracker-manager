using McFileTracker.Core;

namespace McFileTracker.Tests;

public class ContainsTargetTests
{
    [Fact]
    public void A_PC_folder_may_contain_the_target_and_the_target_is_skipped_when_reading_it()
    {
        using var d = new TempDir();
        d.File(@"pc\a.txt");
        d.File(@"pc\Photos\p.jpg");
        d.File(@"pc\ssd\All\a.txt");          // the backup, inside the PC folder
        d.File(@"pc\ssd2\other.txt");         // a folder with a similar name is read
        var pc = d.P("pc");
        var ssd = d.P(@"pc\ssd");

        Assert.Null(TargetLocator.CheckNotInside(pc, ssd));
        Assert.True(TargetLocator.Contains(pc, ssd));
        Assert.NotNull(TargetLocator.CheckNotInside(ssd, ssd));                  // the target itself
        Assert.NotNull(TargetLocator.CheckNotInside(d.P(@"pc\ssd\All"), ssd));   // inside the target
        Assert.False(TargetLocator.Contains(ssd, ssd));
        Assert.NotNull(TargetLocator.CheckNotNested(pc, ssd));                   // the download path still refuses it

        var scan = Scanner.Scan(pc, new ScanOptions { SkipFolders = TargetLocator.SkipFor(pc, ssd) });
        Assert.Equal(new[] { "a.txt", @"Photos\p.jpg", @"ssd2\other.txt" }, scan.Files.Keys.OrderBy(k => k));
        Assert.Equal(new[] { "ssd" }, scan.SkippedFolders);
        Assert.Empty(TargetLocator.SkipFor(d.P(@"pc\Photos"), ssd));

        // comparing: the backup is never seen as PC files, also after ignore rules are applied again
        var session = new CompareSession { Name = "All", SourceRoot = pc, TargetRoot = ssd, TargetSubPath = "All" };
        var r = Comparer.Compare(session, new ScanOptions { SkipFolders = TargetLocator.SkipFor(pc, ssd) }, new ScanOptions());
        Assert.DoesNotContain(r.Items, i => i.RelPath.StartsWith(@"ssd\", StringComparison.OrdinalIgnoreCase) || i.RelPath == "ssd");
        Assert.Equal(new[] { "ssd" }, Comparer.Reapply(r, new IgnoreRules()).Source.SkippedFolders);
    }
}
