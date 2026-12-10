using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal partial class VolumeEditor : Wpf.UserControl
{
    private readonly DispatcherTimer typingTimer;
    private int? saved;
    private int observed = -1;
    private bool updating;
    private bool textDirty;
    private bool dragging;
    private bool dragChanged;
    // A null edit requests a reset. The owner resolves the target using the current settings.
    internal event Action<int?>? Edited;

    public VolumeEditor()
    {
        InitializeComponent();
        typingTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        typingTimer.Tick += (_, _) => CommitText(finish: false);
        Number.TextChanged += (_, _) => OnTextChanged();
        Number.GotKeyboardFocus += (_, _) => Number.SelectAll();
        Number.LostKeyboardFocus += (_, _) => CommitText(finish: true);
        Number.PreviewKeyDown += OnNumberKeyDown;
        Level.ValueChanged += (_, _) => OnSliderChanged();
        Level.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true), true);
        Level.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => FinishDrag()), true);
        Level.LostMouseCapture += (_, _) => FinishDrag();
        Reset.Click += (_, _) =>
        {
            typingTimer.Stop();
            textDirty = false;
            dragChanged = false;
            Edited?.Invoke(null);
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) FlushPending(); };
        Unloaded += (_, _) => FlushPending();
        DrawLevel();
    }

    internal void UpdateValue(int? saved, int observed, string resetLabel)
    {
        this.saved = saved;
        this.observed = observed;
        if (!Equals(Reset.ToolTip, resetLabel))
        {
            Reset.ToolTip = resetLabel;
            AutomationProperties.SetName(Reset, resetLabel);
        }
        if (!dragging && !textDirty) DrawLevel();
    }

    private void DrawLevel()
    {
        int? level = saved ?? (observed >= 0 ? observed : null);
        updating = true;
        try
        {
            Level.Value = level ?? 0;
            string number = level?.ToString(CultureInfo.InvariantCulture) ?? "";
            if (Number.Text != number) Number.Text = number;
        }
        finally { updating = false; }
    }

    private void OnSliderChanged()
    {
        if (updating) return;
        int level = (int)Math.Round(Level.Value);
        typingTimer.Stop();
        textDirty = false;
        updating = true;
        try { Number.Text = level.ToString(CultureInfo.InvariantCulture); }
        finally { updating = false; }
        if (dragging) dragChanged = true;
        else Publish(level);
    }

    private void FinishDrag()
    {
        dragging = false;
        if (!dragChanged) return;
        dragChanged = false;
        Publish((int)Math.Round(Level.Value));
    }

    private bool TryRead(out int value) =>
        int.TryParse(Number.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 100;

    private void OnTextChanged()
    {
        if (updating) return;
        textDirty = true;
        typingTimer.Stop();
        if (!TryRead(out var level)) return;
        updating = true;
        try { Level.Value = level; }
        finally { updating = false; }
        typingTimer.Start();
    }

    private void CommitText(bool finish)
    {
        typingTimer.Stop();
        if (!textDirty) return;
        if (TryRead(out var level)) Publish(level);
        if (finish)
        {
            textDirty = false;
            DrawLevel();
        }
    }

    private void OnNumberKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitText(finish: true);
            Number.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            typingTimer.Stop();
            textDirty = false;
            DrawLevel();
            Number.SelectAll();
            e.Handled = true;
        }
    }

    internal void FlushPending()
    {
        FinishDrag();
        CommitText(finish: true);
    }

    private void Publish(int value)
    {
        if (value == saved) return;
        saved = value;
        Edited?.Invoke(value);
    }
}
