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
    public void Import_rejects_other_files()
    {
        using var d = new TempDir();
        File.WriteAllText(d.P("x.json"), "{\"hello\":1}");
        File.WriteAllText(d.P("y.json"), "not json");
        Assert.Throws<InvalidDataException>(() => TargetTransfer.Read(d.P("x.json")));
        Assert.Throws<InvalidDataException>(() => TargetTransfer.Read(d.P("y.json")));
    }
}
