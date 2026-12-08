using System.Security.Cryptography;

namespace McFileTracker.Core;

/// <summary>Lets a running copy be paused and resumed.</summary>
public sealed class PauseGate
{
    readonly ManualResetEventSlim _open = new(true);
    public bool IsPaused => !_open.IsSet;
    public void Pause() => _open.Reset();
    public void Resume() => _open.Set();
    public void Wait(CancellationToken ct) => _open.Wait(ct);
}

public sealed class CopyProgress
{
    public string CurrentFile { get; set; } = "";
    public int FilesDone { get; set; }
    public int FilesTotal { get; set; }
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }
}

/// <summary>Run log: kept in memory for the history entry and, when a file is given, written line by line so a
/// crash still leaves a readable log.</summary>
public sealed class RunLog : IDisposable
{
    readonly StreamWriter? _file;
    public List<string> Lines { get; } = new();
    public string? FilePath { get; }

    public RunLog(string? filePath)
    {
        if (filePath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            _file = new StreamWriter(filePath, append: true) { AutoFlush = true };
            FilePath = filePath;
        }
        catch { /* no log file (e.g. read-only); the in-memory log still goes to history */ }
    }

    public void Add(string line)
    {
        var l = $"[{DateTime.Now:HH:mm:ss}] {line}";
        lock (Lines) Lines.Add(l);
        try { _file?.WriteLine(l); } catch { }
    }

    public void Dispose() => _file?.Dispose();
}

public static class FileCopier
{
    const int BufferSize = 1 << 20;

    /// <summary>Copies <paramref name="source"/> to <paramref name="temp"/> (overwriting an old temp file of ours),
    /// flushes it to disk, optionally reads it back to check it, and copies the source's times onto it.</summary>
    public static void CopyToTemp(string source, string temp, bool verify, CancellationToken ct, PauseGate? pause, Action<long>? onBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        var srcInfo = new FileInfo(source);
        byte[] srcHash;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
            {
                if (input.Length > 0) output.SetLength(input.Length);
                var buf = new byte[BufferSize];
                int n;
                long total = 0;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    pause?.Wait(ct);
                    ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    if (verify) hash.AppendData(buf, 0, n);
                    total += n;
                    onBytes?.Invoke(n);
                }
                if (output.Length != total) output.SetLength(total);
                output.Flush(flushToDisk: true);
            }
            srcHash = hash.GetHashAndReset();

            var tmpInfo = new FileInfo(temp);
            if (tmpInfo.Length != srcInfo.Length)
                throw new IOException($"The copy has {tmpInfo.Length:N0} bytes, the original {srcInfo.Length:N0}.");
            if (verify)
            {
                using var check = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var back = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                {
                    var buf = new byte[BufferSize];
                    int n;
                    while ((n = back.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        check.AppendData(buf, 0, n);
                    }
                }
                if (!check.GetHashAndReset().AsSpan().SequenceEqual(srcHash))
                    throw new IOException("The copy doesn't match the original (checked by reading it back).");
            }
            File.SetCreationTimeUtc(temp, srcInfo.CreationTimeUtc);
            File.SetLastWriteTimeUtc(temp, srcInfo.LastWriteTimeUtc);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Deletes one of the app's own temporary files. Never used on real files.</summary>
    public static void TryDelete(string tempPath)
    {
        if (!tempPath.EndsWith(IgnoreRules.TempSuffix, StringComparison.OrdinalIgnoreCase)) return;
        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
    }

    public static string TempPathFor(string dest) => dest + IgnoreRules.TempSuffix;

    /// <summary>"name.ext" → "name (suffix).ext", adding " 2", " 3"… until the name is free.</summary>
    public static string FreeName(string path, string suffix)
    {
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var name = i == 1 ? $"{stem} ({suffix}){ext}" : $"{stem} ({suffix} {i}){ext}";
            var p = Path.Combine(dir, name);
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }
}
