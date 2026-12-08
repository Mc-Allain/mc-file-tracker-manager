using McFileTracker.Core;

namespace McFileTracker.Tests;

public class FolderStructureTests
{
    [Fact]
    public void Creates_only_the_path_down_to_ticked_folders_and_files_folders()
    {
        using var d = new TempDir();
        d.File(@"ssd\Projects\Client\2024\report.pdf");
        d.File(@"ssd\Projects\Client\2024\Sub\inner.txt");
        d.File(@"ssd\Music\Album\b.mp3");
        d.File(@"ssd\top.txt");
        d.Dir(@"pc\Music");
        var plan = TransferEngine.PlanFolders(d.P("ssd"), new[] { @"Projects\Client\2024", @"Music\Album\b.mp3", "top.txt", @"Projects\Client", "Missing" });
        Assert.Equal(new[] { @"Music\Album", @"Projects\Client\2024" }, plan);

        var rep = TransferEngine.CreateFolders(d.P("pc"), plan);
        Assert.Empty(rep.Errors);
        Assert.Equal(2, rep.Created.Count);
        Assert.True(Directory.Exists(d.P(@"pc\Projects\Client\2024")));
        Assert.True(Directory.Exists(d.P(@"pc\Music\Album")));
        Assert.False(Directory.Exists(d.P(@"pc\Projects\Client\2024\Sub"))); // not the folders inside
        Assert.Empty(Directory.GetFiles(d.P("pc"), "*", SearchOption.AllDirectories)); // no files
        Assert.Equal(4, Directory.GetFiles(d.P("ssd"), "*", SearchOption.AllDirectories).Length); // target untouched

        var again = TransferEngine.CreateFolders(d.P("pc"), plan);
        Assert.Empty(again.Created);
        Assert.Equal(2, again.AlreadyThere.Count);
    }
}
