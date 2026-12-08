using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class ColumnResizeTests
{
    static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Drags a column's right edge with the mouse, like the user does.</summary>
    static void DragEdge(Window win, DataGrid grid, string header, double dx)
    {
        var h = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(x => (x.Content as string ?? "").StartsWith(header));
        var right = h.TranslatePoint(new Point(h.Bounds.Width - 1, h.Bounds.Height / 2), win)!.Value;
        win.MouseMove(right);
        win.MouseDown(right, MouseButton.Left);
        for (int i = 1; i <= 10; i++) { win.MouseMove(right + new Point(dx * i / 10, 0)); Pump(); }
        win.MouseUp(right + new Point(dx, 0), MouseButton.Left);
        Pump();
    }

    static double W(DataGrid g, string key) => g.Columns.First(c => (c.SortMemberPath ?? c.Header as string) == key).ActualWidth;

    [AvaloniaFact]
    public void Every_column_can_be_widened_and_narrowed_with_the_mouse()
    {
        var root = Path.Combine(TestApp.Root, "columns-test");
        Directory.CreateDirectory(Path.Combine(root, "t"));
        var store = McFileTracker.App.App.Instance.Store;
        var t = TargetLocator.Create(Path.Combine(root, "t"), "Columns", TargetKind.Folder, store.Targets, out _)!;
        store.Targets.Add(t);
        try
        {
            var win = new MainWindow { Width = 2600, Height = 760 };
            win.Show();
            win.ShowTarget(t);
            Pump();
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            var grid = view.FindControl<DataGrid>("ResultsGrid")!;
            Pump();

            // just clicking a column's edge (no drag) must not change any width (Path used to shrink)
            var keys = new[] { "Status", "Path", "Size", "PcDate", "BackupDate", "Note" };
            foreach (var header in new[] { "Path", "Status", "Size", "PC modified", "Backup modified", "Note" })
            {
                var widths = keys.Select(k => W(grid, k)).ToArray();
                DragEdge(win, grid, header, 0);
                Assert.Equal(widths, keys.Select(k => W(grid, k)).ToArray());
            }

            foreach (var (header, key) in new[] { ("Status", "Status"), ("Path", "Path"), ("Size", "Size"), ("PC modified", "PcDate"), ("Backup modified", "BackupDate"), ("Note", "Note") })
            {
                var before = W(grid, key);
                DragEdge(win, grid, header, 150);
                var wider = W(grid, key);
                Assert.True(wider >= before + 140, $"{header}: widened only from {before} to {wider}");
                DragEdge(win, grid, header, -100);
                var narrower = W(grid, key);
                Assert.True(narrower <= wider - 90, $"{header}: narrowed only from {wider} to {narrower}");
            }
            win.Width = 1000;
            Pump();
            // wider than the window: a horizontal scrollbar instead of squeezing other columns
            Assert.True(grid.Columns.Sum(c => c.IsVisible ? c.ActualWidth : 0) > grid.Bounds.Width);
            win.Close();
        }
        finally
        {
            store.Targets.Remove(t);
            store.Settings.ColumnWidths.Clear();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
