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

public class IgnoreUpUiTests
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

    static void Render() { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static void MakeFile(string path, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)size, size).ToArray());
    }

    [AvaloniaFact]
    public async Task Folders_can_go_up_to_the_top_folder_per_side_and_both_sides_share_a_folder()
    {
        var root = Path.Combine(TestApp.Root, "up-test");
        var pc = Path.Combine(root, "pc");
        var ssd = Path.Combine(root, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(pc, @"Photos\2025\Jan\a.jpg"), 11);
            MakeFile(Path.Combine(pc, @"Photos\2025\Feb\b.jpg"), 12);
            MakeFile(Path.Combine(pc, @"Photos\2024\c.jpg"), 13);
            MakeFile(Path.Combine(ssd, @"Back\Photos\2025\Jan\a.jpg"), 11); // same place
            MakeFile(Path.Combine(ssd, @"Back\Old\Pics\Feb\b.jpg"), 12);    // elsewhere, other folders
            var t = TargetLocator.Create(ssd, "Up SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = Path.Combine(root, "dl");
            Directory.CreateDirectory(t.DownloadPath);
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            var tab = view.FindControl<RadioButton>("TabFind")!; tab.IsChecked = true; Click(tab); Dispatcher.UIThread.RunJobs();
            var fsb = view.FindControl<ComboBox>("FindSourceBox")!;
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(o => o.Kind == "custom");
            view.FindControl<TextBox>("FindA")!.Text = pc;
            view.FindControl<TextBox>("FindB")!.Text = "Back";
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count > 0, "find");
            foreach (var f in new[] { "FfMissing", "FfSimilar", "FfElsewhere", "FfSame" })
            {
                var tb = view.FindControl<Avalonia.Controls.Primitives.ToggleButton>(f)!;
                if (tb.IsChecked != true) { tb.IsChecked = true; Click(tb); }
            }
            await Until(() => view.FindView.Count == 3, "all three rows");
            var fGrid = view.FindControl<DataGrid>("FindGrid")!;
            async Task<DialogWindow> Open(params string[] paths)
            {
                fGrid.SelectedItems.Clear();
                foreach (var r in view.FindView.Where(r => paths.Contains(r.PathText))) fGrid.SelectedItems.Add(r);
                fGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Ignore this folder in A…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                DialogWindow? d = null;
                await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title == "Ignore in A")) != null, "dialog");
                Render();
                return d!;
            }
            List<IgnorePickItem> Shown(DialogWindow d) => (List<IgnorePickItem>)d.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "IgnPickList").ItemsSource!;
            string[] Paths(DialogWindow d) => Shown(d).Select(i => i.Path).OrderBy(x => x).ToArray();
            Button RowBtn(DialogWindow d, string name, string path) { Render(); return d.GetVisualDescendants().OfType<Button>().First(b => b.Name == name && b.DataContext is IgnorePickItem it && it.Path == path); }
            async Task Close(DialogWindow d) { var c = d.GetVisualDescendants().OfType<Button>().Where(b => b.Content as string == "Cancel").ToList(); Click(c[0]); await Until(() => DialogWindow.Open.Count == 0, "closed: " + c.Count + " " + string.Join("/", DialogWindow.Open.Select(x => x.Title))); }

            // ---- A: Jan + Feb make 2025; ↑ to Photos warns about 2024; ↺ goes back
            var d = await Open(@"Photos\2025\Jan\a.jpg", @"Photos\2025\Feb\b.jpg");
            Assert.Equal(new[] { @"Photos\2025" }, Paths(d));
            Click(RowBtn(d, "IgnPickUp", @"Photos\2025"));
            var item = Shown(d).Single();
            Assert.Equal("Photos", item.Path);
            Assert.False(item.CanUp); // the top folder inside Path A
            Assert.Contains("didn't select", item.Note);
            Assert.Contains(@"Photos\2024", item.NoteTip);
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            if (shots != null) { Directory.CreateDirectory(shots); Render(); d.CaptureRenderedFrame()?.Save(Path.Combine(shots, "65-ignore-up.png")); }
            Click(RowBtn(d, "IgnPickReset", "Photos"));
            Assert.Equal(@"Photos\2025", item.Path);
            Assert.Equal("", item.Note);
            await Close(d);

            // ---- folding: Photos\2025\Jan up to Photos takes in Photos\2024's row
            d = await Open(@"Photos\2025\Jan\a.jpg", @"Photos\2024\c.jpg");
            Assert.Equal(new[] { @"Photos\2024", @"Photos\2025\Jan" }, Paths(d));
            Click(RowBtn(d, "IgnPickUp", @"Photos\2025\Jan"));
            Click(RowBtn(d, "IgnPickUp", @"Photos\2025"));
            Assert.Equal(new[] { "Photos" }, Paths(d));
            Assert.Contains("1 folded", d.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "IgnPickCount").Text);
            Assert.Contains(@"Photos\2025\Feb", Shown(d).Single().NoteTip); // Feb wasn't selected
            Click(RowBtn(d, "IgnPickReset", "Photos"));
            Assert.Equal(new[] { @"Photos\2024", @"Photos\2025\Jan" }, Paths(d));
            await Close(d);

            // ---- switching sides rebuilds that side's list: Both (following B) → A → B → Both
            d = await Open(@"Photos\2025\Jan\a.jpg", @"Photos\2025\Feb\b.jpg");
            RadioButton Radio(string n) => d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == n);
            bool FollowShown() => d.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "IgnFollowRow").IsVisible;
            Radio("IgnPickBoth").IsChecked = true; Render();
            Radio("IgnFollowB").IsChecked = true; Render();
            Assert.Equal(new[] { "Old", @"Photos\2025\Jan" }, Paths(d));
            Assert.Contains("not in Path A", Shown(d).Single(i => i.Path == "Old").Note);
            Radio("IgnPickA").IsChecked = true; Render();
            Assert.Equal(new[] { @"Photos\2025" }, Paths(d));
            Assert.False(FollowShown());
            Radio("IgnPickB").IsChecked = true; Render();
            Assert.Equal(new[] { "Old", "Photos" }, Paths(d)); // in Path B, Photos holds only 2025\Jan
            Assert.All(Shown(d), i => Assert.Equal("", i.Note)); // B only: nothing to say about Path A
            Radio("IgnPickBoth").IsChecked = true; Render();
            Assert.True(FollowShown());
            Assert.Contains("not in Path A", Shown(d).Single(i => i.Path == "Old").Note); // still following B
            Radio("IgnPickA").IsChecked = true; Render();
            Assert.Equal(new[] { @"Photos\2025" }, Paths(d));
            await Close(d);

            // ---- both sides: a's folder is the same in A and B; b's differs (follow A, or B)
            d = await Open(@"Photos\2025\Jan\a.jpg", @"Photos\2025\Feb\b.jpg");
            d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPickBoth").IsChecked = true;
            Render();
            Assert.True(d.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "IgnFollowRow").IsVisible);
            Assert.Equal(new[] { @"Photos\2025" }, Paths(d)); // Jan shared + Feb from A: all of 2025, on both sides
            Assert.Equal("", Shown(d).Single().Note);
            d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnFollowB").IsChecked = true;
            Render();
            // B's Old holds only Pics\Feb (selected), so it climbs to Old; it isn't in Path A
            Assert.Equal(new[] { "Old", @"Photos\2025\Jan" }, Paths(d));
            var old = Shown(d).Single(i => i.Path == "Old");
            Assert.Contains("not in Path A", old.Note);
            Assert.False(old.CanUp); // the top folder
            var jan = Shown(d).Single(i => i.Path == @"Photos\2025\Jan");
            Click(RowBtn(d, "IgnPickUp", @"Photos\2025\Jan"));
            Assert.Equal(@"Photos\2025", jan.Path);
            Assert.Contains(@"Photos\2025\Feb", jan.NoteTip); // A's Feb wasn't part of it
            Click(RowBtn(d, "IgnPickReset", @"Photos\2025"));
            // ignoring: the raised folder goes on both sides
            d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnTemporary").IsChecked = true;
            Click(d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "ignored");
            var ign = view.FindIgnores(null);
            Assert.Contains(@"\Old", ign.A);
            Assert.Contains(@"\Old", ign.B);
            Assert.Contains(@"Photos\2025\Jan", ign.B);
            // ---- this name everywhere: the rule is the name of the folder the row shows (after ↑ too)
            await Until(() => !view.IsBusy && view.FindView.Any(r => r.PathText == @"Photos\2024\c.jpg"), "searched again");
            d = await Open(@"Photos\2024\c.jpg");
            Assert.True(d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnByPath").IsChecked);
            d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnByName").IsChecked = true;
            Render();
            Assert.True(d.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "IgnByNameNote").IsVisible);
            Click(d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "ignored by name");
            Assert.Contains("2024", view.FindIgnores(null).A);
            Assert.DoesNotContain(view.FindView, r => r.PathText.StartsWith(@"Photos\2024"));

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
