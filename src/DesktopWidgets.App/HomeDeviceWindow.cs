using System.Globalization;
using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class HomeDeviceWindow : Window
{
    private readonly AppHost host;
    private readonly string id;
    private readonly EntityDomain? domain;
    private readonly Dictionary<DeviceRole, string> links;
    private readonly ComboBox kind = new() { ItemsSource = new[] { "Detectar automáticamente", "Sensor genérico", "Lavadora" } };
    private readonly ComboBox eventType = new() { IsEditable = true };
    private readonly TextBox freshness = new() { MaxLength = 3 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel bindings = new();

    public HomeDeviceWindow(AppHost host, string id)
    {
        this.host = host; this.id = id; domain = HomeEntityCatalog.Domain(id);
        var existing = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => p.EntityId == id) ?? new HomeDeviceProfile(id);
        links = new(existing.Links);
        Title = "Desktop Widgets · Configurar dispositivo";
        Width = 560; Height = 610; MinWidth = 420; MinHeight = 360;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => { if (Owner?.Opacity == 0) { Opacity = 0; ShowActivated = false; ShowInTaskbar = false; } };
        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel();
        var actions = new WrapPanel();
        actions.Children.Add(BarWindow.Button("Guardar dispositivo", "Guardar dispositivo Home Assistant", Save));
        actions.Children.Add(BarWindow.Button("Cancelar", "Cancelar dispositivo Home Assistant", () => DialogResult = false));
        footer.Children.Add(actions); footer.Children.Add(status); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = HomeEntityCatalog.Name(host.HomeAssistant.State, id) + "\n" + id,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Los vínculos y avisos de esta entidad se comparten entre barras.", TextWrapping = TextWrapping.Wrap });
        if (domain == EntityDomain.Sensor)
        {
            kind.SelectedIndex = (int)existing.Kind;
            AutomationProperties.SetName(kind, "Tipo de dispositivo");
            body.Children.Add(kind);
            kind.SelectionChanged += (_, _) => BuildBindings();
        }
        eventType.Text = existing.CompletionEventType ?? "";
        AutomationProperties.SetName(eventType, "Tipo de evento de fin");
        freshness.Text = existing.FreshMinutes.ToString(CultureInfo.InvariantCulture);
        AutomationProperties.SetName(freshness, "Validez temporal en minutos");
        body.Children.Add(bindings);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        BuildBindings();
    }

    private void BuildBindings()
    {
        bindings.Children.Clear();
        foreach (var role in HomeDeviceProfile.Roles(domain, (HomeDeviceKind)Math.Max(0, kind.SelectedIndex)))
        {
            var label = role switch
            {
                DeviceRole.Power => "Alimentación (sensor binario fiable)",
                DeviceRole.RunState => "Estado de ejecución",
                DeviceRole.Completion => "Fin de lavado",
                DeviceRole.Error => "Error",
                _ => "Tiempo restante o fecha prevista"
            };
            bindings.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
            var selected = links.GetValueOrDefault(role);
            bindings.Children.Add(new TextBlock { Text = selected != null ? HomeEntityCatalog.Name(host.HomeAssistant.State, selected) + " · " + selected : "Sin vínculo",
                TextWrapping = TextWrapping.Wrap });
            var buttons = new WrapPanel();
            buttons.Children.Add(BarWindow.Button("Elegir…", "Elegir " + label, () =>
            {
                var picker = new EntityPickerWindow(host, selected == null ? [] : [selected], single: true,
                    domains: HomeDeviceProfile.LinkDomains(role)) { Owner = this };
                if (picker.ShowDialog() != true) return;
                var chosen = picker.SelectedIds[0];
                if (chosen == id || links.Any(pair => pair.Key != role && pair.Value == chosen))
                {
                    status.Text = "Elige otra entidad. Cada vínculo debe ser distinto de la principal y de los demás.";
                    return;
                }
                links[role] = chosen;
                if (role == DeviceRole.Completion && chosen != selected) eventType.Text = "";
                status.Text = "";
                BuildBindings();
            }));
            if (selected != null) buttons.Children.Add(BarWindow.Button("Quitar", "Quitar " + label, () =>
            {
                links.Remove(role);
                if (role == DeviceRole.Completion) eventType.Text = "";
                BuildBindings();
            }));
            bindings.Children.Add(buttons);
            if (role == DeviceRole.Completion && HomeEntityCatalog.Domain(selected) == EntityDomain.Event)
            {
                var previous = eventType.Text;
                eventType.ItemsSource = host.HomeAssistant.State.Entities.GetValueOrDefault(selected!)?.Details?.EventTypes;
                eventType.Text = previous;
                bindings.Children.Add(new TextBlock { Text = "Tipo de evento de fin (vacío para cualquiera)" });
                bindings.Children.Add(eventType);
            }
        }
        if (domain == EntityDomain.Sensor && kind.SelectedIndex != (int)HomeDeviceKind.Sensor)
        {
            bindings.Children.Add(new TextBlock { Text = "Validez de lecturas para estimar el fin (1–120 min)" });
            bindings.Children.Add(freshness);
        }
    }

    private void Save()
    {
        var minutes = HomeDeviceProfile.DefaultFreshMinutes;
        if (domain == EntityDomain.Sensor && kind.SelectedIndex != (int)HomeDeviceKind.Sensor
            && (!int.TryParse(freshness.Text, NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes is < 1 or > 120))
        {
            status.Text = "Introduce una validez entre 1 y 120 minutos.";
            return;
        }
        if (eventType.Text.Trim().Length > 255) { status.Text = "El tipo de evento admite hasta 255 caracteres."; return; }
        var profile = new HomeDeviceProfile(id)
        {
            Kind = (HomeDeviceKind)Math.Max(0, kind.SelectedIndex), Links = links, CompletionEventType = eventType.Text, FreshMinutes = minutes
        }.Normalize();
        if (profile != null && host.SaveDeviceProfile(profile)) DialogResult = true;
        else status.Text = host.Status ?? "No se pudo guardar el dispositivo.";
    }
}
