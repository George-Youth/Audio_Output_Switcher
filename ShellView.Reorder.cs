using System.Windows;
using System.Windows.Input;
using Wpf = System.Windows;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AudioSwitcher;

internal partial class ShellView
{
    private const string SidebarAppFormat = "AudioSwitcher.SidebarAppKey";

    private AppRow? ReadDraggedApp(Wpf.IDataObject data) =>
        data.GetData(SidebarAppFormat, false) is string key ? rows.FirstOrDefault(row => Keys.Equals(row.Key, key)) : null;

    private void AppGripDown(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).CaptureMouse()) appReorder.Press(sender, e);
        e.Handled = true;
    }

    private void AppGripUp(object sender, MouseButtonEventArgs e)
    {
        appReorder.ReleasePress();
        if (sender is FrameworkElement { IsMouseCaptured: true } grip) grip.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void AppGripMove(object sender, MouseEventArgs e)
    {
        appReorder.TryDrag(sender, e, row =>
        {
            if (sender is FrameworkElement { IsMouseCaptured: true } grip) grip.ReleaseMouseCapture();
            var data = new Wpf.DataObject();
            data.SetData(SidebarAppFormat, row.Key);
            return data;
        });
        if (e.Handled) PostRender();
    }

    private void AppGripFeedback(object sender, Wpf.GiveFeedbackEventArgs e) => ReorderList<AppRow>.Feedback(e);
    private void AppsDragOver(object sender, Wpf.DragEventArgs e) => appReorder.Over(e);
    private void AppsDragLeave(object sender, Wpf.DragEventArgs e) => appReorder.Leave();
    private void AppsDrop(object sender, Wpf.DragEventArgs e) => appReorder.Drop(e);

    private void MoveApp(string key, int destination)
    {
        if (destination < 0 || destination >= rows.Count) return;
        if (rows.FirstOrDefault(row => Keys.Equals(row.Key, key)) is not { } source) return;
        appReorder.Move(source, rows[destination], rows.IndexOf(source) < destination);
    }

    private void SaveAppMove(AppRow source, AppRow target, bool after)
    {
        int destination = ReorderList<AppRow>.Destination(rows.IndexOf(source), rows.IndexOf(target), after);
        var keys = rows.Where(row => row.IsPinned == source.IsPinned).Select(row => row.Key).ToArray();
        if (!source.IsPinned) destination -= rows.Count - keys.Length;
        SaveChanges(() =>
        {
            router.Save(config => appOrder.SaveMove(config, keys, source.Key, destination));
            appOrder.ClearOverride(source.IsPinned);
        });
    }
}
