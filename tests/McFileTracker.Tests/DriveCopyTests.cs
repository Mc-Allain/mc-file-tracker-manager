using McFileTracker.Core;

namespace McFileTracker.Tests;

public class DriveCopyTests
{
    static Target MakeTarget(TempDir d, string folder)
    {
        d.Dir(folder);
        var t = TargetLocator.Create(d.P(folder), "SSD", TargetKind.Folder, Array.Empty<Target>(), out var err)!;
        Assert.Null(err);
        t.DownloadPath = d.P("pc");
        t.IgnoredFolders.Add("node_modules");
        t.IgnoredFiles.Add(@"\notes.txt");
        t.Records.Add(new McFileTracker.Core.Record { Name = "Photos", PcFolder = d.P(@"pc\Photos"), TargetSubPath = "Photos" });
        t.DeleteQueue.Add(new DeleteEntry { Path = "x" });
        return t;
    }

    [Fact]
    public void Settings_and_history_are_kept_on_the_target_and_read_back()
    {
        using var d = new TempDir();
        var t = MakeTarget(d, "ssd");
        var root = d.P("ssd");
        var history = new List<HistoryEntry> { new() { Title = "backup", Kind = HistoryKind.Backup, LogFile = d.P(@"logs\run.log") } };
        Assert.True(DriveCopy.Write(root, t, history));
        var settingsFile = Path.Combine(root, "_MCFileTracker", "target.json");
        Assert.True(File.Exists(settingsFile));
        Assert.True(File.Exists(Path.Combine(root, "_MCFileTracker", "history.json")));

        var saved = DriveCopy.Read(root)!;
        Assert.Equal(t.Id, saved.Target.Id);
        Assert.Equal(t.DownloadPath, saved.Target.DownloadPath);
        Assert.Equal(new[] { "node_modules" }, saved.Target.IgnoredFolders);
        Assert.Equal(new[] { @"\notes.txt" }, saved.Target.IgnoredFiles);
        Assert.Single(saved.Target.Records);
        Assert.Empty(saved.Target.DeleteQueue); // the delete queue stays on the PC
        Assert.Equal("run.log", Assert.Single(saved.History).LogFile); // no PC paths on the drive
        Assert.Equal(Environment.MachineName, saved.SavedFrom);

        // unchanged settings aren't written again; a change is
        var before = File.GetLastWriteTimeUtc(settingsFile);
        Thread.Sleep(30);
        DriveCopy.Write(root, t, null);
        Assert.Equal(before, File.GetLastWriteTimeUtc(settingsFile));
        t.IgnoredFolders.Add("Temp");
        DriveCopy.Write(root, t, null);
        Assert.Contains("Temp", DriveCopy.Read(root)!.Target.IgnoredFolders);
        Assert.Single(DriveCopy.Read(root)!.History); // history left as it was

        // the app folder is left out of comparisons at the target root
        var scan = Scanner.Scan(root, new ScanOptions { IgnoreAppFoldersAtRoot = true });
        Assert.Empty(scan.Files);
    }

    [Fact]
    public void Unknown_saved_targets_are_found_only_in_their_own_place()
    {
        using var d = new TempDir();
        var t = MakeTarget(d, "ssd");
        DriveCopy.Write(d.P("ssd"), t, null);
        var vols = VolumeInfo.All();
        // only this test's folders (a real drive on this PC may have saved settings of its own)
        List<SavedTarget> Find(IEnumerable<Target> known, params string[] roots) =>
            DriveCopy.FindUnknown(vols, known, roots).Where(f => roots.Any(r => PathUtil.Cmp.Equals(PathUtil.Normalize(f.Root), PathUtil.Normalize(r)))).ToList();

        var found = Assert.Single(Find(Array.Empty<Target>(), d.P("ssd")));
        Assert.Equal(t.Id, found.Target.Id);
        // already in the app: nothing to offer
        Assert.Empty(Find(new[] { t }, d.P("ssd")));
        // the same files copied somewhere else don't describe that place
        d.Dir(@"elsewhere\_MCFileTracker");
        File.Copy(Path.Combine(d.P("ssd"), "_MCFileTracker", "target.json"), d.P(@"elsewhere\_MCFileTracker\target.json"));
        Assert.Empty(Find(Array.Empty<Target>(), d.P("elsewhere")));
        // nothing saved: nothing found, and an unreadable file is ignored
        d.Dir("plain");
        d.Dir(@"broken\_MCFileTracker");
        File.WriteAllText(d.P(@"broken\_MCFileTracker\target.json"), "not json");
        Assert.Empty(Find(Array.Empty<Target>(), d.P("plain"), d.P("broken")));
    }

    [Fact]
    public void Earlier_versions_of_the_targets_are_kept_and_can_be_restored()
    {
        using var d = new TempDir();
        var store = new DataStore(d.P("data"));
        var t = MakeTarget(d, "ssd");
        store.Targets.Add(t);
        int saved = 0;
        store.TargetsSaved += () => saved++;
        store.SaveTargets(); // no file yet: nothing to keep
        Assert.Empty(store.ListBackups());
        t.Label = "Renamed";
        store.SaveTargets(); // first save of the run keeps the previous file
        var versions = store.ListBackups();
        Assert.Equal("SSD", Assert.Single(versions).Targets!.Single().Label);
        t.Label = "Again";
        store.SaveTargets(); // within 10 minutes: no new version
        Assert.Single(store.ListBackups());
        Assert.Equal(3, saved);

        // at most 10 kept
        for (int i = 0; i < 12; i++)
        {
            t.Label = "L" + i;
            store.SaveTargets();
            store.BackUpTargets(force: true);
            Thread.Sleep(15);
        }
        Assert.Equal(DataStore.MaxBackups, store.ListBackups().Count);

        // restoring puts the old list back, keeps the current one as a version, and saves
        t.Records.Clear();
        store.SaveTargets();
        var old = store.ListBackups().First(v => v.Targets!.Single().Records.Count == 1);
        store.RestoreBackup(old.Path);
        Assert.Single(store.Targets.Single().Records);
        Assert.Single(new DataStore(d.P("data")).Targets.Single().Records); // on disk too
        Assert.Contains(store.ListBackups(), v => v.Targets!.Single().Records.Count == 0); // the replaced one is kept
    }
}
