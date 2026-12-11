using McFileTracker.Core;

namespace McFileTracker.Tests;

public class FindBackupTests
{
    [Fact]
    public void Keeping_folders_puts_each_file_at_its_Path_A_path_under_the_chosen_folder()
    {
        using var d = new TempDir();
        d.Dir("ssd");
        var items = new[] { new FindBackupItem(d.P("pc"), @"2025\trip\img.jpg", 10, d.P("ssd"), @"Photos\") };
        var plan = FindBackup.Plan(items, flat: false);
        var f = Assert.Single(plan.Files);
        Assert.Equal(@"Photos\2025\trip\img.jpg", f.TargetRel);
        Assert.Equal(d.P(@"pc\2025\trip\img.jpg"), f.SourcePath);
        Assert.Empty(plan.Clashes);
        Assert.Empty(plan.Renamed);
    }

    [Fact]
    public void Putting_files_directly_in_the_folder_warns_about_clashes_and_renames_the_later_ones()
    {
        using var d = new TempDir();
        d.File(@"ssd\Photos\already.txt", 5); // appeared after the search: kept, the new one gets the next free name
        var items = new[]
        {
            new FindBackupItem(d.P("pc"), @"2025\IMG_0001.jpg", 10, d.P("ssd"), "Photos"),
            new FindBackupItem(d.P("pc"), @"2024\IMG_0001.jpg", 11, d.P("ssd"), "Photos"),
            new FindBackupItem(d.P("pc"), "IMG_0001.jpg", 12, d.P("ssd"), "Photos"),
            new FindBackupItem(d.P("pc"), @"x\already.txt", 3, d.P("ssd"), "Photos"),
            new FindBackupItem(d.P("pc"), @"y\other.txt", 4, d.P("ssd"), "Docs"), // another folder: no clash
        };
        var plan = FindBackup.Plan(items, flat: true);
        var clash = Assert.Single(plan.Clashes);
        Assert.Equal("IMG_0001.jpg", clash.Name);
        Assert.Equal(new[] { "(top of Path A)", @"2024\", @"2025\" }, clash.Folders.OrderBy(x => x));
        var dest = plan.Files.ToDictionary(f => f.RelPath, f => f.TargetRel);
        Assert.Equal(new[] { @"Photos\IMG_0001.jpg", @"Photos\IMG_0001 (2).jpg", @"Photos\IMG_0001 (3).jpg" }.OrderBy(x => x, StringComparer.Ordinal),
            new[] { "IMG_0001.jpg", @"2024\IMG_0001.jpg", @"2025\IMG_0001.jpg" }.Select(r => dest[r]).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(@"Photos\already (2).txt", dest[@"x\already.txt"]);
        Assert.Equal(@"Docs\other.txt", dest[@"y\other.txt"]);
        Assert.Equal(3, plan.Renamed.Count);
        Assert.Equal(5, plan.Files.Select(f => f.TargetRel.ToLowerInvariant()).Distinct().Count()); // every file has its own place
    }

    [Fact]
    public void The_backup_engine_copies_to_the_new_place_and_never_touches_what_was_there()
    {
        using var d = new TempDir();
        d.File(@"pc\a\dup.txt", 10, fill: 1);
        d.File(@"pc\b\dup.txt", 20, fill: 2);
        d.File(@"ssd\Photos\dup.txt", 30, fill: 3); // already there
        var items = new[]
        {
            new FindBackupItem(d.P("pc"), @"a\dup.txt", 10, d.P("ssd"), "Photos"),
            new FindBackupItem(d.P("pc"), @"b\dup.txt", 20, d.P("ssd"), "Photos"),
        };
        var plan = FindBackup.Plan(items, flat: true);
        using var log = new RunLog(null);
        var report = new BackupEngine().Run(plan.Files, log, CancellationToken.None);
        Assert.Empty(report.Errors);
        Assert.Equal(2, report.Copied.Count);
        Assert.Equal(30, new FileInfo(d.P(@"ssd\Photos\dup.txt")).Length); // untouched
        Assert.Equal(new long[] { 10, 20 }, new[] { d.P(@"ssd\Photos\dup (2).txt"), d.P(@"ssd\Photos\dup (3).txt") }.Select(p => new FileInfo(p).Length).OrderBy(x => x));
        Assert.False(Directory.Exists(d.P(@"ssd\_versions")));
        Assert.True(File.Exists(d.P(@"pc\a\dup.txt")) && File.Exists(d.P(@"pc\b\dup.txt"))); // the PC files stay
    }
}
