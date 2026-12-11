using McFileTracker.Core;

namespace McFileTracker.Tests;

public class DuplicateFinderTests
{
    [Fact]
    public void Duplicates_by_name_and_size_or_by_content()
    {
        using var d = new TempDir();
        d.File(@"r\a\photo.jpg", 300, new DateTime(2024, 1, 1), fill: 1);
        d.File(@"r\b\PHOTO.jpg", 300, new DateTime(2025, 1, 1), fill: 1);   // same name (any case) and size
        d.File(@"r\c\other.jpg", 300, new DateTime(2023, 1, 1), fill: 1);   // same content, other name
        d.File(@"r\d\photo.jpg", 301, fill: 1);                             // same name, other size
        d.File(@"r\e\same.bin", 200_000, fill: 7);
        d.File(@"r\f\same.bin", 200_000, fill: 8);                          // same name and size, other content
        d.File(@"r\g\empty.txt", 0);
        d.File(@"r\h\empty.txt", 0);                                         // empty files aren't listed
        var scan = Scanner.Scan(d.P("r"), new ScanOptions());

        var byName = DuplicateFinder.Find(scan, d.P("r"), content: false);
        Assert.Equal(2, byName.Count);
        Assert.Equal(new[] { @"e\same.bin", @"f\same.bin" }, byName[0].Files.Select(f => f.RelPath)); // most space first
        Assert.Equal(200_000, byName[0].Freeable);
        Assert.Equal(new[] { @"a\photo.jpg", @"b\PHOTO.jpg" }, byName[1].Files.Select(f => f.RelPath));

        var byContent = DuplicateFinder.Find(scan, d.P("r"), content: true);
        var g = Assert.Single(byContent); // the two .bin files differ; the three 300-byte files are the same
        Assert.Equal(new[] { @"a\photo.jpg", @"b\PHOTO.jpg", @"c\other.jpg" }, g.Files.Select(f => f.RelPath));
        Assert.Equal(600, g.Freeable);

        Assert.Equal(@"b\PHOTO.jpg", DuplicateFinder.Keep(g, "newest").RelPath);
        Assert.Equal(@"c\other.jpg", DuplicateFinder.Keep(g, "oldest").RelPath);
        Assert.Equal(@"a\photo.jpg", DuplicateFinder.Keep(g, "shortest").RelPath);
        Assert.Equal(@"c\other.jpg", DuplicateFinder.Keep(g, "folder", d.P(@"r\c")).RelPath);
        Assert.Equal(@"a\photo.jpg", DuplicateFinder.Keep(g, "folder", d.P(@"r\zzz")).RelPath); // none there: shortest
    }
}
