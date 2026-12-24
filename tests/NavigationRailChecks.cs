using System.Windows.Automation;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace AudioSwitcher.Checks;

internal static partial class UiChecks
{
    private static void CheckNavigationRail(MainForm form, ShellView shell)
    {
        var apps = ById<WC.ListBox>(shell, "AppsList");
        var selection = apps.SelectedItem;
        var toggle = ById<WC.Button>(shell, "ToggleSidebar");
        double collapsedLeft = CheckRailState(shell, expanded: false);
        Snapshot(shell, "rail-collapsed.png");
        var home = ById<WC.Button>(shell, "Home");
        var hint = (WC.ToolTip)home.ToolTip;
        hint.PlacementTarget = home;
        hint.IsOpen = true;
        try
        {
            Wait(() => Nodes(hint).OfType<WC.TextBlock>().Any(t => t.IsVisible && t.Text == "主页"),
                "The collapsed home button's tooltip did not render the navigation label.");
            Assert(ReferenceEquals(hint.Style, home.FindResource(typeof(WC.ToolTip))), "The rail tooltip did not use the glass theme.");
            Snapshot(hint, "rail-tooltip.png");
        }
        finally { hint.IsOpen = false; }
        Click(toggle);
        Assert(CheckRailState(shell, expanded: true) > collapsedLeft, "Expanding the rail did not reserve space for its labels.");
        Snapshot(shell, "rail-expanded.png");
        Assert(ReferenceEquals(selection, apps.SelectedItem), "Toggling the rail changed the selected app.");
        Click(home);
        Assert(ReferenceEquals(selection, apps.SelectedItem) && apps.IsVisible, "Clicking Home on the home page lost the active app.");
        var settingsButton = ById<WC.Button>(shell, "OpenSettings");
        Click(settingsButton);
        CheckSettingsPage(shell);
        Snapshot(shell, "settings-only.png");
        Click(settingsButton);
        CheckSettingsPage(shell);
        Click(home);
        Assert(ReferenceEquals(selection, apps.SelectedItem) && apps.IsVisible, "Returning home lost the active app.");

        SetClientSize(form, shell, 760, 570);
        CheckRailState(shell, expanded: true);
        Snapshot(shell, "rail-expanded-narrow.png");
        SetClientSize(form, shell, 560, 410);
        CheckRailState(shell, expanded: true);
        var work = (W.FrameworkElement)shell.FindName("WorkArea");
        CheckInsideWorkArea(ById<VolumeEditor>(shell, "RouteVolume_usb"), work);
        CheckInsideWorkArea(ById<WC.Button>(shell, "RouteHandle_usb"), work);
        Snapshot(shell, "rail-expanded-minimum.png");
        Click(settingsButton);
        CheckInsideWorkArea(ById<WC.ComboBox>(shell, "DefaultDevice"), work);
        CheckInsideWorkArea(ById<VolumeEditor>(shell, "DefaultVolume:usb"), work);
        CheckSettingsPage(shell);
        Click(toggle);
        CheckSettingsPage(shell);
        Assert(WC.ToolTipService.GetIsEnabled(home), "Collapsing the rail on the settings page did not restore its tooltips.");
        Assert(ReferenceEquals(selection, apps.SelectedItem), "Navigating or resizing lost the selected app.");
        Click(home);
        CheckRailState(shell, expanded: false);
        _ = ById<VolumeEditor>(shell, "RouteVolume_usb");
    }

    private static void CheckSettingsPage(ShellView shell)
    {
        shell.UpdateLayout();
        var rail = (W.FrameworkElement)shell.FindName("ToolRail");
        var layout = (W.FrameworkElement)shell.FindName("ShellLayout");
        var work = (W.FrameworkElement)shell.FindName("WorkArea");
        var settings = ById<WC.ComboBox>(shell, "DefaultDevice");
        Assert(!Visible<WC.ListBox>(shell, "AppsList").Any() && !Visible<WC.Button>(shell, "AddApplication").Any()
            && !Visible<WC.Button>(shell, "RouteAddDevice").Any(), "The settings page still shows home controls.");
        double railRight = rail.TranslatePoint(new W.Point(rail.ActualWidth, 0), layout).X;
        double left = work.TranslatePoint(default, layout).X;
        Assert(left >= railRight - 1 && left < railRight + 32 && left + work.ActualWidth >= layout.ActualWidth - 16,
            "The settings page left the application column empty or overlapped the navigation rail.");
        CheckInsideWorkArea(settings, work);
    }

    private static void CheckInsideWorkArea(W.FrameworkElement control, W.FrameworkElement work)
    {
        double x = control.TranslatePoint(default, work).X;
        Assert(control.ActualWidth > 0 && x >= -1 && x + control.ActualWidth <= work.ActualWidth + 1,
            $"The right pane clipped {AutomationProperties.GetAutomationId(control)} at width {work.ActualWidth}.");
    }

    private static double CheckRailState(ShellView shell, bool expanded)
    {
        shell.UpdateLayout();
        W.Rect Bounds(W.FrameworkElement element) => new(element.TranslatePoint(default, shell), element.RenderSize);
        double railRight = Bounds((W.FrameworkElement)shell.FindName("ToolRail")).Right;
        (string id, string text)[] actions = [("AppBrand", "音频输出切换器"), ("Home", "主页"), ("Refresh", "刷新"), ("OpenSettings", "设置"),
            ("ToggleSidebar", expanded ? "收起侧边栏" : "展开侧边栏")];
        foreach (var (id, text) in actions)
        {
            var button = ById<W.FrameworkElement>(shell, id);
            Assert(id == "AppBrand" ? button is not WC.Primitives.ButtonBase && !button.Focusable : button is WC.Button,
                $"Unexpected interaction role for {id}.");
            Assert(AutomationProperties.GetName(button) == text, $"The {id} button lost its accessible label.");
            var labels = Nodes(button).OfType<WC.TextBlock>().Where(t => t.IsVisible && t.Text == text).ToArray();
            Assert(labels.Length == (expanded ? 1 : 0), $"Unexpected label visibility for {id} (expanded={expanded}).");
            var icons = Nodes(button).OfType<W.FrameworkElement>().Where(e => e.IsVisible && e.ActualWidth > 0 &&
                (e is W.Shapes.Path or WC.Image || e is WC.TextBlock { Text.Length: 1 } glyph && char.GetUnicodeCategory(glyph.Text[0]) == System.Globalization.UnicodeCategory.PrivateUse));
            Assert(icons.Any(), $"The {id} icon is missing.");
            if (expanded)
            {
                var label = Bounds(labels[0]);
                Assert(icons.Select(Bounds).Any(icon => icon.Right <= label.Left + 1 &&
                    icon.Top < label.Bottom && icon.Bottom > label.Top), $"The {id} label was not beside its icon.");
            }
            else
            {
                Assert(button.ToolTip is WC.ToolTip tip && Equals(tip.Content, text) && WC.ToolTipService.GetIsEnabled(button),
                    $"Hovering over {id} would not show its action name.");
            }
            railRight = Math.Max(railRight, Bounds(button).Right);
        }

        var app = Bounds((W.FrameworkElement)shell.FindName("AppPanel"));
        var work = Bounds((W.FrameworkElement)shell.FindName("WorkArea"));
        _ = ById<WC.ListBox>(shell, "AppsList");
        foreach (var panel in new[] { app, work })
            Assert(panel.Width > 0 && panel.Height > 0 && panel.Left >= railRight - 1 && panel.Right <= shell.ActualWidth + 1,
                $"A panel was covered by the rail or extended outside the window at width {shell.ActualWidth}.");
        var overlap = W.Rect.Intersect(app, work);
        Assert(overlap.IsEmpty || overlap.Width < 1 || overlap.Height < 1, "The application list overlaps the work area.");
        return app.Left;
    }
}
