using McFileTracker.Core;

namespace McFileTracker.Tests;

public class ReadOnlyCopyTests
{
    [Fact]
    public void Backup_files_open_as_a_read_only_copy_and_the_original_is_untouched()
    {
        using var d = new TempDir();
        var src = d.File(@"backup\Docs\report.txt", 3 * 1024 * 1024 + 17, fill: 7);
        File.SetAttributes(src, FileAttributes.Normal);
        var before = File.GetLastWriteTimeUtc(src);
        long last = 0;
        var copy = ReadOnlyCopy.Make(src, progress: (done, total) => { last = done; Assert.Equal(new FileInfo(src).Length, total); });
        try
        {
            Assert.StartsWith(ReadOnlyCopy.Folder, copy);
            Assert.Equal("report.txt", Path.GetFileName(copy));
            Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(copy));
            Assert.Equal(new FileInfo(src).Length, last);
            Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(copy, "changed")); // can't be saved over
            Assert.Equal(before, File.GetLastWriteTimeUtc(src));
            Assert.False(File.GetAttributes(src).HasFlag(FileAttributes.ReadOnly)); // the original keeps its attributes

            // two opens of the same file don't collide
            var second = ReadOnlyCopy.Make(src);
            Assert.NotEqual(copy, second);
            Assert.Equal(2, ReadOnlyCopy.CleanUp(TimeSpan.Zero) >= 2 ? 2 : 0);
            Assert.False(File.Exists(copy));
            Assert.False(File.Exists(second));
            Assert.True(File.Exists(src));
        }
        finally { ReadOnlyCopy.CleanUp(TimeSpan.Zero); }
    }

    [Fact]
    public void A_cancelled_copy_leaves_nothing_behind()
    {
        using var d = new TempDir();
        var src = d.File("big.bin", 4 * 1024 * 1024);
        using var cts = new CancellationTokenSource();
        string? made = null;
        Assert.ThrowsAny<OperationCanceledException>(() => made = ReadOnlyCopy.Make(src, cts.Token, (done, _) => { if (done >= 1024 * 1024) cts.Cancel(); }));
        Assert.Null(made);
        Assert.Empty(Directory.Exists(ReadOnlyCopy.Folder)
            ? Directory.GetFiles(ReadOnlyCopy.Folder, "big.bin", SearchOption.AllDirectories)
            : Array.Empty<string>());
    }
}
