using System.Windows.Automation;
using System.Windows.Controls.Primitives;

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
        return button;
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
        return card;
    }
    private async Task LightAction(Func<Task<LightActionResult>> action)
    {
        var result = await action();
        if (!result.Success && !closing) host.ShowError(result.Error ?? "Home Assistant no confirmó la acción.");
    }
}
