using McFileTracker.Core;

namespace McFileTracker.Tests;

public class CopyFinderTests
{
    static Dictionary<string, FindItem> Run(TempDir d, bool content)
    {
        var a = Scanner.Scan(d.P("pc"), new ScanOptions());
        var b = Scanner.Scan(d.P("ssd"), new ScanOptions { IgnoreAppFoldersAtRoot = true });
        return CopyFinder.Find(CopyFinder.QueriesFor(a), b, content).ToDictionary(i => i.Query.RelPath, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finds_files_in_any_subfolder_and_reports_the_rest()
    {
        using var d = new TempDir();
        d.File(@"pc\same.txt", 10, fill: 1);
        d.File(@"ssd\same.txt", 10, fill: 1);
        d.File(@"pc\Photos\trip.jpg", 500, fill: 2);
        d.File(@"ssd\Old Backups\2023\Deep\Deeper\trip.jpg", 500, fill: 2);
        d.File(@"ssd\Other\trip.jpg", 500, fill: 2);
        d.File(@"pc\report.docx", 300, fill: 3);
        d.File(@"ssd\Docs\report.docx", 250, fill: 3);
        d.File(@"pc\renamed.mov", 700, fill: 4);
        d.File(@"ssd\Videos\IMG_0001.mov", 700, fill: 4);
        d.File(@"pc\missing.txt", 42, fill: 5);
        d.File(@"ssd\_versions\missing (2025).txt", 42, fill: 5); // old versions don't count

        var r = Run(d, content: false);
        Assert.Equal(FindStatus.SamePlace, r["same.txt"].Status);
        Assert.Equal(FindStatus.FoundElsewhere, r[@"Photos\trip.jpg"].Status);
        Assert.Equal(new[] { @"Old Backups\2023\Deep\Deeper\trip.jpg", @"Other\trip.jpg" }, r[@"Photos\trip.jpg"].Locations);
        Assert.Equal(FindStatus.Similar, r["report.docx"].Status);
        Assert.Equal(@"Docs\report.docx", r["report.docx"].Locations.Single());
        Assert.Equal(FindStatus.NotFound, r["renamed.mov"].Status);
        Assert.Equal(FindStatus.NotFound, r["missing.txt"].Status);

        var withContent = Run(d, content: true);
        Assert.Equal(FindStatus.FoundRenamed, withContent["renamed.mov"].Status);
        Assert.Equal(@"Videos\IMG_0001.mov", withContent["renamed.mov"].Locations.Single());
        Assert.Equal(FindStatus.NotFound, withContent["missing.txt"].Status);
    }
}
