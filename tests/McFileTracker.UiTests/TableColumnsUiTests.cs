using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class TableColumnsUiTests
{
    static void Pump() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    static async Task Until(Func<bool> ok, string what)
    {
        for (int i = 0; i < 1500; i++) { Dispatcher.UIThread.RunJobs(); if (ok()) return; await Task.Delay(10); }
        throw new Exception("Timed out: " + what);
    }
    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task Tables_fit_their_place_and_columns_resize_fit_and_are_remembered()
    {
        var root = Path.Combine(TestApp.Root, "cols-table-test");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "ssd"));
            Directory.CreateDirectory(Path.Combine(root, "pc"));
            File.WriteAllText(Path.Combine(root, "pc", "a_file_with_a_rather_long_name_to_fit_the_column_to.txt"), "x");
            var t = TargetLocator.Create(Path.Combine(root, "ssd"), "Cols SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = Path.Combine(root, "pc");
            t.IgnoredFolders.Add(@"Some\Quite\Long\Folder\Path\To\Ignore\For\The\Fit");
            store.Targets.Add(t);
            store.SaveTargets();
            var win = new MainWindow { Width = 1400, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Pump();
            void Tab(string name) { var tb = view.FindControl<RadioButton>(name)!; tb.IsChecked = true; Click(tb); Pump(); }

            // ---- Settings: the rules table fits its card (nothing hidden past the edge)
            Tab("TabSettings");
            Pump(); Pump();
            var table = view.FindControl<Border>("IgnoreTable")!;
            Grid Head() => table.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 9);
            double Sum() => Head().ColumnDefinitions.Sum(c => c.Width.Value);
            Assert.True(Sum() <= table.Bounds.Width + 1, $"columns {Sum()} wider than the table {table.Bounds.Width}");
            Assert.True(Sum() >= table.Bounds.Width - 12, $"columns {Sum()} don't fill the table {table.Bounds.Width}");

            // drag the Type column's edge: wider, remembered
            var edge = Head().Children.OfType<Border>().Single(b => b.Name == "ColEdge0");
            var at = edge.TranslatePoint(new Point(edge.Bounds.Width / 2, edge.Bounds.Height / 2), win)!.Value;
            double before = Head().ColumnDefinitions[0].Width.Value;
            win.MouseMove(at);
            win.MouseDown(at, MouseButton.Left);
            for (int i = 1; i <= 10; i++) { win.MouseMove(at + new Point(6 * i, 0)); Pump(); }
            win.MouseUp(at + new Point(60, 0), MouseButton.Left);
            Pump();
            Assert.True(Head().ColumnDefinitions[0].Width.Value >= before + 55, "dragged wider");
            Assert.True(store.Settings.ColumnWidths.TryGetValue("table:settings-rules:0", out var saved) && saved >= before + 55);

            // double-click the Rule column's edge: fits the long rule (capped at 500)
            edge = Head().Children.OfType<Border>().Single(b => b.Name == "ColEdge1");
            at = edge.TranslatePoint(new Point(edge.Bounds.Width / 2, edge.Bounds.Height / 2), win)!.Value;
            win.MouseDown(at, MouseButton.Left); win.MouseUp(at, MouseButton.Left);
            win.MouseDown(at, MouseButton.Left); win.MouseUp(at, MouseButton.Left);
            Pump();
            var rule = table.GetVisualDescendants().OfType<TextBlock>().First(x => x.Text == @"Some\Quite\Long\Folder\Path\To\Ignore\For\The\Fit");
            rule.Measure(Size.Infinity);
            double fitted = Head().ColumnDefinitions[1].Width.Value;
            Assert.True(fitted >= Math.Min(500, rule.DesiredSize.Width), $"fitted {fitted} < text {rule.DesiredSize.Width}");
            Assert.True(store.Settings.ColumnWidths.ContainsKey("table:settings-rules:1"));
            // wider than the card now: it scrolls sideways instead of hiding columns
            var sv = table.GetVisualDescendants().OfType<ScrollViewer>().First(x => x.Name == "Cols:settings-rules");
            Assert.Equal(ScrollBarVisibility.Auto, sv.HorizontalScrollBarVisibility);

            // remembered after the table is built again; Reset brings back the fitting widths
            view.FindControl<TextBox>("IgnoreBox")!.Text = "Temp";
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid g && g.Children.Contains(view.FindControl<TextBox>("IgnoreBox")!)));
            Pump();
            Assert.Equal(fitted, Head().ColumnDefinitions[1].Width.Value);
            Head().ContextMenu!.Items.OfType<MenuItem>().Single(m => m.Header as string == "Reset column widths").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.False(store.Settings.ColumnWidths.ContainsKey("table:settings-rules:1"));
            Assert.True(Sum() <= table.Bounds.Width + 1);

            // ---- a result table: double-click a header's edge fits the column to its longest value (all rows)
            Tab("TabFind");
            var fsb = view.FindControl<ComboBox>("FindSourceBox")!;
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(o => o.Kind == "custom");
            view.FindControl<TextBox>("FindA")!.Text = Path.Combine(root, "pc");
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count == 1, "find");
            Pump();
            var grid = view.FindControl<DataGrid>("FindGrid")!;
            var col = grid.Columns.First(c => c.Header as string == "File in Path A");
            col.Width = new DataGridLength(90);
            Pump();
            var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.Content as string == "File in Path A");
            var right = header.TranslatePoint(new Point(header.Bounds.Width - 2, header.Bounds.Height / 2), win)!.Value;
            // a simulated double-click depends on timing: a few tries
            for (int n = 0; n < 4 && col.Width.Value < 100; n++)
            {
                win.MouseMove(right);
                win.MouseDown(right, MouseButton.Left); win.MouseUp(right, MouseButton.Left);
                win.MouseDown(right, MouseButton.Left); win.MouseUp(right, MouseButton.Left);
                Pump();
                await Task.Delay(600); // past the double-click time, so tries don't run together
            }
            Assert.Equal(GridFit.FitWidth(grid, "File in Path A", "PathText"), col.Width.Value);
            Assert.True(col.Width.Value > 300);
            Assert.True(store.Settings.ColumnWidths.ContainsKey("grid:find:File in Path A"));
            win.Close();
        }
        finally
        {
            store.Targets.RemoveAll(x => x.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
            foreach (var k in store.Settings.ColumnWidths.Keys.Where(k => k.StartsWith("table:") || k.StartsWith("grid:")).ToList()) store.Settings.ColumnWidths.Remove(k);
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
