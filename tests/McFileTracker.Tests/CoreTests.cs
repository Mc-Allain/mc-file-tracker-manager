using McFileTracker.Core;

namespace McFileTracker.Tests;

/// <summary>Every test works in its own new temporary folder of generated files, deleted afterwards.</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "mcft-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Root);
    public string P(string rel) => Path.Combine(Root, rel);

    public string File(string rel, int size = 100, DateTime? time = null, byte fill = 1)
    {
        var p = P(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        var data = new byte[size];
        Array.Fill(data, fill);
        System.IO.File.WriteAllBytes(p, data);
        System.IO.File.SetLastWriteTimeUtc(p, time ?? new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        return p;
    }

    public void Dir(string rel) => Directory.CreateDirectory(P(rel));

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

public class CoreTests
{
    static readonly DateTime T0 = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    static CompareResult Compare(TempDir d, string src = "src", string dst = "dst", IEnumerable<string>? ignore = null)
    {
        var s = new CompareSession { Name = "t", SourceRoot = d.P(src), TargetRoot = d.P(dst) };
        var rules = new IgnoreRules(ignore);
        return Comparer.Compare(s, new ScanOptions { Rules = rules, IgnoreAppFoldersAtRoot = true }, new ScanOptions { Rules = rules, IgnoreAppFoldersAtRoot = true });
    }

    static CompareItem Item(CompareResult r, string rel) => r.Items.Single(i => PathUtil.Cmp.Equals(i.RelPath, rel));

    [Fact]
    public void Compare_finds_new_modified_unchanged_and_only_in_backup()
    {
        using var d = new TempDir();
        d.File(@"src\same.txt", 10);
        d.File(@"dst\same.txt", 10);
        d.File(@"src\changed.txt", 20, T0.AddHours(5));
        d.File(@"dst\changed.txt", 10);
        d.File(@"src\new.txt");
        d.File(@"dst\old.txt");
        var r = Compare(d);
        Assert.Equal(ItemStatus.Unchanged, Item(r, "same.txt").Status);
        Assert.Equal(ItemStatus.Modified, Item(r, "changed.txt").Status);
        Assert.False(Item(r, "changed.txt").BackupIsNewer);
        Assert.Equal(ItemStatus.New, Item(r, "new.txt").Status);
        Assert.Equal(ItemStatus.OnlyInBackup, Item(r, "old.txt").Status);
    }

    [Fact]
    public void Empty_source_folders_are_ignored_and_new_folders_are_grouped()
    {
        using var d = new TempDir();
        d.Dir(@"dst");
        d.Dir(@"src\empty\also-empty");
        d.File(@"src\Photos\2025\a.jpg", 50);
        d.File(@"src\Photos\2025\b.jpg", 70);
        d.File(@"src\Photos\c.jpg", 30);
        var r = Compare(d);
        Assert.DoesNotContain(r.Items, i => i.RelPath.StartsWith("empty"));
        var g = Assert.Single(r.Items);
        Assert.Equal(ItemStatus.NewFolder, g.Status);
        Assert.Equal("Photos", g.RelPath);
        Assert.Equal(3, g.FileCount);
        Assert.Equal(150, g.Size);
    }

    [Fact]
    public void New_subfolder_inside_existing_folder_is_grouped_at_the_right_level()
    {
        using var d = new TempDir();
        d.File(@"src\Docs\x.txt");
        d.File(@"dst\Docs\x.txt");
        d.File(@"src\Docs\NewSub\Deep\y.txt");
        var r = Compare(d);
        var g = r.Items.Single(i => i.Status == ItemStatus.NewFolder);
        Assert.Equal(@"Docs\NewSub", g.RelPath);
    }

    [Fact]
    public void Ignore_rules_skip_default_and_user_folders_on_both_sides()
    {
        using var d = new TempDir();
        d.File(@"src\Thumbs.db");
        d.File(@"src\node_modules\pkg\i.js");
        d.File(@"src\Projects\old\keep-out.txt");
        d.File(@"src\Projects\new\in.txt");
        d.File(@"dst\node_modules\z.js");
        d.File(@"dst\_versions\v.txt");
        d.File(@"dst\_MCFileTracker\logs\l.log");
        var r = Compare(d, ignore: new[] { "node_modules", @"Projects\old" });
        var all = r.Items.SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i }).Select(i => i.RelPath).ToList();
        Assert.Equal(new[] { @"Projects\new\in.txt" }, all);
    }

    [Fact]
    public void Ignored_files_by_name_wildcard_and_this_file_only()
    {
        using var d = new TempDir();
        d.File(@"src\notes.txt");
        d.File(@"src\Projects\notes.txt");
        d.File(@"src\Projects\a.tmp");
        d.File(@"src\Projects\keep.txt");
        d.File(@"src\Docs\plan.txt");
        d.File(@"src\Docs\Sub\plan.txt");
        d.File(@"dst\Docs\plan.txt", 999); // ignored on the backup side too
        d.Dir("dst");
        var s = new CompareSession { Name = "t", SourceRoot = d.P("src"), TargetRoot = d.P("dst") };
        var rules = new IgnoreRules(null, new[] { "*.tmp", @"\notes.txt", @"Docs\plan.txt" });
        var r = Comparer.Compare(s, new ScanOptions { Rules = rules }, new ScanOptions { Rules = rules });
        var all = r.Items.SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i }).Select(i => i.RelPath).OrderBy(x => x).ToList();
        // \notes.txt is only the top-level one; Docs\plan.txt only that one; *.tmp everywhere
        Assert.Equal(new[] { @"Docs\Sub\plan.txt", @"Projects\keep.txt", @"Projects\notes.txt" }, all);
        Assert.True(rules.IsUnderIgnored("notes.txt", false));
        Assert.False(rules.IsUnderIgnored("notes.txt", true)); // a folder named notes.txt isn't a file rule
        Assert.Equal(@"\notes.txt", IgnoreRules.PathRule("notes.txt"));

        // reapplying a file rule without scanning again
        var plain = Comparer.Compare(s, new ScanOptions(), new ScanOptions());
        var again = Comparer.Reapply(plain, rules);
        Assert.Equal(r.Items.Select(i => (i.RelPath, i.Status, i.FileCount)).OrderBy(x => x.RelPath), again.Items.Select(i => (i.RelPath, i.Status, i.FileCount)).OrderBy(x => x.RelPath));
    }

    [Fact]
    public void Top_level_path_rule_and_reapplying_rules_without_scanning_again()
    {
        using var d = new TempDir();
        d.File(@"src\Old\a.txt");
        d.File(@"src\Keep\Old\b.txt"); // another "Old", deeper: not the top-level one
        d.File(@"src\Photos\2025\raw\c.jpg");
        d.File(@"src\Photos\2025\d.jpg");
        d.File(@"dst\Old\gone.txt");
        d.File(@"dst\Keep\x.txt");
        var r = Compare(d);

        Assert.Equal(@"\Old", IgnoreRules.PathRule("Old"));
        Assert.Equal(@"Photos\2025", IgnoreRules.PathRule(@"Photos\2025\"));
        Assert.Equal(@"\Old", IgnoreRules.Clean(" /Old/ "));
        Assert.Equal(@"Photos\2025", IgnoreRules.Clean(@"\Photos\2025"));
        Assert.Null(IgnoreRules.Validate(@"\Old"));

        var rules = new IgnoreRules(new[] { @"\Old", @"Photos\2025\raw" });
        Assert.True(rules.IsUnderIgnored(@"Old\a.txt", false));
        Assert.False(rules.IsUnderIgnored(@"Keep\Old\b.txt", false));
        Assert.False(rules.IsUnderIgnored("Old", false)); // a file called Old isn't a folder
        Assert.True(rules.IsUnderIgnored("Old", true));

        var again = Comparer.Reapply(r, rules);
        var paths = again.Items.SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i }).Select(i => i.RelPath).OrderBy(x => x).ToList();
        Assert.Equal(new[] { @"Keep\Old\b.txt", @"Keep\x.txt", @"Photos\2025\d.jpg" }, paths);
        // the new-folder group is rebuilt with the right count; the scan itself matches a fresh compare
        Assert.Equal(1, again.Items.Single(i => i.RelPath == "Photos").FileCount);
        var fresh = Compare(d, ignore: new[] { @"\Old", @"Photos\2025\raw" });
        Assert.Equal(fresh.Items.Select(i => (i.RelPath, i.Status, i.FileCount)).OrderBy(x => x.RelPath), again.Items.Select(i => (i.RelPath, i.Status, i.FileCount)).OrderBy(x => x.RelPath));
    }

    [Fact]
    public void Fat_daylight_saving_hour_shift_counts_as_unchanged()
    {
        Assert.True(Comparer.SameTime(T0, T0.AddSeconds(2), fat: false));
        Assert.False(Comparer.SameTime(T0, T0.AddHours(1), fat: false));
        Assert.True(Comparer.SameTime(T0, T0.AddHours(1).AddSeconds(1), fat: true));
    }

    [Fact]
    public void Backup_newer_is_flagged()
    {
        using var d = new TempDir();
        d.File(@"src\f.txt", 10, T0);
        d.File(@"dst\f.txt", 12, T0.AddDays(1));
        Assert.True(Item(Compare(d), "f.txt").BackupIsNewer);
    }

    static List<BackupFile> Plan(TempDir d, CompareResult r) =>
        r.Items.Where(i => i.CanBackUp).SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i })
            .Select(i => new BackupFile(d.P("src"), d.P("dst"), "", i.RelPath, i.Size)).ToList();

    [Fact]
    public void Backup_copies_new_files_and_keeps_old_versions()
    {
        using var d = new TempDir();
        d.File(@"src\new\deep\n.txt", 300, fill: 7);
        d.File(@"src\doc.txt", 20, T0.AddHours(3), fill: 2);
        d.File(@"dst\doc.txt", 10, T0, fill: 1);
        d.File(@"dst\only.txt", 5);
        var r = Compare(d);
        using var log = new RunLog(null);
        var rep = new BackupEngine().Run(Plan(d, r), log, CancellationToken.None);

        Assert.Empty(rep.Errors);
        Assert.Equal(new byte[300].Select(_ => (byte)7), System.IO.File.ReadAllBytes(d.P(@"dst\new\deep\n.txt")));
        Assert.Equal(20, new FileInfo(d.P(@"dst\doc.txt")).Length);
        Assert.Equal(T0.AddHours(3), System.IO.File.GetLastWriteTimeUtc(d.P(@"dst\doc.txt")));
        var version = Assert.Single(Directory.GetFiles(d.P(@"dst\_versions"), "*", SearchOption.AllDirectories));
        Assert.StartsWith("doc (", Path.GetFileName(version));
        Assert.Equal(10, new FileInfo(version).Length);
        Assert.True(System.IO.File.Exists(d.P(@"dst\only.txt")));
        Assert.Empty(Directory.GetFiles(d.P("dst"), "*" + IgnoreRules.TempSuffix, SearchOption.AllDirectories));

        // compared again: everything is in step
        var again = Compare(d);
        Assert.DoesNotContain(again.Items, i => i.CanBackUp);
    }

    // The real limit is 200 MB; for testing it is 5 MB with videos under 10 MB.
    const long TestLimit = 5L * 1024 * 1024;

    TempDir VideoSetup(out BackupReport rep, out BackupEngine engine, out RunLog log)
    {
        var d = new TempDir();
        d.File(@"src\clips\big.mp4", 7 * 1024 * 1024, T0.AddDays(1), fill: 9);
        d.File(@"dst\clips\big.mp4", 6 * 1024 * 1024, T0, fill: 3);
        d.File(@"src\clips\small.mp4", 2 * 1024 * 1024, T0.AddDays(1), fill: 9);
        d.File(@"dst\clips\small.mp4", 1 * 1024 * 1024, T0, fill: 3);
        engine = new BackupEngine { VideoLimitBytes = TestLimit };
        log = new RunLog(null);
        rep = engine.Run(Plan(d, Compare(d)), log, CancellationToken.None);
        return d;
    }

    [Fact]
    public void Large_video_waits_for_decision_and_old_is_untouched_until_then()
    {
        using var d = VideoSetup(out var rep, out _, out var log);
        using var _l = log;
        var v = Assert.Single(rep.PendingVideos);
        Assert.EndsWith("big.mp4", v.File.RelPath);
        Assert.Equal(6 * 1024 * 1024, new FileInfo(d.P(@"dst\clips\big.mp4")).Length); // old still in place
        Assert.True(System.IO.File.Exists(v.TempPath));
        Assert.False(v.DeleteOld); // default is keep
        Assert.Contains(rep.Replaced, p => p.EndsWith("small.mp4")); // under the limit: normal versioning
    }

    [Fact]
    public void Large_video_delete_choice_removes_only_that_old_version()
    {
        using var d = VideoSetup(out var rep, out var engine, out var log);
        using var _l = log;
        rep.PendingVideos[0].DeleteOld = true;
        engine.FinishVideos(rep, log);
        Assert.Equal(7 * 1024 * 1024, new FileInfo(d.P(@"dst\clips\big.mp4")).Length);
        var versions = Directory.GetFiles(d.P(@"dst\_versions"), "*", SearchOption.AllDirectories);
        Assert.Single(versions); // only small.mp4's old version
        Assert.StartsWith("small (", Path.GetFileName(versions[0]));
        Assert.Empty(Directory.GetFiles(d.P("dst"), "*.mcft-*", SearchOption.AllDirectories));
        Assert.Single(rep.OldVideosDeleted);
    }

    [Fact]
    public void Large_video_keep_choice_moves_old_to_versions()
    {
        using var d = VideoSetup(out var rep, out var engine, out var log);
        using var _l = log;
        engine.FinishVideos(rep, log);
        Assert.Equal(7 * 1024 * 1024, new FileInfo(d.P(@"dst\clips\big.mp4")).Length);
        Assert.Equal(2, Directory.GetFiles(d.P(@"dst\_versions"), "*", SearchOption.AllDirectories).Length);
        Assert.Empty(rep.OldVideosDeleted);
    }

    [Fact]
    public void Large_video_review_cancelled_leaves_backup_as_it_was()
    {
        using var d = VideoSetup(out var rep, out _, out var log);
        using var _l = log;
        BackupEngine.DiscardVideos(rep, log);
        Assert.Equal(6 * 1024 * 1024, new FileInfo(d.P(@"dst\clips\big.mp4")).Length);
        Assert.Empty(Directory.GetFiles(d.P("dst"), "*.mcft-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Cancelled_backup_leaves_no_partial_files()
    {
        using var d = new TempDir();
        for (int i = 0; i < 5; i++) d.File($@"src\f{i}.bin", 3 * 1024 * 1024);
        d.Dir("dst");
        using var cts = new CancellationTokenSource();
        var engine = new BackupEngine();
        engine.Progress += p => { if (p.BytesDone > 4 * 1024 * 1024) cts.Cancel(); };
        using var log = new RunLog(null);
        var rep = engine.Run(Plan(d, Compare(d)), log, cts.Token);
        Assert.True(rep.Cancelled);
        Assert.Empty(Directory.GetFiles(d.P("dst"), "*" + IgnoreRules.TempSuffix, SearchOption.AllDirectories));
        foreach (var f in Directory.GetFiles(d.P("dst"))) Assert.Equal(3 * 1024 * 1024, new FileInfo(f).Length);
    }

    [Fact]
    public async Task Restore_copies_only_selected_files_with_their_path()
    {
        using var d = new TempDir();
        d.File(@"ssd\Projects\Client\2024\report.pdf", 40);
        d.File(@"ssd\Projects\Client\2024\other.pdf", 40);
        d.File(@"ssd\Projects\Client\notes.txt", 40);
        d.File(@"ssd\Music\a.mp3", 40);
        d.File(@"ssd\Music\Album\b.mp3", 40);
        d.File(@"ssd\_MCFileTracker\logs\x.log", 40);
        d.Dir("pc");
        var plan = TransferEngine.PlanRestore(d.P("ssd"), new[] { @"Projects\Client\2024\report.pdf", "Music" }, new IgnoreRules(), d.P("pc"));
        using var log = new RunLog(null);
        var rep = await new TransferEngine().RunAsync(plan, ConflictPolicy.Skip, null, log, CancellationToken.None);
        Assert.Empty(rep.Errors);
        var got = Directory.GetFiles(d.P("pc"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d.P("pc"), f)).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { @"Music\a.mp3", @"Music\Album\b.mp3", @"Projects\Client\2024\report.pdf" }, got);
        Assert.Equal(6, Directory.GetFiles(d.P("ssd"), "*", SearchOption.AllDirectories).Length); // source untouched
    }

    [Fact]
    public async Task Restore_never_overwrites_existing_files()
    {
        using var d = new TempDir();
        d.File(@"ssd\a.txt", 40, fill: 5);
        d.File(@"pc\a.txt", 10, fill: 1);
        var plan = TransferEngine.PlanRestore(d.P("ssd"), new[] { "a.txt" }, new IgnoreRules(), d.P("pc"));
        using var log = new RunLog(null);
        var skip = await new TransferEngine().RunAsync(plan, ConflictPolicy.Skip, null, log, CancellationToken.None);
        Assert.Single(skip.Skipped);
        Assert.Equal(10, new FileInfo(d.P(@"pc\a.txt")).Length);

        var both = await new TransferEngine().RunAsync(plan, ConflictPolicy.KeepBoth, null, log, CancellationToken.None);
        Assert.Single(both.RenamedCopies);
        Assert.Equal(10, new FileInfo(d.P(@"pc\a.txt")).Length);
        Assert.Equal(2, Directory.GetFiles(d.P("pc")).Length);

        var asked = await new TransferEngine().RunAsync(plan, ConflictPolicy.Ask, _ => Task.FromResult((ConflictChoice.Skip, false)), log, CancellationToken.None);
        Assert.Single(asked.Skipped);
    }

    [Fact]
    public void Stage_plan_keeps_dropped_folder_names()
    {
        using var d = new TempDir();
        d.File(@"loose\one.txt");
        d.File(@"Album\x\two.txt");
        var plan = TransferEngine.PlanStage(new[] { d.P(@"loose\one.txt"), d.P("Album") }, d.P("stage"));
        Assert.Equal(new[] { "one.txt", @"Album\x\two.txt" }, plan.Select(p => p.DisplayRel));
    }

    [Fact]
    public void Nesting_and_subpath_checks()
    {
        Assert.NotNull(TargetLocator.CheckNotNested(@"E:\Backup\stage", @"E:\Backup"));
        Assert.NotNull(TargetLocator.CheckNotNested(@"E:\", @"E:\Backup"));
        Assert.Null(TargetLocator.CheckNotNested(@"C:\Users\me\Stage", @"E:\"));
        Assert.Null(TargetLocator.CheckNotNested(@"E:\Backup2", @"E:\Backup"));
        Assert.NotNull(TargetLocator.CheckSubPath("_versions"));
        Assert.NotNull(TargetLocator.CheckSubPath(@"..\x"));
        Assert.Null(TargetLocator.CheckSubPath(@"Photos\2025"));
    }

    [Fact]
    public void Folder_target_and_store_round_trip()
    {
        using var d = new TempDir();
        d.Dir("target");
        var store = new DataStore(d.P("data"));
        var t = TargetLocator.Create(d.P("target"), "Test target", TargetKind.Folder, store.Targets, out var err);
        Assert.Null(err);
        Assert.NotNull(t);
        store.Targets.Add(t!);
        t!.Records.Add(new McFileTracker.Core.Record { Name = "r", PcFolder = d.P("pc") });
        store.SaveTargets();
        store.AddHistory(t.Id, new HistoryEntry { Kind = HistoryKind.Backup, Title = "x" });

        var again = new DataStore(d.P("data"));
        var t2 = Assert.Single(again.Targets);
        Assert.Equal(PathUtil.Normalize(d.P("target")), TargetLocator.FindRoot(t2));
        Assert.Single(t2.Records);
        Assert.Single(again.LoadHistory(t2.Id));
        Assert.Null(TargetLocator.Create(d.P("target"), "dupe", TargetKind.Folder, again.Targets, out var dupe));
        Assert.NotNull(dupe);
    }
}
