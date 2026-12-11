using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class IgnoreGroupsUiTests
{
    static async Task Until(Func<bool> ok, string what)
    {
        for (int i = 0; i < 1500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (ok()) return;
            await Task.Delay(10);
        }
        throw new Exception("Timed out: " + what);
    }

    static async Task<DialogWindow> WaitDialog(string titleStart)
    {
        DialogWindow? d = null;
        await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title!.StartsWith(titleStart))) != null, "dialog " + titleStart);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return d!;
    }

    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static Button DialogButton(DialogWindow d, string text) => d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
    static void Render() { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    static void MakeFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
    }

    [AvaloniaFact]
    public async Task Groups_and_rules_are_used_where_ticked_and_linked_groups_follow_their_folder_pair()
    {
        var root = Path.Combine(TestApp.Root, "groups-test");
        var pc = Path.Combine(root, "pc");
        var ssd = Path.Combine(root, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(pc, @"Photos\a.jpg"));
            MakeFile(Path.Combine(pc, @"Photos\node_modules\x.js"));
            MakeFile(Path.Combine(pc, @"Docs\d.txt"));
            MakeFile(Path.Combine(pc, @"Docs\node_modules\y.js"));
            Directory.CreateDirectory(Path.Combine(ssd, "Photos"));
            Directory.CreateDirectory(Path.Combine(ssd, "Docs"));
            var t = TargetLocator.Create(ssd, "Groups SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = pc;
            var photos = new McFileTracker.Core.Record { Name = "Photos", PcFolder = Path.Combine(pc, "Photos"), TargetSubPath = "Photos" };
            var docs = new McFileTracker.Core.Record { Name = "Docs", PcFolder = Path.Combine(pc, "Docs"), TargetSubPath = "Docs" };
            t.Records.Add(photos);
            t.Records.Add(docs);
            t.Presets.Add(new Preset { Name = "Both", RecordIds = { photos.Id, docs.Id } });
            store.Targets.Add(t);
            store.SaveTargets();
            var devJunk = t.IgnoreGroups.Single(g => g.Name == "Dev junk");

            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            void Tab(string name) { var tb = view.FindControl<RadioButton>(name)!; tb.IsChecked = true; Click(tb); Dispatcher.UIThread.RunJobs(); }

            // ---- Settings: the starter group is there, off for both
            Tab("TabSettings");
            Render();
            var groupTable = view.FindControl<Border>("IgnoreGroupTable")!;
            var gCompare = groupTable.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "group-compare:Dev junk");
            var gFind = groupTable.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "group-find:Dev junk");
            Assert.False(gCompare.IsChecked == true || gFind.IsChecked == true);
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            void Shot(string name) { if (shots == null) return; Directory.CreateDirectory(shots); Render(); win.CaptureRenderedFrame()?.Save(Path.Combine(shots, name + ".png")); }

            // ---- link Dev junk to Photos in the folder pair dialog
            Tab("TabPairs");
            var recList = view.FindControl<ListBox>("RecordList")!;
            recList.SelectedItem = ((List<RecordRow>)recList.ItemsSource!).First(r => r.Name == "Photos");
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Edit" && b.IsEffectivelyVisible));
            var pd = await WaitDialog("Edit folder pair");
            pd.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "pair-compare:group:Dev junk").IsChecked = true;
            var pSide = pd.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PairSide:group:Dev junk");
            Assert.Equal("—", pSide.SelectedItem);
            pSide.SelectedIndex = 3; // A + B: ticks this pair's Find copies
            Assert.True(pd.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "pair-find:group:Dev junk").IsChecked);
            if (shots != null) { Render(); pd.CaptureRenderedFrame()?.Save(Path.Combine(shots, "55-pair-ignores.png")); }
            Click(DialogButton(pd, "Save"));
            Click(DialogButton(await WaitDialog("Same drive"), "Save anyway"));
            await Until(() => DialogWindow.Open.Count == 0, "pair saved");
            var pl = Assert.Single(photos.IgnoreLinks);
            Assert.True(pl.Group && pl.Key == devJunk.Id && pl.Compare && pl.Find && pl.FindSide == "AB");
            Assert.False(devJunk.Find); // Settings' Find copies (Custom) isn't touched
            Assert.Contains("ignores: Dev junk", ((List<RecordRow>)recList.ItemsSource!).First(r => r.Name == "Photos").Line);

            // ---- Compare the pair group: node_modules is left out for Photos only
            Tab("TabCompare");
            var srcBox = view.FindControl<ComboBox>("SourceBox")!;
            srcBox.SelectedItem = ((List<SourceOption>)srcBox.ItemsSource!).First(o => o.Kind == "preset");
            Dispatcher.UIThread.RunJobs();
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is Avalonia.Collections.DataGridCollectionView, "compare");
            List<ResultRow> CmpLeaves() => ((System.Collections.IEnumerable)view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource!).Cast<ResultRow>()
                .SelectMany(r => r.HasChildren ? r.Children : new List<ResultRow> { r }).ToList();
            Assert.DoesNotContain(CmpLeaves(), r => r.RecordName == "Photos" && r.Item.RelPath.StartsWith("node_modules"));
            Assert.Contains(CmpLeaves(), r => r.RecordName == "Docs" && r.Item.RelPath.StartsWith("node_modules"));
            Assert.Contains(CmpLeaves(), r => r.Group.StartsWith("Photos") && r.Group.Contains("ignores: Dev junk"));
            Shot("50-compare-linked-group");

            // ---- Find copies with the pair group: the same for Photos; Docs still has it
            Tab("TabFind");
            var fsb = view.FindControl<ComboBox>("FindSourceBox")!;
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(o => o.Kind == "preset");
            Dispatcher.UIThread.RunJobs();
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Select(r => r.PairName).Distinct().Count() == 2, "find");
            Assert.DoesNotContain(view.FindView, r => r.PairName == "Photos" && r.PathText.StartsWith("node_modules"));
            Assert.Contains(view.FindView, r => r.PairName == "Docs" && r.PathText.StartsWith("node_modules"));
            Render();
            var summary = view.FindControl<StackPanel>("FindIgnoreGroup")!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "FindIgnoreSummary").Text;
            Assert.Contains("Uses: Photos: Dev junk", summary);

            // ---- tick Dev junk for Find copies in Settings: that's for Custom only, so Docs (a folder pair) still has it
            Tab("TabSettings");
            Render();
            gFind = view.FindControl<Border>("IgnoreGroupTable")!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "group-find:Dev junk");
            gFind.IsChecked = true;
            Click(gFind);
            Assert.True(devJunk.Find);
            Assert.False(devJunk.Compare);
            Tab("TabFind");
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count > 0, "find with group ticked");
            Assert.Contains(view.FindView, r => r.PairName == "Docs" && r.PathText.StartsWith("node_modules"));
            Assert.DoesNotContain(view.FindView, r => r.PairName == "Photos" && r.PathText.StartsWith("node_modules"));

            // ---- a new group (Compare only by default) with a file rule
            Tab("TabSettings");
            Click(view.FindControl<Button>("NewIgnoreGroupBtn")!);
            var nd = await WaitDialog("New ignore group");
            nd.GetVisualDescendants().OfType<TextBox>().First().Text = "Pictures";
            Click(DialogButton(nd, "OK"));
            var ge = await WaitDialog("Ignore group: Pictures");
            ge.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "GroupKindFile").IsChecked = true;
            ge.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "GroupRuleBox").Text = "*.jpg";
            Click(ge.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GroupRuleAdd"));
            Dispatcher.UIThread.RunJobs();
            if (shots != null) ge.CaptureRenderedFrame()?.Save(Path.Combine(shots, "51-group-editor.png"));
            Click(DialogButton(ge, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "group editor closed");
            var pics = t.IgnoreGroups.Single(g => g.Name == "Pictures");
            Assert.Equal(new[] { "*.jpg" }, pics.Files);
            Assert.True(pics.Compare && !pics.Find);
            // a group ticked in Settings doesn't reach folder pairs: a.jpg is still in the pair comparison
            Assert.Contains(CmpLeaves(), r => r.Item.RelPath == "a.jpg");

            // ---- a single rule ticked for Find copies
            view.FindControl<TextBox>("IgnoreFileBox")!.Text = "d.txt";
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid g && g.Children.Contains(view.FindControl<TextBox>("IgnoreFileBox")!)));
            Render();
            var ruleFind = view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "use-find:d.txt");
            Assert.False(ruleFind.IsChecked == true);
            Assert.True(view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "use-compare:d.txt").IsChecked);
            ruleFind.IsChecked = true;
            Click(ruleFind);
            Assert.True(IgnoreSets.UseOf(t, "d.txt", true).Find);
            Shot("52-settings-ticks");
            Tab("TabFind");
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count > 0, "find with rule ticked");
            Assert.Contains(view.FindView, r => r.PathText == "d.txt"); // Settings ticks are for Custom, not folder pairs

            // ---- deleting a linked group unlinks it (after asking)
            Tab("TabSettings");
            Render();
            Click(view.FindControl<Border>("IgnoreGroupTable")!.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-remove:Dev junk"));
            var del = await WaitDialog("Delete ignore group?");
            Assert.Contains(del.GetVisualDescendants().OfType<TextBlock>(), tb => (tb.Text ?? "").Contains("Photos"));
            Click(DialogButton(del, "Delete group"));
            await Until(() => DialogWindow.Open.Count == 0, "group deleted");
            Assert.Empty(photos.IgnoreLinks);
            Assert.DoesNotContain(t.IgnoreGroups, g => g.Name == "Dev junk");

            // ---- the Within box points out a bad value as you type
            view.FindControl<TextBox>("IgnoreWithinBox")!.Text = @"C:\Users\Docs";
            Render();
            Assert.True(view.FindControl<TextBlock>("IgnoreWithinErr")!.IsVisible);
            view.FindControl<TextBox>("IgnoreWithinBox")!.Text = "";
            Render();
            Assert.False(view.FindControl<TextBlock>("IgnoreWithinErr")!.IsVisible);

            // ---- a rule only within Docs: Docs leaves node_modules out, Photos keeps it
            var ignoreBox = view.FindControl<TextBox>("IgnoreBox")!;
            ignoreBox.Text = "node_modules";
            view.FindControl<TextBox>("IgnoreWithinBox")!.Text = @"\Docs\";
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid gr && gr.Children.Contains(ignoreBox)));
            Render();
            Assert.Equal("Docs", IgnoreSets.UseOf(t, "node_modules", false).Within);
            var tableTexts = view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
            Assert.Contains("Docs", tableTexts);
            Assert.Contains("every folder with that name, within Docs", tableTexts);
            Shot("53-within");
            // folder pairs use it only when linked: both pairs, Compare only
            IgnoreSets.SetLink(docs, false, IgnoreSets.FolderKey("node_modules"), compare: true, find: false);
            IgnoreSets.SetLink(photos, false, IgnoreSets.FolderKey("node_modules"), compare: true, find: false);
            store.SaveTargets();
            Tab("TabCompare");
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is Avalonia.Collections.DataGridCollectionView && CmpLeaves().Count > 0, "compare with within");
            Assert.DoesNotContain(CmpLeaves(), r => r.RecordName == "Docs" && r.Item.RelPath.StartsWith("node_modules"));
            Assert.Contains(CmpLeaves(), r => r.RecordName == "Photos" && r.Item.RelPath.StartsWith("node_modules"));

            // ---- edit its Within to both pairs: then neither keeps it
            Tab("TabSettings");
            Render();
            Click(view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "ignore-edit:node_modules"));
            Render();
            var wEdit = view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "IgnEditWithin");
            Assert.Equal("Docs", wEdit.Text);
            wEdit.Text = "Docs; Photos";
            Click(view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "ignore-save"));
            Render();
            Assert.Equal("Docs; Photos", IgnoreSets.UseOf(t, "node_modules", false).Within);
            Tab("TabCompare");
            var before = view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource;
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is Avalonia.Collections.DataGridCollectionView cv2 && !ReferenceEquals(cv2, before), "compare with both");
            Assert.DoesNotContain(CmpLeaves(), r => r.Item.RelPath.StartsWith("node_modules"));

            // ---- the group editor: copy rules from the list, then edit a copy; nothing cascades
            Tab("TabSettings");
            Render();
            Click(view.FindControl<Border>("IgnoreGroupTable")!.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-edit:Pictures"));
            var ed = await WaitDialog("Ignore group: Pictures");
            CheckBox FromList(string tag) => ed.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == tag);
            FromList("from-list:folder:node_modules").IsChecked = true;
            FromList("from-list:file:d.txt").IsChecked = true;
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GroupAddFromList"));
            Render();
            Assert.Equal(new[] { "node_modules" }, pics.Folders);
            Assert.Equal(new[] { "*.jpg", "d.txt" }, pics.Files);
            Assert.Equal("Docs; Photos", IgnoreSets.WithinOf(pics, "node_modules", false)); // copied with its Within
            Assert.False(FromList("from-list:folder:node_modules").IsEnabled); // now "already in the group"

            // edit the copy (rule and Within) in its row
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-rule-edit:node_modules"));
            Render();
            ed.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "GroupEditRule").Text = "node_mods";
            ed.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "GroupEditWithin").Text = "Docs";
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-rule-save"));
            Render();
            Assert.Equal(new[] { "node_mods" }, pics.Folders);
            Assert.Equal("Docs", IgnoreSets.WithinOf(pics, "node_mods", false));
            Assert.Equal("", IgnoreSets.WithinOf(pics, "node_modules", false));
            // a bad edit shows the error and keeps it as it was
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-rule-edit:d.txt"));
            Render();
            ed.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "GroupEditRule").Text = "*.jpg"; // already in the group
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-rule-save"));
            Render();
            Assert.Contains(ed.GetVisualDescendants().OfType<Border>(), b => b.Name == "GroupEditErr");
            Assert.Equal(new[] { "*.jpg", "d.txt" }, pics.Files);
            // the group's own Within: rules without one show it (grey) and use it; a bad Within is pointed out as you type
            var gw = ed.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "GroupWithinAll");
            gw.Text = @"C:\Docs";
            Render();
            Assert.True(ed.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "GroupWithinAllErr").IsVisible);
            Assert.Equal("", pics.GroupWithin); // not saved while invalid
            gw.Text = "Photos";
            Render();
            Assert.False(ed.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "GroupWithinAllErr").IsVisible);
            Assert.Equal("Photos", pics.GroupWithin);
            Assert.Contains(ed.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "Photos (group)");
            Assert.Equal("Photos", IgnoreSets.EffectiveWithin(pics, "*.jpg", true));
            Assert.Equal("Docs", IgnoreSets.EffectiveWithin(pics, "node_mods", false)); // its own wins
            if (shots != null) ed.CaptureRenderedFrame()?.Save(Path.Combine(shots, "54-group-edit.png"));
            Click(ed.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "group-rule-cancel"));
            Render();
            Click(DialogButton(ed, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "group editor closed");
            // the originals in Settings are untouched
            Assert.Contains("node_modules", t.IgnoredFolders);
            Assert.Equal("Docs; Photos", IgnoreSets.UseOf(t, "node_modules", false).Within);
            Assert.Contains("d.txt", t.IgnoredFiles);
            win.Close();
        }
        finally
        {
            store.Targets.RemoveAll(x => x.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
