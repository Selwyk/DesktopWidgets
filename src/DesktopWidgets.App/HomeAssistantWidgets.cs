using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace DesktopWidgets.App;

public sealed partial class BarWindow
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static void LightIcon(TextBlock icon, LightPowerState power)
    {
        icon.FontFamily = power is LightPowerState.On or LightPowerState.Off ? IconFont : new FontFamily("Segoe UI");
        icon.Text = power is LightPowerState.On or LightPowerState.Off ? "\uE781" : power == LightPowerState.Unavailable ? "!" : "?";
        icon.Foreground = power switch { LightPowerState.On => Brushes.Gold, LightPowerState.Off => Brushes.Gray, LightPowerState.Unavailable => Brushes.DarkOrange, _ => Brushes.LightSlateGray };
    }
    private FrameworkElement CompactHomeAssistant(WidgetInstance widget)
    {
        if (widget.Type == WidgetCatalog.Proxmox) return SystemIndicator(widget, expanded: false);
        if (widget.Type == WidgetCatalog.HomeEntity) return EntityIndicator(widget, expanded: false);
        var icon = new TextBlock { FontFamily = IconFont, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120, Margin = new Thickness(4, 0, 0, 0) };
        var presentation = WidgetCatalog.ResolvePresentation(widget);
        icon.Visibility = presentation == WidgetPresentation.ValueOnly ? Visibility.Collapsed : Visibility.Visible;
        text.Visibility = presentation == WidgetPresentation.IconOnly ? Visibility.Collapsed : Visibility.Visible;
        if (presentation == WidgetPresentation.ValueOnly) text.Margin = new Thickness(0);
        var panel = new StackPanel { Orientation = Orientation.Horizontal }; panel.Children.Add(icon); panel.Children.Add(text);
        var button = Button(panel, "Home Assistant", () => { });
        button.MinWidth = 27; button.Padding = new Thickness(5, 3, 5, 3); button.Margin = new Thickness(1, 0, 1, 0); button.Background = Brushes.Transparent; button.BorderBrush = Brushes.Transparent;
        button.Click += (_, _) =>
        {
            if (widget.Type == WidgetCatalog.Light)
            {
                var view = HomeAssistantPresentation.Light(host.HomeAssistant.State, widget);
                if (HomeAssistantWidgetSettings.CanToggleOnClick(widget) && view.CanControl && view.EntityId != null) _ = LightAction(() => host.HomeAssistant.ToggleAsync(view.EntityId));
                else if (Opacity > 0) new ToolTip { Content = button.ToolTip, PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = false, IsOpen = true };
            }
            else ToggleExpanded();
        };
        if (widget.Type == WidgetCatalog.Light) button.ContextMenu = LightMenu(widget);
        homeAssistantUpdates.Add(state =>
        {
            string value, tooltip;
            if (widget.Type == WidgetCatalog.Light)
            {
                var view = HomeAssistantPresentation.Light(state, widget); LightIcon(icon, view.Power);
                value = view.Name + " · " + HomeAssistantPresentation.PowerText(view.Power);
                tooltip = HomeAssistantPresentation.LightTooltip(state, widget);
            }
            else if (widget.Type == WidgetCatalog.LightCount)
            {
                icon.Text = "\uE781"; icon.Foreground = Brushes.LightSlateGray;
                value = HomeAssistantPresentation.CountText(state, widget);
                tooltip = (widget.Alias.Length > 0 ? widget.Alias : "Luces encendidas / seleccionadas") + "\n" + value + "\n" + string.Join("\n", HomeAssistantWidgetSettings.GetLightIds(widget)) + "\nHA: " + HomeAssistantPresentation.ConnectionText(state.Connection);
            }
            else
            {
                icon.Text = state.Connection == HomeAssistantConnectionState.Connected ? "\uE73E" : "\uE774";
                icon.Foreground = state.Connection == HomeAssistantConnectionState.Connected ? Brushes.LightGreen : Brushes.LightSlateGray;
                value = HomeAssistantPresentation.ConnectionText(state.Connection);
                tooltip = (widget.Alias.Length > 0 ? widget.Alias : "Home Assistant") + "\n" + value + (state.Error == null ? "" : "\n" + state.Error);
            }
            text.Text = widget.Type == WidgetCatalog.Light || widget.Alias.Length == 0 ? value : widget.Alias + " · " + value;
            button.ToolTip = tooltip; AutomationProperties.SetName(button, "Home Assistant: " + value);
        });
        return WithNotificationHighlight(widget, button);
    }
    private ContextMenu LightMenu(WidgetInstance widget)
    {
        var menu = new ContextMenu();
        var on = new MenuItem { Header = "Encender" }; var off = new MenuItem { Header = "Apagar" };
        on.Click += (_, _) => { if (HomeAssistantWidgetSettings.GetLightId(widget) is { } id) _ = LightAction(() => host.HomeAssistant.SetPowerAsync(id, true)); };
        off.Click += (_, _) => { if (HomeAssistantWidgetSettings.GetLightId(widget) is { } id) _ = LightAction(() => host.HomeAssistant.SetPowerAsync(id, false)); };
        menu.Items.Add(on); menu.Items.Add(off);
        Add(menu, "Ver controles de esta barra", () => { if (!Config.Expanded) ToggleExpanded(); });
        Add(menu, "Editar luz / vista…", () => host.ShowEditor(BarId));
        menu.Opened += (_, _) => { var view = HomeAssistantPresentation.Light(host.HomeAssistant.State, widget); on.IsEnabled = off.IsEnabled = view.CanControl; };
        return menu;
    }
    private FrameworkElement ExpandedHomeAssistant(WidgetInstance widget)
    {
        if (widget.Type == WidgetCatalog.Proxmox) return SystemIndicator(widget, expanded: true);
        if (widget.Type == WidgetCatalog.HomeEntity) return EntityIndicator(widget, expanded: true);
        if (widget.Type != WidgetCatalog.Light)
        {
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), MaxWidth = 286 };
            homeAssistantUpdates.Add(state =>
            {
                label.Text = (widget.Alias.Length > 0 ? widget.Alias : widget.Type == WidgetCatalog.LightCount ? "Luces" : "Home Assistant") + " · " + (widget.Type == WidgetCatalog.LightCount ? HomeAssistantPresentation.CountText(state, widget) : HomeAssistantPresentation.ConnectionText(state.Connection));
                label.ToolTip = widget.Type == WidgetCatalog.LightCount ? string.Join("\n", HomeAssistantWidgetSettings.GetLightIds(widget)) : state.Error;
            });
            return label;
        }
        var card = new StackPanel { Width = 286, Margin = new Thickness(0, 0, 0, 12) };
        var heading = new DockPanel(); var icon = new TextBlock { FontSize = 17, Margin = new Thickness(0, 0, 6, 0) };
        heading.Children.Add(icon);
        var name = new TextBlock { MaxWidth = 253, TextTrimming = TextTrimming.CharacterEllipsis }; heading.Children.Add(name); card.Children.Add(heading);
        var status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4), Foreground = Brushes.LightSteelBlue };
        card.Children.Add(status);
        var power = Button("Encender", "Alternar luz", () => { if (HomeAssistantWidgetSettings.GetLightId(widget) is { } id) _ = LightAction(() => host.HomeAssistant.ToggleAsync(id)); });
        card.Children.Add(power);
        var brightness = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetName(slider, "Intensidad de " + HomeAssistantWidgetSettings.GetLightId(widget));
        var apply = Button("Aplicar", "Aplicar intensidad de " + HomeAssistantWidgetSettings.GetLightId(widget), () => { if (HomeAssistantWidgetSettings.GetLightId(widget) is { } id) _ = LightAction(() => host.HomeAssistant.SetBrightnessAsync(id, (int)slider.Value)); });
        DockPanel.SetDock(apply, Dock.Right); brightness.Children.Add(apply); brightness.Children.Add(slider); card.Children.Add(brightness);
        var setting = false; var dirty = false;
        slider.ValueChanged += (_, _) => { if (!setting) dirty = true; };
        homeAssistantUpdates.Add(state =>
        {
            var view = HomeAssistantPresentation.Light(state, widget);
            LightIcon(icon, view.Power); name.Text = view.Name; name.ToolTip = HomeAssistantPresentation.LightTooltip(state, widget);
            AutomationProperties.SetName(power, "Alternar luz " + view.EntityId);
            power.Content = view.Power == LightPowerState.On ? "Apagar" : "Encender"; power.IsEnabled = view.CanControl;
            status.Text = HomeAssistantPresentation.PowerText(view.Power) + (view.BrightnessPercent is { } b ? " · " + b + "%" : "") + (view.Pending ? " · Esperando confirmación…" : "") + (view.Error is { } error ? "\n" + error : "");
            brightness.Visibility = view.SupportsBrightness ? Visibility.Visible : Visibility.Collapsed;
            slider.IsEnabled = apply.IsEnabled = view.CanControl;
            // Keep a keyboard/mouse draft until Apply; refresh it after an action or disconnect.
            if (!dirty || view.Pending || !view.CanControl) { setting = true; slider.Value = view.BrightnessPercent ?? 0; setting = false; dirty = false; }
            slider.ToolTip = "Intensidad propuesta: " + (int)slider.Value + "%. Pulsa Aplicar para enviar.";
        });
        return WithNotificationHighlight(widget, card);
    }
    private FrameworkElement WithNotificationHighlight(WidgetInstance widget, FrameworkElement element)
    {
        if (HomeAssistantWidgetSettings.GetIndicatorId(widget) is not { } entityId) return element;
        var overlay = new Border
        {
            CornerRadius = new CornerRadius(5), Opacity = 0.32, IsHitTestVisible = false, Margin = element.Margin
        };
        AutomationProperties.SetAutomationId(overlay, "notification-" + entityId);
        var grid = new Grid();
        grid.Children.Add(element);
        grid.Children.Add(overlay);
        notificationUpdates.Add(() => overlay.Background = host.Notifications.AccentFor(entityId));
        return grid;
    }

    private static readonly Dictionary<EntityIcon, Geometry> EntityIcons = new()
    {
        [EntityIcon.DoorClosed] = Geometry.Parse("M 3,15 L 3,2 13,2 13,15 Z M 10,8 L 11,8"),
        [EntityIcon.DoorOpen] = Geometry.Parse("M 3,3 L 10,1 10,15 3,13 Z M 10,3 L 13,3 13,13 M 7,8 L 8,8"),
        [EntityIcon.Sensor] = Geometry.Parse("M 3,3 L 13,3 13,13 3,13 Z M 5,8 L 7,8 8,5 9,11 10,8 11,8"),
        [EntityIcon.Shield] = Geometry.Parse("M 8,1 L 14,4 13,10 Q 12,13 8,15 Q 4,13 3,10 L 2,4 Z"),
        [EntityIcon.Alarm] = Geometry.Parse("M 8,1 L 15,14 1,14 Z M 8,5 L 8,9 M 8,11 L 8,12"),
        [EntityIcon.Bell] = Geometry.Parse("M 2,11 L 4,9 4,6 Q 4,3 8,2 Q 12,3 12,6 L 12,9 14,11 Z M 6,13 Q 8,16 10,13"),
        [EntityIcon.Television] = Geometry.Parse("M 1,2 L 15,2 15,12 1,12 Z M 8,12 L 8,15 M 5,15 L 11,15"),
        [EntityIcon.Washer] = Geometry.Parse("M 2,1 L 14,1 14,15 2,15 Z M 2,4 L 14,4 M 4,2.6 L 6,2.6 M 8,6 A 3.5,3.5 0 1 1 8,13 A 3.5,3.5 0 1 1 8,6"),
        [EntityIcon.Unknown] = Geometry.Parse("M 5,5 Q 5,2 8,2 Q 11,2 11,5 Q 11,7 8,8 L 8,10 M 8,12 L 8,14")
    };

    private FrameworkElement EntityIndicator(WidgetInstance widget, bool expanded)
    {
        var id = HomeAssistantWidgetSettings.GetIndicatorId(widget);
        var domain = HomeEntityCatalog.Domain(id);
        var canBeDevice = domain is EntityDomain.MediaPlayer or EntityDomain.Sensor;
        var showCompactTime = !expanded && canBeDevice && widget.Settings.GetValueOrDefault(DevicePresentation.ShowTimeSetting) == "true";
        var presentation = WidgetCatalog.ResolvePresentation(widget);
        var icon = new System.Windows.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center,
            Visibility = !expanded && presentation == WidgetPresentation.ValueOnly ? Visibility.Collapsed : Visibility.Visible
        };
        var text = new TextBlock
        {
            Margin = new Thickness(icon.Visibility == Visibility.Visible ? 6 : 0, 0, 0, 0),
            MaxWidth = expanded ? 252 : 120, TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = !expanded && presentation == WidgetPresentation.IconOnly ? Visibility.Collapsed : Visibility.Visible
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var availableBadge = new TextBlock { Foreground = Brushes.DarkOrange, Margin = new Thickness(3, 0, 0, 0), Visibility = Visibility.Collapsed };
        var progress = new ProgressBar { Height = 6, Maximum = 100, Margin = new Thickness(6, 5, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(progress, "Progreso estimado");
        var lines = new StackPanel();
        lines.Children.Add(text);
        if (expanded && canBeDevice) lines.Children.Add(progress);
        content.Children.Add(icon); content.Children.Add(availableBadge); content.Children.Add(lines);
        var tooltipText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var tooltip = new ToolTip { Content = tooltipText, Placement = PlacementMode.Bottom };
        var target = new Border
        {
            Focusable = true, Background = Brushes.Transparent, Child = content, ToolTip = tooltip,
            Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(1, 0, 1, expanded ? 8 : 0), MinWidth = 27
        };
        ToolTipService.SetShowsToolTipOnKeyboardFocus(target, true);
        ToolTipService.SetShowDuration(target, int.MaxValue);
        AutomationProperties.SetAutomationId(target, "entity-" + id);
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        EntityDisplay? display = null;
        HomeDeviceReading? reading = null;
        void KeepTimer()
        {
            if (target.IsLoaded && (tooltip.IsOpen || (expanded || showCompactTime)
                && reading is { } current && (current.PowerChangedAt != null || current.Observation.Value is "washing" or "paused")))
                timer.Start();
            else timer.Stop();
        }
        void UpdateTemporal()
        {
            if (display == null) return;
            var now = DateTimeOffset.Now;
            var actual = id == null ? "" : HomeEntityCatalog.Name(host.HomeAssistant.State, id);
            var prefix = actual != "" && actual != id && actual != display.Name ? actual + "\n" : "";
            var details = reading != null ? DevicePresentation.Details(reading, now) : null;
            var secondary = details is { Text.Length: > 0 } ? "\n" + details.Text : "";
            tooltipText.Text = prefix + display.Tooltip(id, now) + secondary;
            text.Text = expanded ? display.Name + "\n" + display.State + secondary : showCompactTime
                ? details?.Compact ?? (presentation == WidgetPresentation.IconOnly ? "" : display.State) : display.State;
            if (showCompactTime && presentation == WidgetPresentation.IconOnly)
                text.Visibility = text.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = details?.Progress != null ? Visibility.Visible : Visibility.Collapsed;
            if (details?.Progress is { } percent) progress.Value = percent;
        }
        timer.Tick += (_, _) => UpdateTemporal();
        tooltip.Opened += (_, _) => { UpdateTemporal(); KeepTimer(); };
        tooltip.Closed += (_, _) => KeepTimer();
        target.Loaded += (_, _) => KeepTimer();
        target.Unloaded += (_, _) => { timer.Stop(); tooltip.IsOpen = false; };
        homeAssistantUpdates.Add(state =>
        {
            var next = EntityPresentation.Describe(state, widget);
            var device = canBeDevice && id != null && state.Connection == HomeAssistantConnectionState.Connected
                ? host.Notifications.ReadDevice(id) : null;
            if (device != null)
            {
                next = DevicePresentation.Apply(next, widget, device);
                if (device.IsWasher && device.Observation.Available && state.Entities.GetValueOrDefault(id!)?.Available != true)
                    next = next with { Availability = "Datos auxiliares disponibles · entidad principal no disponible" };
            }
            else if (id != null && domain == EntityDomain.Sensor)
            {
                var profile = host.Manager.Configuration.HomeDevices.FirstOrDefault(item => item.EntityId == id);
                if (HomeDeviceProjection.UsesWasher(profile, state.Entities.GetValueOrDefault(id)))
                    next = next with { Icon = EntityIcon.Washer };
            }
            if (domain == EntityDomain.MediaPlayer)
            {
                var observation = id == null ? null : state.Entities.GetValueOrDefault(id);
                var available = state.Connection == HomeAssistantConnectionState.Connected && observation?.Available == true;
                availableBadge.Text = state.Connection == HomeAssistantConnectionState.Connected && observation?.Value == "unknown" ? "?" : "!";
                availableBadge.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            }
            if (display == next && reading == device) return;
            display = next;
            reading = device;
            icon.Data = EntityIcons[display.Icon];
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(display.Color));
            brush.Freeze();
            icon.Stroke = text.Foreground = brush;
            AutomationProperties.SetName(target, display.Name + " · " + display.State);
            UpdateTemporal();
            KeepTimer();
        });
        return WithNotificationHighlight(widget, target);
    }
    private void UpdateNotificationHighlights()
    {
        foreach (var update in notificationUpdates) update();
    }
    private async Task LightAction(Func<Task<LightActionResult>> action)
    {
        var result = await action();
        if (!result.Success && !closing) host.ShowError(result.Error ?? "Home Assistant no confirmó la acción.");
    }
}
