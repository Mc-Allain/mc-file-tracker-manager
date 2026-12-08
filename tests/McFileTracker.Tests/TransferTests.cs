using McFileTracker.Core;

namespace McFileTracker.Tests;

public class TransferTests
{
    [Fact]
    public void Export_then_import_keeps_settings_and_handles_existing_targets()
    {
        using var d = new TempDir();
        d.Dir("target-a");
        d.Dir("target-b");
        d.Dir("pc");
        var a = TargetLocator.Create(d.P("target-a"), "A", TargetKind.Folder, Array.Empty<Target>(), out _)!;
        a.DownloadPath = d.P("pc");
        a.IgnoredFolders.Add("node_modules");
        a.IgnoredFiles.Add("*.tmp");
        a.VideoLimitMb = 300;
        var rec = new McFileTracker.Core.Record { Name = "Photos", PcFolder = d.P("pc"), TargetSubPath = "Photos" };
        a.Records.Add(rec);
        a.Records.Add(new McFileTracker.Core.Record { Name = "Gone", PcFolder = d.P("no-such-folder") });
        a.Presets.Add(new Preset { Name = "Weekly", RecordIds = { rec.Id } });
        var b = TargetLocator.Create(d.P("target-b"), "B", TargetKind.Folder, new[] { a }, out _)!;

        var file = d.P("export.json");
        TargetTransfer.Export(new[] { a }, file); // only A chosen
        var read = TargetTransfer.Read(file);
        var t = Assert.Single(read);
        Assert.Equal("A", t.Label);
        Assert.Equal(300, t.VideoLimitMb);
        Assert.Equal(new[] { "node_modules" }, t.IgnoredFolders);
        Assert.Equal(new[] { "*.tmp" }, t.IgnoredFiles);
        Assert.Equal(2, t.Records.Count);
        Assert.Equal(rec.Id, Assert.Single(t.Presets).RecordIds.Single());
        Assert.Equal(new[] { $"Folder pair \"Gone\": {d.P("no-such-folder")}" }, TargetTransfer.MissingPcFolders(t));

        // into an empty app: added with all settings
        var empty = new List<Target>();
        Assert.Null(TargetTransfer.FindExisting(empty, t));
        var added = TargetTransfer.AddNew(empty, t);
        Assert.Equal(PathUtil.Normalize(d.P("target-a")), TargetLocator.FindRoot(added));

        // into an app that has it already: found, and Replace keeps the existing id (its history)
        var existing = new List<Target> { b, TargetLocator.Create(d.P("target-a"), "A old", TargetKind.Folder, new[] { b }, out _)! };
        var match = TargetTransfer.FindExisting(existing, t)!;
        var keepId = match.Id;
        TargetTransfer.Replace(match, t);
        Assert.Equal(keepId, match.Id);
        Assert.Equal("A", match.Label);
        Assert.Equal(2, match.Records.Count);
        Assert.Equal(2, existing.Count);

        // nothing was written to the targets' folders
        Assert.Empty(Directory.GetFileSystemEntries(d.P("target-a")));
    }

    [Fact]
    public void History_and_log_files_go_along_only_when_chosen_and_merge_on_import()
    {
        using var d = new TempDir();
        d.Dir("target-a");
        var store = new DataStore(d.P("data1"));
        var a = TargetLocator.Create(d.P("target-a"), "A", TargetKind.Folder, Array.Empty<Target>(), out _)!;
        store.Targets.Add(a);
        var logPath = d.File(@"logs1\2025-01-01_backup_A.log", 10);
        File.WriteAllText(logPath, "copied x\ncopied y");
        var withLog = new HistoryEntry { Kind = HistoryKind.Backup, Title = "with log", TimeUtc = new DateTime(2025, 1, 3, 0, 0, 0, DateTimeKind.Utc), LogFile = logPath, Details = { "copied x" } };
        var goneLog = new HistoryEntry { Kind = HistoryKind.Restore, Title = "log gone", TimeUtc = new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc), LogFile = d.P(@"logs1\deleted.log") };
        var shared = new HistoryEntry { Kind = HistoryKind.Compare, Title = "on both PCs", TimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        foreach (var e in new[] { shared, goneLog, withLog }) store.AddHistory(a.Id, e);

        // settings only: no history in the file
        var plain = d.P("plain.json");
        TargetTransfer.Export(new[] { new ExportItem(a) }, plain);
        Assert.Empty(TargetTransfer.ReadFile(plain).History);

        // history without logs, then with logs
        var noLogs = d.P("nologs.json");
        var r1 = TargetTransfer.Export(new[] { new ExportItem(a, store.LoadHistory(a.Id), Logs: false) }, noLogs);
        Assert.Equal(3, r1.HistoryEntries);
        Assert.Equal(0, r1.LogsIncluded);
        Assert.Empty(TargetTransfer.ReadFile(noLogs).History[a.Id].Logs);
        var file = d.P("full.json");
        var r2 = TargetTransfer.Export(new[] { new ExportItem(a, store.LoadHistory(a.Id), Logs: true) }, file);
        Assert.Equal(1, r2.LogsIncluded);
        Assert.Equal(1, r2.LogsMissing);
        var read = TargetTransfer.ReadFile(file);
        var h = read.History[a.Id];
        Assert.Equal(3, h.Entries.Count);
        Assert.Equal("copied x\ncopied y", h.Logs[withLog.Id]);
        Assert.DoesNotContain(h.Entries, e => e.LogFile != null && e.LogFile.Contains('\\')); // no paths from this PC

        // the other PC already has "shared" (same run) and a log file with the same name
        var store2 = new DataStore(d.P("data2"));
        store2.AddHistory(a.Id, new HistoryEntry { Id = shared.Id, Title = "on both PCs", TimeUtc = shared.TimeUtc });
        Directory.CreateDirectory(store2.LogsFolder);
        File.WriteAllText(Path.Combine(store2.LogsFolder, "2025-01-01_backup_A.log"), "someone else's log");
        var (entries, logs) = store2.ImportHistory(a.Id, h.Entries, h.Logs);
        Assert.Equal(2, entries); // "shared" isn't added twice
        Assert.Equal(1, logs);
        var merged = store2.LoadHistory(a.Id);
        Assert.Equal(new[] { "with log", "log gone", "on both PCs" }, merged.Select(e => e.Title)); // newest first
        var imported = merged[0];
        Assert.NotNull(imported.LogFile);
        Assert.StartsWith(store2.LogsFolder, imported.LogFile);
        Assert.Equal("copied x\ncopied y", File.ReadAllText(imported.LogFile!));
        Assert.Equal("someone else's log", File.ReadAllText(Path.Combine(store2.LogsFolder, "2025-01-01_backup_A.log"))); // not replaced
        Assert.Null(merged[1].LogFile); // its log wasn't on the first PC

        // importing again adds nothing
        Assert.Equal((0, 0), store2.ImportHistory(a.Id, h.Entries, h.Logs));
        // without the logs tick: entries only
        var store3 = new DataStore(d.P("data3"));
        Assert.Equal((3, 0), store3.ImportHistory(a.Id, h.Entries, null));
        Assert.All(store3.LoadHistory(a.Id), e => Assert.Null(e.LogFile));
    }

    [Fact]
    public void Import_rejects_other_files()
    {
        using var d = new TempDir();
        File.WriteAllText(d.P("x.json"), "{\"hello\":1}");
        File.WriteAllText(d.P("y.json"), "not json");
        Assert.Throws<InvalidDataException>(() => TargetTransfer.Read(d.P("x.json")));
        Assert.Throws<InvalidDataException>(() => TargetTransfer.Read(d.P("y.json")));
    }
}
