using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AudioSwitcher;

internal abstract class ReorderRow : INotifyPropertyChanged
{
    private double targetOffset;
    private AnimationClock? offsetClock;
    public TranslateTransform Offset { get; } = new();
    public bool Lifted { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed(string property = "") =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    internal void SetLifted(bool lifted)
    {
        if (Lifted == lifted) return;
        Lifted = lifted;
        Changed(nameof(Lifted));
    }

    internal void SetOffset(double value, bool animate, double? start = null)
    {
        var property = TranslateTransform.YProperty;
        if (start == null && value == targetOffset && (animate || offsetClock == null)) return;
        double from = start ?? Offset.Y;
        targetOffset = value;
        if (offsetClock != null)
        {
            offsetClock.Completed -= OffsetCompleted;
            Offset.ApplyAnimationClock(property, null);
            offsetClock = null;
        }
        if (!animate || !SystemParameters.ClientAreaAnimation || Math.Abs(from - value) < 0.1)
        {
            Offset.Y = value;
            return;
        }
        // New clocks start on the next frame. Retain the current position even
        // when another drag event changes the destination before that frame.
        Offset.Y = from;
        var motion = new DoubleAnimation(from, value, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        offsetClock = motion.CreateClock();
        offsetClock.Completed += OffsetCompleted;
        Offset.ApplyAnimationClock(property, offsetClock);
    }

    private void OffsetCompleted(object? sender, EventArgs e)
    {
        if (offsetClock == null || !ReferenceEquals(sender, offsetClock)) return;
        offsetClock.Completed -= OffsetCompleted;
        Offset.Y = targetOffset;
        Offset.ApplyAnimationClock(TranslateTransform.YProperty, null);
        offsetClock = null;
    }
}

internal sealed class ReorderList<T> where T : ReorderRow
{
    private readonly Controls.ItemsControl list;
    private readonly ObservableCollection<T> rows;
    private readonly Func<Wpf.IDataObject, T?> readSource;
    private readonly Action<T, T, bool> saveMove;
    private readonly Func<T, T, bool>? sameGroup;
    private readonly DispatcherTimer? scrollTimer;
    private Controls.ScrollContentPresenter? viewport;
    private Wpf.Point pointerInViewport;
    private T? pressed, preview;
    private Wpf.Point pressPoint;
    private double grabOffset;
    private int previewIndex = -1;
    private bool dragging;
    private DispatcherOperation? pendingLeave;

    internal ReorderList(Controls.ItemsControl list, ObservableCollection<T> rows,
        Func<Wpf.IDataObject, T?> readSource, Action<T, T, bool> saveMove, bool scrollAtEdge = false,
        Func<T, T, bool>? sameGroup = null)
    {
        this.list = list;
        this.rows = rows;
        this.readSource = readSource;
        this.saveMove = saveMove;
        this.sameGroup = sameGroup;
        if (scrollAtEdge)
        {
            scrollTimer = new DispatcherTimer(DispatcherPriority.Input, list.Dispatcher) { Interval = TimeSpan.FromMilliseconds(25) };
            scrollTimer.Tick += ScrollAtEdge;
        }
    }

    internal T? ActiveSource => preview ?? (dragging ? pressed : null);
    internal bool Moving { get; private set; }

    internal void ReleasePress()
    {
        if (!dragging) pressed = null;
    }

    internal void Press(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: T source }) return;
        pressed = source;
        pressPoint = e.GetPosition(list);
        if (Slot(rows.IndexOf(source)) is { } slot)
            grabOffset = e.GetPosition(slot).Y - source.Offset.Y;
    }

    internal void TryDrag(object sender, MouseEventArgs e, Func<T, Wpf.DataObject> makeData)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { pressed = null; return; }
        if (dragging || pressed is not { } source || sender is not FrameworkElement grip ||
            !ReferenceEquals(source, grip.DataContext)) return;
        var delta = e.GetPosition(list) - pressPoint;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragging = true;
        try { Wpf.DragDrop.DoDragDrop(grip, makeData(source), Wpf.DragDropEffects.Move); }
        finally
        {
            pressed = null;
            dragging = false;
            ClearPreview();
            Mouse.UpdateCursor();
        }
        e.Handled = true;
    }

    internal static void Feedback(Wpf.GiveFeedbackEventArgs e)
    {
        if ((e.Effects & Wpf.DragDropEffects.Move) == 0) return;
        Mouse.SetCursor(System.Windows.Input.Cursors.Hand);
        e.UseDefaultCursors = false;
        e.Handled = true;
    }

    private FrameworkElement? Slot(int index) => index < 0 ? null :
        list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;

    private FrameworkElement? ItemsPanel => Slot(0) is { } first ? VisualTreeHelper.GetParent(first) as FrameworkElement : null;

    internal static int Destination(int from, int target, bool after) =>
        from == target ? from : target + (after ? 1 : 0) - (from < target ? 1 : 0);

    // Always hit-test original layout slots, even while the card itself is moving.
    private int TargetAt(Wpf.Point point, FrameworkElement panel, out bool after)
    {
        after = false;
        if (point.X < 0 || point.X >= panel.ActualWidth || point.Y < 0) return -1;
        int first = 0, last = rows.Count - 1;
        while (first <= last)
        {
            int i = first + (last - first) / 2;
            if (Slot(i) is not { } slot) return -1;
            double y = point.Y - slot.TranslatePoint(default, panel).Y;
            if (y < 0) last = i - 1;
            else if (y >= slot.ActualHeight) first = i + 1;
            else
            {
                after = y >= slot.ActualHeight / 2;
                return i;
            }
        }
        return -1;
    }

    private bool InViewport(Wpf.DragEventArgs e, FrameworkElement panel)
    {
        if (scrollTimer == null) return true;
        viewport ??= FindViewport(panel);
        if (viewport == null) return false;
        var point = e.GetPosition(viewport);
        return point.X >= 0 && point.X < viewport.ActualWidth && point.Y >= 0 && point.Y < viewport.ActualHeight;
    }

    internal void Over(Wpf.DragEventArgs e)
    {
        pendingLeave?.Abort();
        pendingLeave = null;
        var source = readSource(e.Data);
        var panel = ItemsPanel;
        bool valid = source != null && panel != null && InViewport(e, panel) && PreviewAt(source, e.GetPosition(panel), panel);
        if (!valid) ClearPreview();
        else if (scrollTimer != null && panel != null)
        {
            viewport ??= FindViewport(panel);
            if (viewport != null)
            {
                pointerInViewport = e.GetPosition(viewport);
                if (EdgeStep() != 0) scrollTimer.Start();
                else scrollTimer.Stop();
            }
        }
        e.Effects = valid ? Wpf.DragDropEffects.Move : Wpf.DragDropEffects.None;
        e.Handled = true;
    }

    private bool PreviewAt(T source, Wpf.Point point, FrameworkElement panel)
    {
        int from = rows.IndexOf(source), target = TargetAt(point, panel, out bool after);
        if (target < 0 || Slot(from) is not { } slot || sameGroup?.Invoke(source, rows[target]) == false) return false;
        if (!ReferenceEquals(source, preview))
        {
            ClearPreview();
            preview = source;
            source.SetLifted(true);
        }
        double handleY = dragging && ReferenceEquals(pressed, source) ? grabOffset : slot.ActualHeight / 2;
        double top = Math.Clamp(point.Y - handleY, 0, Math.Max(0, panel.ActualHeight - slot.ActualHeight));
        // Keep the lifted card inside its section even when the pointer is near the boundary.
        if (sameGroup != null && Slot(target) is { } targetSlot)
        {
            double targetTop = targetSlot.TranslatePoint(default, panel).Y;
            if (target > 0 && !sameGroup(source, rows[target - 1]))
                top = Math.Max(top, targetTop);
            if (target + 1 < rows.Count && !sameGroup(source, rows[target + 1]))
                top = Math.Min(top, targetTop + targetSlot.ActualHeight - slot.ActualHeight);
        }
        source.SetOffset(top - slot.TranslatePoint(default, panel).Y, animate: false);
        int destination = Destination(from, target, after);
        if (destination == previewIndex) return true;
        for (int i = 0; i < rows.Count; i++)
        {
            if (i == from) continue;
            double offset = i > from && i <= destination ? -slot.ActualHeight
                : i < from && i >= destination ? slot.ActualHeight : 0;
            rows[i].SetOffset(offset, animate: true);
        }
        previewIndex = destination;
        return true;
    }

    private static Controls.ScrollContentPresenter? FindViewport(FrameworkElement panel)
    {
        for (DependencyObject? p = panel; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is Controls.ScrollContentPresenter presenter) return presenter;
        return null;
    }

    private double EdgeStep()
    {
        if (viewport?.TemplatedParent is not Controls.ScrollViewer scroller ||
            pointerInViewport.X < 0 || pointerInViewport.X >= viewport.ActualWidth) return 0;
        const double edge = 28;
        double y = pointerInViewport.Y, bottom = viewport.ActualHeight - y;
        if (y >= 0 && y < edge && scroller.VerticalOffset > 0) return -(edge - y) / 2;
        if (bottom >= 0 && bottom < edge && scroller.VerticalOffset < scroller.ScrollableHeight) return (edge - bottom) / 2;
        return 0;
    }

    private void ScrollAtEdge(object? sender, EventArgs e)
    {
        double step = EdgeStep();
        if (step == 0 || preview == null || viewport?.TemplatedParent is not Controls.ScrollViewer scroller ||
            ItemsPanel is not { } panel)
        {
            scrollTimer?.Stop();
            return;
        }
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + step);
        scroller.UpdateLayout();
        if (!PreviewAt(preview, viewport.TranslatePoint(pointerInViewport, panel), panel)) ClearPreview();
    }

    internal void Leave()
    {
        // OLE sends leave/enter on crossing child visuals. A paired enter keeps
        // the preview alive, while leaving the whole list restores its order.
        if (preview != null && pendingLeave == null)
            pendingLeave = list.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                pendingLeave = null;
                ClearPreview();
            }));
    }

    internal void ClearPreview(bool animate = true)
    {
        pendingLeave?.Abort();
        pendingLeave = null;
        scrollTimer?.Stop();
        viewport = null;
        if (preview == null && animate) return;
        preview?.SetLifted(false);
        preview = null;
        previewIndex = -1;
        foreach (var row in rows) row.SetOffset(0, animate);
    }

    internal void Drop(Wpf.DragEventArgs e)
    {
        var source = readSource(e.Data);
        bool after = false;
        int target = ItemsPanel is { } panel && InViewport(e, panel) ? TargetAt(e.GetPosition(panel), panel, out after) : -1;
        bool valid = source != null && target >= 0 && Move(source, rows[target], after);
        if (!valid) ClearPreview();
        e.Effects = valid ? Wpf.DragDropEffects.Move : Wpf.DragDropEffects.None;
        e.Handled = true;
    }

    internal bool Move(T source, T target, bool after)
    {
        int from = rows.IndexOf(source), to = rows.IndexOf(target);
        int destination = Destination(from, to, after);
        if (from < 0 || to < 0 || sameGroup?.Invoke(source, target) == false) return false;
        if (from == destination) { ClearPreview(); return true; }

        var positions = new Dictionary<T, double>();
        // A fast reversal can leave rows animating outside the final range.
        for (int i = 0; i < rows.Count; i++)
            if (Slot(i) is { } slot)
                positions[rows[i]] = slot.TranslatePoint(default, list).Y + rows[i].Offset.Y;
        ClearPreview(animate: false);
        Moving = true;
        try
        {
            saveMove(source, target, after);
            rows.Move(from, destination);
            list.UpdateLayout();
            for (int i = 0; i < rows.Count; i++)
                if (positions.TryGetValue(rows[i], out double y) && Slot(i) is { } slot)
                    rows[i].SetOffset(0, animate: true, start: y - slot.TranslatePoint(default, list).Y);
        }
        finally { Moving = false; }
        return true;
    }
}
