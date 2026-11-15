using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class LightPickerWindow : Window
{
    private readonly AppHost host;
    private readonly bool single;
    private readonly HashSet<string> chosen;
    private readonly StackPanel rows = new();
    private readonly TextBox search = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    public IReadOnlyList<string> SelectedIds => chosen.Order(StringComparer.Ordinal).ToArray();
    public LightPickerWindow(AppHost host, IEnumerable<string>? selected = null, bool single = false)
    {
        this.host = host; this.single = single; chosen = new((selected ?? []).Where(HomeAssistantContract.IsLight), StringComparer.Ordinal);
        Title = single ? "Elegir luz" : "Seleccionar luces"; Width = 490; Height = 490; MinWidth = 390; MinHeight = 320;
        Style = (Style)Application.Current.FindResource(typeof(Window)); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => { if (Owner?.Opacity == 0) { Opacity = 0; ShowActivated = false; ShowInTaskbar = false; } };
        var root = new DockPanel { Margin = new Thickness(16), Background = (Brush)Application.Current.FindResource("Surface") };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = "Buscar por nombre o entity_id" });
        AutomationProperties.SetName(search, "Buscar luces"); search.TextChanged += (_, _) => Reload(); top.Children.Add(search);
        top.Children.Add(BarWindow.Button("Configurar conexión…", "Configurar Home Assistant", host.ShowHomeAssistantSetup));
        top.Children.Add(status); root.Children.Add(top);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(BarWindow.Button("Usar selección", "Usar luces seleccionadas", () => { if (!single || chosen.Count == 1) DialogResult = true; else status.Text = "Selecciona una luz."; }));
        bottom.Children.Add(BarWindow.Button("Cancelar", "Cancelar selección", () => DialogResult = false)); root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Content = root;
        host.HomeAssistant.Changed += OnChanged; Closed += (_, _) => host.HomeAssistant.Changed -= OnChanged; Reload();
    }
    private void OnChanged() { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => { if (IsLoaded) Reload(); }); }
    private void Reload()
    {
        var snapshot = host.HomeAssistant.State;
        status.Text = HomeAssistantPresentation.ConnectionText(snapshot.Connection) + " · " + chosen.Count + " seleccionadas";
        rows.Children.Clear();
        var ids = snapshot.Lights.Keys.Concat(chosen).Distinct(StringComparer.Ordinal).OrderBy(id => snapshot.Lights.GetValueOrDefault(id)?.Name ?? id, StringComparer.CurrentCultureIgnoreCase);
        foreach (var id in ids)
        {
            var light = snapshot.Lights.GetValueOrDefault(id);
            var label = (light?.Name ?? "Entidad guardada") + " · " + id;
            if (!label.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
            var power = snapshot.Connection == HomeAssistantConnectionState.Connected ? light?.Power ?? LightPowerState.Unknown : LightPowerState.Unknown;
            var box = new CheckBox { Content = new TextBlock { Text = label + "\n" + HomeAssistantPresentation.PowerText(power), TextWrapping = TextWrapping.Wrap }, IsChecked = chosen.Contains(id), Margin = new Thickness(0, 7, 0, 7) };
            AutomationProperties.SetName(box, id);
            box.Checked += (_, _) => { if (single) { chosen.Clear(); chosen.Add(id); Reload(); } else { chosen.Add(id); status.Text = HomeAssistantPresentation.ConnectionText(snapshot.Connection) + " · " + chosen.Count + " seleccionadas"; } };
            box.Unchecked += (_, _) => { chosen.Remove(id); status.Text = HomeAssistantPresentation.ConnectionText(snapshot.Connection) + " · " + chosen.Count + " seleccionadas"; };
            rows.Children.Add(box);
        }
        if (rows.Children.Count == 0) rows.Children.Add(new TextBlock { Text = snapshot.Lights.Count == 0 ? "Conecta Home Assistant para consultar sus entidades light.*. No se añade ninguna automáticamente." : "Sin coincidencias.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) });
    }
}
