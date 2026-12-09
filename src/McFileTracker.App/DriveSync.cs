using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>Keeps the copy of each target's settings and history on the target itself up to date: shortly after the
/// settings or history change, when a target's drive connects, and when the app starts. Writing happens in the
/// background; a drive that can't be written is skipped (and tried again next time).</summary>
public sealed class DriveSync
{
    readonly DataStore _store;
    readonly Func<IReadOnlyList<VolumeInfo>> _volumes;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    readonly HashSet<string> _historyDirty = new();
    readonly SemaphoreSlim _gate = new(1, 1);
    bool _allHistory = true;

    /// <summary>Done writing (for tests): how many targets were written in the last run.</summary>
    public event Action<int>? Synced;

    public DriveSync(DataStore store, Func<IReadOnlyList<VolumeInfo>> volumes)
    {
        _store = store;
        _volumes = volumes;
        _timer.Tick += (_, _) => { _timer.Stop(); _ = RunAsync(); };
        store.TargetsSaved += () => Schedule();
        store.HistoryChanged += id => Schedule(id);
    }

    /// <summary>Asks for a sync soon (changes coming close together are written once).</summary>
    public void Schedule(string? historyOf = null, bool allHistory = false)
    {
        if (historyOf != null) _historyDirty.Add(historyOf);
        if (allHistory) _allHistory = true;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Writes now: every connected target's settings, and the history of those whose history changed.</summary>
    public async Task RunAsync()
    {
        // read everything on the UI thread (the lists change there), write in the background
        var volumes = _volumes();
        var jobs = new List<(string Root, Target T, List<HistoryEntry>? History)>();
        foreach (var t in _store.Targets)
        {
            var root = TargetLocator.FindRoot(t, volumes);
            if (root == null || !Directory.Exists(root)) continue;
            var history = _allHistory || _historyDirty.Contains(t.Id) ? _store.LoadHistory(t.Id) : null;
            jobs.Add((root, DriveCopy.Clone(t), history));
        }
        _historyDirty.Clear();
        _allHistory = false;
        await _gate.WaitAsync();
        int written = 0;
        try
        {
            written = await Task.Run(() => jobs.Count(j => DriveCopy.Write(j.Root, j.T, j.History)));
        }
        catch (Exception ex) { Program.LogError("Copy settings to the drive", ex); }
        finally { _gate.Release(); }
        Synced?.Invoke(written);
    }
}
