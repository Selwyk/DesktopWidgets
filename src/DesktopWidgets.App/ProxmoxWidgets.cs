using System.Windows.Automation;
using System.Windows.Threading;

namespace DesktopWidgets.App;

public sealed partial class BarWindow
{
    private FrameworkElement SystemIndicator(WidgetInstance widget, bool expanded)
    {
        var id = HomeAssistantWidgetSettings.GetIndicatorId(widget);
        var panel = new StackPanel { MaxWidth = expanded ? 286 : 180 };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { FontFamily = IconFont, FontSize = 16, Margin = new Thickness(0, 0, 5, 0) };
        var text = new TextBlock { MaxWidth = expanded ? 256 : 150, TextWrapping = TextWrapping.Wrap };
        heading.Children.Add(icon); heading.Children.Add(text); panel.Children.Add(heading);
        var details = new StackPanel(); if (expanded) panel.Children.Add(details);
        var tipText = new TextBlock { MaxWidth = 420, TextWrapping = TextWrapping.Wrap };
        var tooltip = new ToolTip { Content = new ScrollViewer { Content = tipText, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        var target = new Border { Child = panel, Background = Brushes.Transparent, Focusable = true, Padding = new Thickness(5, 3, 5, 3), ToolTip = tooltip, Margin = new Thickness(1, 0, 1, expanded ? 8 : 0) };
        AutomationProperties.SetAutomationId(target, "proxmox-" + id); ToolTipService.SetShowsToolTipOnKeyboardFocus(target, true); ToolTipService.SetShowDuration(target, int.MaxValue);
        SystemDisplay? rendered = null;
        void Render()
        {
            var view = ProxmoxPresentation.Describe(host.HomeAssistant.State, widget, host.Manager.Configuration.HomeDevices, DateTimeOffset.UtcNow);
            tipText.Text = view.Tooltip;
            if (rendered?.Tooltip == view.Tooltip) return;
            rendered = view;
            var kind = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => p.EntityId == id)?.Kind;
            icon.Text = kind switch { HomeDeviceKind.ProxmoxNode => "\uE968", HomeDeviceKind.ProxmoxLxc => "\uE7F4", _ => "\uE977" };
            icon.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(view.Color));
            var presentation = WidgetCatalog.ResolvePresentation(widget);
            icon.Visibility = !expanded && presentation == WidgetPresentation.ValueOnly ? Visibility.Collapsed : Visibility.Visible;
            text.Visibility = !expanded && presentation == WidgetPresentation.IconOnly ? Visibility.Collapsed : Visibility.Visible;
            text.Text = expanded ? view.Name + " · " + view.Status : view.Compact;
            AutomationProperties.SetName(target, view.Name + " · " + view.Status);
            if (!expanded) return;
            details.Children.Clear();
            foreach (var (role, metric) in view.Metrics)
            {
                details.Children.Add(new TextBlock { Text = ProxmoxSystems.RoleLabel(role) + ": " + metric.Text, TextWrapping = TextWrapping.Wrap });
                if (metric.Percent is { } percent) details.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = percent, Height = 4, Margin = new Thickness(0, 1, 0, 4), IsHitTestVisible = false });
            }
            if (view.Members.Count > 0)
            {
                details.Children.Add(new TextBlock { Text = "Sistemas seleccionados", Margin = new Thickness(0, 5, 0, 2) });
                var list = new ListBox { ItemsSource = view.Members, MaxHeight = 150 };
                VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
                details.Children.Add(list);
            }
        }
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Render();
        tooltip.Opened += (_, _) => { Render(); timer.Start(); };
        tooltip.Closed += (_, _) => { if (!expanded) timer.Stop(); };
        target.Loaded += (_, _) => { Render(); if (expanded) timer.Start(); };
        target.Unloaded += (_, _) => { timer.Stop(); tooltip.IsOpen = false; };
        homeAssistantUpdates.Add(_ => Render());
        return WithNotificationHighlight(widget, target);
    }
}
