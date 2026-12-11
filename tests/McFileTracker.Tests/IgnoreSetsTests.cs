using McFileTracker.Core;

namespace McFileTracker.Tests;

public class IgnoreSetsTests
{
    static (Target T, McFileTracker.Core.Record Photos, McFileTracker.Core.Record Docs) Make(TempDir d)
    {
        d.Dir("ssd");
        var t = TargetLocator.Create(d.P("ssd"), "SSD", TargetKind.Folder, Array.Empty<Target>(), out _)!;
        var photos = new McFileTracker.Core.Record { Name = "Photos", PcFolder = d.P(@"pc\Photos"), TargetSubPath = "Photos" };
        var docs = new McFileTracker.Core.Record { Name = "Docs", PcFolder = d.P(@"pc\Docs"), TargetSubPath = "Docs" };
        t.Records.Add(photos);
        t.Records.Add(docs);
        return (t, photos, docs);
    }

    [Fact]
    public void Rules_are_used_in_Compare_only_until_ticked_for_Find_copies()
    {
        using var d = new TempDir();
        var (t, _, _) = Make(d);
        t.IgnoredFolders.Add("Temp");
        t.IgnoredFiles.Add("*.bak");
        Assert.True(IgnoreSets.ForCompare(t).IgnoreFolder("Temp"));
        Assert.True(IgnoreSets.ForCompare(t).IgnoreFile("a.bak"));
        Assert.False(IgnoreSets.ForFind(t, null).IgnoreFolder("Temp"));
        Assert.Empty(t.IgnoreUsage); // the default needs no entry

        IgnoreSets.SetUse(t, "Temp", file: false, find: true);
        Assert.True(IgnoreSets.ForFind(t, null).IgnoreFolder("Temp"));
        IgnoreSets.SetUse(t, "Temp", file: false, compare: false);
        Assert.False(IgnoreSets.ForCompare(t).IgnoreFolder("Temp")); // paused for Compare
        Assert.True(IgnoreSets.ForFind(t, null).IgnoreFolder("Temp"));

        // renaming a rule keeps where it's used; removing it forgets it
        t.IgnoredFolders[0] = "Tmp";
        IgnoreSets.MoveUse(t, "Temp", "Tmp", file: false);
        Assert.True(IgnoreSets.UseOf(t, "Tmp", false) is { Compare: false, Find: true });
        IgnoreSets.MoveUse(t, "Tmp", null, file: false);
        Assert.Empty(t.IgnoreUsage);
        // the session's own lists in Find copies are added on top
        Assert.True(IgnoreSets.ForFind(t, null, new[] { "Raw" }, new[] { "*.xmp" }).IgnoreFile("x.xmp"));
    }

    [Fact]
    public void Groups_apply_where_ticked_and_linked_groups_only_for_their_folder_pair()
    {
        using var d = new TempDir();
        var (t, photos, docs) = Make(d);
        var starter = Assert.Single(t.IgnoreGroups);
        Assert.Equal("Dev junk", starter.Name);
        Assert.False(starter.Compare || starter.Find); // changes nothing until ticked
        Assert.False(IgnoreSets.ForCompare(t, photos).IgnoreFolder("node_modules"));

        IgnoreSets.SetLink(photos, true, starter.Id, compare: true, find: true); // linked to Photos: there in both, not elsewhere
        Assert.True(IgnoreSets.ForCompare(t, photos).IgnoreFolder("node_modules"));
        Assert.True(IgnoreSets.ForFind(t, photos).IgnoreFile("x.tmp"));
        Assert.False(IgnoreSets.ForCompare(t, docs).IgnoreFolder("node_modules"));
        Assert.False(IgnoreSets.ForCompare(t).IgnoreFolder("node_modules"));
        Assert.Equal(new[] { "Dev junk" }, IgnoreSets.GroupNames(t, photos, find: false));

        // a group ticked in Settings applies when no pair is involved (Find copies Custom), never to a folder pair
        var raw = new IgnoreGroup { Name = "Raw", Files = { "*.cr2" }, Compare = false, Find = true };
        t.IgnoreGroups.Add(raw);
        Assert.True(IgnoreSets.ForFind(t, null).IgnoreFile("a.cr2"));
        Assert.False(IgnoreSets.ForFind(t, docs).IgnoreFile("a.cr2"));
        Assert.Equal(new[] { "Dev junk" }, IgnoreSets.GroupNames(t, photos, find: true));
        // a pair's own ticks: a rule for Compare only, separate from its Settings ticks
        t.IgnoredFolders.Add("Temp");
        IgnoreSets.SetUse(t, "Temp", false, compare: false, find: false); // off in Settings
        IgnoreSets.SetLink(docs, false, IgnoreSets.FolderKey("Temp"), compare: true, find: false);
        Assert.True(IgnoreSets.ForCompare(t, docs).IgnoreFolder("Temp"));
        Assert.False(IgnoreSets.ForFind(t, docs).IgnoreFolder("Temp"));
        Assert.False(IgnoreSets.ForCompare(t).IgnoreFolder("Temp"));
        Assert.Equal("1 rule", IgnoreSets.Describe(t, docs, find: false));
        Assert.Equal("Dev junk", IgnoreSets.Describe(t, photos, find: false));
        // renaming the rule keeps the link; removing it unlinks it
        t.IgnoredFolders[t.IgnoredFolders.IndexOf("Temp")] = "Tmp";
        IgnoreSets.MoveUse(t, "Temp", "Tmp", false);
        Assert.True(IgnoreSets.ForCompare(t, docs).IgnoreFolder("Tmp"));
        t.IgnoredFolders.Remove("Tmp");
        IgnoreSets.MoveUse(t, "Tmp", null, false);
        Assert.Empty(docs.IgnoreLinks);
        Assert.Equal(new[] { photos }, IgnoreSets.PairsLinking(t, true, starter.Id));

        // a real comparison of each pair uses its own links
        d.File(@"pc\Photos\node_modules\x.js");
        d.File(@"pc\Photos\a.jpg");
        d.File(@"pc\Docs\node_modules\y.js");
        Directory.CreateDirectory(d.P(@"ssd\Photos"));
        Directory.CreateDirectory(d.P(@"ssd\Docs"));
        List<string> Files(McFileTracker.Core.Record r)
        {
            var s = new CompareSession { Name = r.Name, RecordId = r.Id, SourceRoot = r.PcFolder, TargetRoot = d.P("ssd"), TargetSubPath = r.TargetSubPath };
            var o = new ScanOptions { Rules = IgnoreSets.ForCompare(t, r) };
            var res = Comparer.Compare(s, o, o);
            return res.Items.SelectMany(i => i.Children.Count > 0 ? i.Children : new List<CompareItem> { i }).Select(i => i.RelPath).ToList();
        }
        Assert.Equal(new[] { "a.jpg" }, Files(photos));
        Assert.Equal(new[] { @"node_modules\y.js" }, Files(docs));
    }

    [Fact]
    public void The_starter_group_is_added_once_and_groups_travel_with_export_and_the_drive_copy()
    {
        using var d = new TempDir();
        var (t, photos, _) = Make(d);
        var starter = t.IgnoreGroups.Single();
        t.IgnoreGroups.Clear(); // the user deleted it
        Assert.False(IgnoreSets.EnsureStarter(t));
        Assert.Empty(t.IgnoreGroups);

        var g = new IgnoreGroup { Name = "Raw", Folders = { "RAW" }, Find = true };
        t.IgnoreGroups.Add(g);
        photos.IgnoreGroupIds.Add(g.Id); // the way older versions linked groups: moved into the pair's links when read
        IgnoreSets.SetUse(t, "x", false, find: true);
        t.IgnoredFolders.Add("x");

        var file = d.P("export.json");
        TargetTransfer.Export(new[] { t }, file);
        var back = TargetTransfer.Read(file).Single();
        Assert.Equal("Raw", back.IgnoreGroups.Single().Name);
        var link = back.Records.Single(r => r.Name == "Photos").IgnoreLinks.Single();
        Assert.True(link.Group && link.Key == g.Id && link.Compare && link.Find);
        Assert.Empty(back.Records.Single(r => r.Name == "Photos").IgnoreGroupIds);
        Assert.True(IgnoreSets.UseOf(back, "x", false).Find);

        DriveCopy.Write(d.P("ssd"), t, null);
        var saved = DriveCopy.Read(d.P("ssd"))!;
        Assert.Equal(g.Id, saved.Target.Records.Single(r => r.Name == "Photos").IgnoreLinks.Single().Key);
        Assert.True(saved.Target.IgnoreGroups.Single().Find);

        // an old settings file without groups gets the starter once when loaded
        var store = new DataStore(d.P("data"));
        var old = new Target { Label = "Old", VolumeSerial = "1234", IgnoreGroups = null!, IgnoreUsage = null! };
        store.Targets.Add(old);
        store.SaveTargets();
        var again = new DataStore(d.P("data"));
        Assert.Equal("Dev junk", again.Targets.Single().IgnoreGroups.Single().Name);
        Assert.True(again.Targets.Single().StarterGroupsAdded);
    }

    [Fact]
    public void Find_copies_uses_each_rule_and_group_on_its_Find_side()
    {
        using var d = new TempDir();
        var (t, photos, _) = Make(d);
        t.IgnoredFolders.Add("Temp");
        IgnoreSets.SetUse(t, "Temp", file: false, find: true);
        Assert.Equal("A", IgnoreSets.UseOf(t, "Temp", false).FindSide); // existing and new rules: A
        bool On(bool a) => IgnoreSets.CollectFind(t, null, a).Any(x => x.Rule == "Temp");
        Assert.True(On(true));
        Assert.False(On(false));
        IgnoreSets.SetUse(t, "Temp", file: false, findSide: "B");
        Assert.False(On(true));
        Assert.True(On(false));
        IgnoreSets.SetUse(t, "Temp", file: false, findSide: "AB");
        Assert.True(On(true) && On(false));
        Assert.Equal("A + B", IgnoreSets.SideText(IgnoreSets.UseOf(t, "Temp", false).FindSide));
        // the side stays when the rule is renamed; Compare doesn't care about it
        t.IgnoredFolders[0] = "Tmp";
        IgnoreSets.MoveUse(t, "Temp", "Tmp", file: false);
        Assert.Equal("AB", IgnoreSets.UseOf(t, "Tmp", false).FindSide);
        Assert.True(IgnoreSets.ForCompare(t).IgnoreFolder("Tmp"));

        // groups: one Custom side for the whole group (existing ones: A)
        var g = new IgnoreGroup { Name = "G", Folders = { "cache" }, Find = true };
        t.IgnoreGroups.Add(g);
        IgnoreSets.Normalize(t);
        Assert.Equal("A", g.FindSide);
        Assert.Contains(IgnoreSets.CollectFind(t, null, true), x => x.Rule == "cache");
        Assert.DoesNotContain(IgnoreSets.CollectFind(t, null, false), x => x.Rule == "cache");

        // a folder pair has its own side on its link (A when ticked), apart from the Custom side
        IgnoreSets.SetLink(photos, true, g.Id, compare: false, find: true);
        Assert.Equal("A", IgnoreSets.LinkOf(photos, true, g.Id)!.FindSide);
        IgnoreSets.SetLink(photos, true, g.Id, compare: false, find: true, findSide: "B");
        Assert.DoesNotContain(IgnoreSets.CollectFind(t, photos, true), x => x.Rule == "cache");
        Assert.Contains(IgnoreSets.CollectFind(t, photos, false), x => x.Rule == "cache");
        Assert.Equal("A", g.FindSide); // Custom's side didn't change
        Assert.Contains(IgnoreSets.CollectFind(t, null, true), x => x.Rule == "cache");
        IgnoreSets.SetLink(photos, false, IgnoreSets.FolderKey("Tmp"), compare: false, find: true); // the rule: side AB in Settings, A here
        Assert.Contains(IgnoreSets.CollectFind(t, photos, true), x => x.Rule == "Tmp");
        Assert.DoesNotContain(IgnoreSets.CollectFind(t, photos, false), x => x.Rule == "Tmp");
        // unticking forgets the side; ticking again starts on A
        IgnoreSets.SetLink(photos, true, g.Id, compare: true, find: false);
        IgnoreSets.SetLink(photos, true, g.Id, compare: true, find: true);
        Assert.Equal("A", IgnoreSets.LinkOf(photos, true, g.Id)!.FindSide);
    }
}
