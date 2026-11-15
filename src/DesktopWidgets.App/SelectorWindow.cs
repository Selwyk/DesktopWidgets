namespace DesktopWidgets.App;

public sealed class SelectorWindow : Window
{
    private readonly AppHost host;
    private readonly ListBox bars = new() { MinHeight = 180 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    public SelectorWindow(AppHost host)
    {
        this.host = host;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Title = "Desktop Widgets · Barras"; Width = 440; Height = 450; MinWidth = 380; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel { Margin = new Thickness(16), Background = (Brush)Application.Current.FindResource("Surface") };
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom);
        var create = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var template = new ComboBox { ItemsSource = BarTemplates.Names, SelectedIndex = 0, Width = 170, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(template, "Plantilla para nueva barra");
        create.Children.Add(template);
        create.Children.Add(BarWindow.Button("Crear barra", "Crear barra desde plantilla", () => { var bar = host.Manager.Create((string)template.SelectedItem); host.ShowEditor(bar.Id); }));
        footer.Children.Add(create);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(BarWindow.Button("Abrir", "Abrir barra seleccionada", () => WithSelected(id => host.Manager.Open(id))));
        actions.Children.Add(BarWindow.Button("Editar", "Editar barra seleccionada", () => WithSelected(id => host.ShowEditor(id))));
        actions.Children.Add(BarWindow.Button("Cerrar barra", "Cerrar solo barra seleccionada", () => WithSelected(host.Manager.Close)));
        actions.Children.Add(BarWindow.Button("Eliminar…", "Eliminar configuración de barra", () => WithSelected(id =>
        { if (MessageBox.Show(this, "¿Eliminar esta barra y su configuración? Las demás barras se conservarán.", "Eliminar barra", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) host.Manager.Delete(id); })));
        footer.Children.Add(actions); footer.Children.Add(status);
        root.Children.Add(footer);
        var heading = new TextBlock { Text = "Barras independientes", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        System.Windows.Automation.AutomationProperties.SetName(bars, "Barras guardadas");
        bars.MouseDoubleClick += (_, _) => WithSelected(id => host.Manager.Open(id));
        root.Children.Add(bars); Content = root;
        host.Manager.Changed += Reload;
        Closed += (_, _) => host.Manager.Changed -= Reload;
        Reload();
    }
    private void WithSelected(Action<Guid> action) { if (bars.SelectedItem is ListBoxItem { Tag: Guid id }) action(id); }
    private void Reload()
    {
        var selected = (bars.SelectedItem as ListBoxItem)?.Tag;
        bars.Items.Clear();
        foreach (var bar in host.Manager.Configuration.Bars)
        {
            var item = new ListBoxItem { Content = bar.Name + (bar.IsOpen ? "   · abierta" : "   · cerrada"), Tag = bar.Id, Padding = new Thickness(6) };
            bars.Items.Add(item); if (Equals(selected, bar.Id)) bars.SelectedItem = item;
        }
        if (bars.SelectedIndex < 0 && bars.Items.Count > 0) bars.SelectedIndex = 0;
        status.Text = host.Status ?? "Luces es una plantilla vacía: Home Assistant se añadirá en una versión posterior.";
    }
}
