namespace McFileTracker.Core;

/// <summary>Opening a file from a backup goes through a temporary read-only copy, so an app that saves or changes the
/// file it opened can never change the backup. Copies live in %TEMP%\MCFileTracker-open and are cleaned up later.</summary>
public static class ReadOnlyCopy
{
    /// <summary>Where the copies go (MCFT_OPEN_DIR overrides it, so tests running side by side don't share it).</summary>
    public static string Folder => Environment.GetEnvironmentVariable("MCFT_OPEN_DIR") ?? Path.Combine(Path.GetTempPath(), "MCFileTracker-open");

    /// <summary>Copies <paramref name="source"/> to a new temporary folder (keeping its name), marks the copy
    /// read-only and returns its path. Reports progress; a cancelled copy is removed.</summary>
    public static string Make(string source, CancellationToken ct = default, Action<long, long>? progress = null)
    {
        var dir = Path.Combine(Folder, Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, Path.GetFileName(source));
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            {
                long total = input.Length, done = 0;
                var buffer = new byte[1 << 20];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    done += n;
                    progress?.Invoke(done, total);
                }
            }
            File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(source));
            File.SetAttributes(dest, File.GetAttributes(dest) | FileAttributes.ReadOnly);
            return dest;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { }
            throw;
        }
    }

    /// <summary>Removes copies older than <paramref name="age"/> (ones still open in an app are skipped).</summary>
    public static int CleanUp(TimeSpan age)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(Folder)) return 0;
            foreach (var dir in Directory.GetDirectories(Folder))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) < age) continue;
                    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(dir, true);
                    removed++;
                }
                catch { /* still open: next time */ }
            }
        }
        catch { }
        return removed;
    }
}
