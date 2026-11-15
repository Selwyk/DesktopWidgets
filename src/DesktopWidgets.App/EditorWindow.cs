using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class EditorWindow : Window
{
    private readonly AppHost host;
    private readonly Dictionary<Guid, BarConfiguration> drafts = [];
    private readonly ComboBox selection = new();
    private readonly ContentControl pane = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    public EditorWindow(AppHost host)
    {
        this.host = host; Title = "Desktop Widgets · Editor";
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Width = 820; Height = 690; MinWidth = 700; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel { Margin = new Thickness(16), Background = (Brush)Application.Current.FindResource("Surface") };
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(new TextBlock { Text = "Cada vista tiene su propio contenido y orden. Los cambios se aplican al guardar.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        bottom.Children.Add(BarWindow.Button("Guardar todas las barras editadas", "Guardar configuración de barras", SaveDrafts)); bottom.Children.Add(status); root.Children.Add(bottom);
        selection.DisplayMemberPath = "Name"; AutomationProperties.SetName(selection, "Barra a editar");
        selection.SelectionChanged += (_, _) => { if (selection.SelectedItem is BarConfiguration bar) BuildPane(Draft(bar.Id)); };
        DockPanel.SetDock(selection, Dock.Top); root.Children.Add(selection);
        root.Children.Add(new ScrollViewer { Content = pane, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root; Select(null);
    }
    private BarConfiguration Draft(Guid id)
    {
        if (!drafts.TryGetValue(id, out var draft)) drafts[id] = draft = host.Manager.Configuration.Bars.First(x => x.Id == id).Clone();
        return draft;
    }
    public void Select(Guid? id)
    {
        var selectedId = id ?? (selection.SelectedItem as BarConfiguration)?.Id;
        selection.ItemsSource = host.Manager.Configuration.Bars.ToArray();
        selection.SelectedItem = host.Manager.Configuration.Bars.FirstOrDefault(x => x.Id == selectedId) ?? host.Manager.Configuration.Bars.FirstOrDefault();
        if (selection.SelectedItem == null) pane.Content = new TextBlock { Text = "Crea una barra desde el selector o la bandeja." };
    }
    public void SaveDrafts()
    {
        foreach (var draft in drafts.Values.Where(d => host.Manager.Configuration.Bars.Any(b => b.Id == d.Id))) host.Manager.Update(draft.Clone());
        status.Text = host.SaveNow() ? "Configuración guardada." : host.Status;
        Select((selection.SelectedItem as BarConfiguration)?.Id);
    }
    private void BuildPane(BarConfiguration draft)
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock { Text = "Nombre" });
        var name = new TextBox { Text = draft.Name, MaxLength = 80 }; AutomationProperties.SetName(name, "Nombre de barra");
        name.TextChanged += (_, _) => draft.Name = name.Text; root.Children.Add(name);
        var options = new WrapPanel();
        var orientation = new ComboBox { ItemsSource = new[] { "Horizontal", "Vertical" }, SelectedIndex = (int)draft.Orientation, Width = 145, Margin = new Thickness(0, 4, 12, 8) };
        AutomationProperties.SetName(orientation, "Orientación"); orientation.SelectionChanged += (_, _) => draft.Orientation = (BarOrientation)orientation.SelectedIndex;
        var scale = new ComboBox { ItemsSource = new[] { "Pequeña", "Normal", "Grande" }, SelectedIndex = (int)draft.Scale, Width = 145, Margin = new Thickness(0, 4, 12, 8) };
        AutomationProperties.SetName(scale, "Escala de interfaz"); scale.SelectionChanged += (_, _) => draft.Scale = (UiScale)scale.SelectedIndex;
        var pin = new CheckBox { Content = "Siempre visible", IsChecked = draft.AlwaysOnTop, VerticalAlignment = VerticalAlignment.Center };
        pin.Checked += (_, _) => draft.AlwaysOnTop = true; pin.Unchecked += (_, _) => draft.AlwaysOnTop = false;
        options.Children.Add(orientation); options.Children.Add(scale); options.Children.Add(pin); root.Children.Add(options);
        var ha = new StackPanel { Margin = new Thickness(0, 2, 0, 8) };
        ha.Children.Add(new TextBlock { Text = "Home Assistant · luces individuales", FontWeight = FontWeights.SemiBold });
        var haActions = new WrapPanel();
        haActions.Children.Add(BarWindow.Button("Conexión…", "Configurar Home Assistant", host.ShowHomeAssistantSetup));
        var target = new ComboBox { ItemsSource = new[] { "Ambas vistas", "Compacta", "Expandida" }, SelectedIndex = 0, MinWidth = 125, Margin = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetName(target, "Vistas para añadir luces"); haActions.Children.Add(target);
        haActions.Children.Add(BarWindow.Button("Elegir luces…", "Añadir luces individuales", () =>
        {
            var picker = new LightPickerWindow(host) { Owner = this };
            if (picker.ShowDialog() != true) return;
            var lists = target.SelectedIndex switch { 1 => new[] { draft.Compact }, 2 => new[] { draft.ExpandedWidgets }, _ => new[] { draft.Compact, draft.ExpandedWidgets } };
            if (lists.Any(list => list.Count + picker.SelectedIds.Count > 20)) { status.Text = "Máximo 20 módulos por vista. Selecciona menos luces."; return; }
            foreach (var list in lists) foreach (var id in picker.SelectedIds) list.Add(LightWidget(id));
            BuildPane(draft);
        }));
        ha.Children.Add(haActions); root.Children.Add(ha);
        var grid = new Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
        var compact = ViewEditor("Vista compacta", draft.Compact); var expanded = ViewEditor("Vista expandida", draft.ExpandedWidgets);
        compact.Margin = new Thickness(0, 0, 10, 0); expanded.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(expanded, 1); grid.Children.Add(compact); grid.Children.Add(expanded); root.Children.Add(grid);
        pane.Content = root;
    }
    private static WidgetInstance LightWidget(string id) => new() { Type = WidgetCatalog.Light, Settings = new() { [HomeAssistantWidgetSettings.EntityId] = id } };
    private string WidgetLabel(WidgetInstance widget)
    {
        var label = WidgetCatalog.Find(widget.Type)?.Name ?? "No compatible: " + widget.Type;
        if (widget.Type == WidgetCatalog.Light && HomeAssistantWidgetSettings.GetLightId(widget) is { } id) label += " · " + (host.HomeAssistant.State.Lights.GetValueOrDefault(id)?.Name ?? id);
        if (widget.Type == WidgetCatalog.LightCount) label += " · " + HomeAssistantWidgetSettings.GetLightIds(widget).Count + " seleccionadas";
        return label + (widget.Alias.Length == 0 ? "" : " · " + widget.Alias);
    }
    private FrameworkElement ViewEditor(string title, List<WidgetInstance> widgets)
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 6) });
        var list = new ListBox { Height = 150 }; AutomationProperties.SetName(list, title + ": módulos y orden"); root.Children.Add(list);
        var alias = new TextBox { MaxLength = 80, IsEnabled = false }; AutomationProperties.SetName(alias, title + ": alias de módulo");
        var presentation = new ComboBox { ItemsSource = new[] { "Automática", "Solo icono", "Icono y valor", "Solo valor" }, IsEnabled = false };
        AutomationProperties.SetName(presentation, title + ": presentación");
        var click = new ComboBox { ItemsSource = new[] { "Solo información (predeterminado)", "Alternar encendido / apagado" } };
        AutomationProperties.SetName(click, title + ": clic izquierdo de luz");
        var entity = BarWindow.Button("Elegir / cambiar luces…", title + ": cambiar entidades", () =>
        {
            if (Selected() is not { } widget) return;
            var isLight = widget.Type == WidgetCatalog.Light;
            var ids = isLight ? new[] { HomeAssistantWidgetSettings.GetLightId(widget) }.OfType<string>() : HomeAssistantWidgetSettings.GetLightIds(widget);
            var picker = new LightPickerWindow(host, ids, isLight) { Owner = this };
            if (picker.ShowDialog() != true) return;
            if (isLight) widget.Settings[HomeAssistantWidgetSettings.EntityId] = picker.SelectedIds[0];
            else HomeAssistantWidgetSettings.SetLightIds(widget, picker.SelectedIds);
            Reload(list.SelectedIndex);
        });
        var settingAlias = false;
        void Reload(int selected)
        {
            list.Items.Clear();
            foreach (var widget in widgets) list.Items.Add(new ListBoxItem { Tag = widget, Content = WidgetLabel(widget) });
            list.SelectedIndex = Math.Clamp(selected, -1, list.Items.Count - 1);
        }
        WidgetInstance? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as WidgetInstance;
        list.SelectionChanged += (_, _) =>
        {
            settingAlias = true; var widget = Selected(); alias.IsEnabled = presentation.IsEnabled = widget != null; alias.Text = widget?.Alias ?? "";
            presentation.SelectedIndex = widget == null ? 0 : (int)widget.Presentation;
            click.Visibility = widget?.Type == WidgetCatalog.Light ? Visibility.Visible : Visibility.Collapsed;
            click.SelectedIndex = widget != null && HomeAssistantWidgetSettings.CanToggleOnClick(widget) ? 1 : 0;
            entity.Visibility = widget?.Type is WidgetCatalog.Light or WidgetCatalog.LightCount ? Visibility.Visible : Visibility.Collapsed;
            settingAlias = false;
        };
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        void Move(int delta)
        {
            var index = list.SelectedIndex; var next = index + delta;
            if (index < 0 || next < 0 || next >= widgets.Count) return;
            (widgets[index], widgets[next]) = (widgets[next], widgets[index]); Reload(next);
        }
        actions.Children.Add(BarWindow.Button("↑", title + ": subir módulo", () => Move(-1)));
        actions.Children.Add(BarWindow.Button("↓", title + ": bajar módulo", () => Move(1)));
        actions.Children.Add(BarWindow.Button("Quitar", title + ": quitar módulo", () => { var index = list.SelectedIndex; if (index >= 0) { widgets.RemoveAt(index); Reload(Math.Min(index, widgets.Count - 1)); } })); root.Children.Add(actions);
        var catalog = new ComboBox { ItemsSource = WidgetCatalog.All, DisplayMemberPath = "Name", SelectedIndex = 0 };
        AutomationProperties.SetName(catalog, title + ": catálogo"); root.Children.Add(catalog);
        root.Children.Add(BarWindow.Button("Añadir módulo", title + ": añadir módulo", () =>
        {
            if (widgets.Count >= 20 || catalog.SelectedItem is not WidgetDefinition definition) return;
            var widget = new WidgetInstance { Type = definition.Type };
            if (definition.Type is WidgetCatalog.Light or WidgetCatalog.LightCount)
            {
                var picker = new LightPickerWindow(host, single: definition.Type == WidgetCatalog.Light) { Owner = this };
                if (picker.ShowDialog() != true) return;
                if (definition.Type == WidgetCatalog.Light) widget.Settings[HomeAssistantWidgetSettings.EntityId] = picker.SelectedIds[0];
                else HomeAssistantWidgetSettings.SetLightIds(widget, picker.SelectedIds);
            }
            widgets.Add(widget); Reload(widgets.Count - 1);
        }));
        root.Children.Add(new TextBlock { Text = "Alias del módulo seleccionado", Margin = new Thickness(0, 8, 0, 0) }); root.Children.Add(alias);
        alias.TextChanged += (_, _) =>
        {
            if (settingAlias || Selected() is not { } widget || list.SelectedItem is not ListBoxItem item) return;
            widget.Alias = alias.Text;
            item.Content = WidgetLabel(widget);
        };
        root.Children.Add(new TextBlock { Text = "Presentación compacta", Margin = new Thickness(0, 6, 0, 0) }); root.Children.Add(presentation);
        presentation.SelectionChanged += (_, _) => { if (!settingAlias && Selected() is { } widget && presentation.SelectedIndex >= 0) widget.Presentation = (WidgetPresentation)presentation.SelectedIndex; };
        root.Children.Add(entity); root.Children.Add(click);
        click.SelectionChanged += (_, _) => { if (!settingAlias && Selected() is { Type: WidgetCatalog.Light } widget) widget.Settings[HomeAssistantWidgetSettings.ClickAction] = click.SelectedIndex == 1 ? "toggle" : "information"; };
        Reload(widgets.Count > 0 ? 0 : -1); return root;
    }
}
