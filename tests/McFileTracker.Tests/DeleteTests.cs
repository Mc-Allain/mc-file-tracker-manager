using McFileTracker.Core;

namespace McFileTracker.Tests;

/// <summary>Permanent deletion only (AllowRecycle = false), on generated files, so nothing lands in the Recycle Bin.</summary>
public class DeleteTests
{
    static DeleteEntry FileEntry(string path, DeleteSide side = DeleteSide.Pc, string? rel = null)
    {
        var fi = new FileInfo(path);
        return new DeleteEntry { Side = side, Path = rel ?? path, Size = fi.Length, LastWriteUtc = fi.LastWriteTimeUtc };
    }

    [Fact]
    public void Deletes_unchanged_items_and_skips_changed_ones()
    {
        using var d = new TempDir();
        var a = d.File(@"pc\a.txt", 10);
        var b = d.File(@"pc\b.txt", 10);
        d.File(@"ssd\Old\x.txt", 5);
        d.File(@"ssd\Old\y.txt", 7);
        d.File(@"ssd\keep.txt", 3);
        var ea = FileEntry(a);
        var eb = FileEntry(b);
        var folder = new DeleteEntry { Side = DeleteSide.Backup, Path = "Old", IsFolder = true, FileCount = 2, Size = 12 };
        var gone = new DeleteEntry { Side = DeleteSide.Pc, Path = d.P(@"pc\never.txt"), Size = 1 };
        File.WriteAllBytes(b, new byte[20]); // changed after queueing

        using var log = new RunLog(null);
        var rep = new DeleteEngine { AllowRecycle = false }.Run(new[] { ea, eb, folder, gone }, d.P("ssd"), log);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.False(Directory.Exists(d.P(@"ssd\Old")));
        Assert.True(File.Exists(d.P(@"ssd\keep.txt")));
        Assert.Equal(2, rep.Deleted.Count);
        Assert.Equal(2, rep.Skipped.Count);
        Assert.Contains(rep.Skipped, s => s.Entry == eb && s.Problem.Contains("size changed"));
        Assert.Contains(rep.Skipped, s => s.Entry == gone && s.Problem.Contains("gone"));
        Assert.True(Directory.Exists(d.P("pc"))); // empty folders are left
    }

    [Fact]
    public void Changed_folder_and_protected_paths_are_skipped()
    {
        using var d = new TempDir();
        d.File(@"ssd\F\one.txt", 5);
        d.File(@"ssd\_MCFileTracker\logs\l.log", 5);
        var folder = new DeleteEntry { Side = DeleteSide.Backup, Path = "F", IsFolder = true, FileCount = 1, Size = 5 };
        d.File(@"ssd\F\two.txt", 5); // a file was added after queueing
        var logs = new DeleteEntry { Side = DeleteSide.Backup, Path = @"_MCFileTracker\logs", IsFolder = true, FileCount = 1, Size = 5 };
        var whole = new DeleteEntry { Side = DeleteSide.Backup, Path = "", IsFolder = true };
        var containsTarget = new DeleteEntry { Side = DeleteSide.Pc, Path = d.Root, IsFolder = true };
        using var log = new RunLog(null);
        var rep = new DeleteEngine { AllowRecycle = false }.Run(new[] { folder, logs, whole, containsTarget }, d.P("ssd"), log);
        Assert.Empty(rep.Deleted);
        Assert.Equal(4, rep.Skipped.Count);
        Assert.True(File.Exists(d.P(@"ssd\F\one.txt")));
        Assert.True(File.Exists(d.P(@"ssd\_MCFileTracker\logs\l.log")));
    }

    [Fact]
    public void Backup_items_wait_while_the_target_is_not_connected()
    {
        var e = new DeleteEntry { Side = DeleteSide.Backup, Path = "x.txt" };
        Assert.Null(DeleteEngine.FullPath(e, null));
        Assert.Equal("The target isn't connected.", DeleteEngine.Check(e, null, null));
    }
}
