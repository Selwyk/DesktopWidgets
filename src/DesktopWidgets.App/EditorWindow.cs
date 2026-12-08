using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class EditorWindow : Window
{
    private readonly AppHost host;
    private readonly Dictionary<Guid, BarConfiguration> drafts = [];
    private readonly List<Action> notificationIndicators = [];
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
        Content = root;
        host.NotificationSettingsChanged += UpdateNotificationIndicators;
        Closed += (_, _) => { host.NotificationSettingsChanged -= UpdateNotificationIndicators; notificationIndicators.Clear(); };
        Select(null);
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
        if (drafts.Values.SelectMany(bar => bar.Compact.Concat(bar.ExpandedWidgets)).Any(widget => widget.Type == WidgetCatalog.HomeEntity
            && new[] { EntityPresentation.ActiveColorSetting, EntityPresentation.InactiveColorSetting, DevicePresentation.StandbyColorSetting }
                .Any(key => widget.Settings.TryGetValue(key, out var color) && !EntityPresentation.IsColor(color))))
        {
            status.Text = "Introduce los colores de los sensores con formato #RRGGBB o deja el campo vacío.";
            return;
        }
        foreach (var draft in drafts.Values.Where(d => host.Manager.Configuration.Bars.Any(b => b.Id == d.Id))) host.Manager.Update(draft.Clone());
        status.Text = host.SaveNow() ? "Configuración guardada." : host.Status;
        Select((selection.SelectedItem as BarConfiguration)?.Id);
    }
    private void BuildPane(BarConfiguration draft)
    {
        notificationIndicators.Clear();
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
        ha.Children.Add(new TextBlock { Text = "Home Assistant", FontWeight = FontWeights.SemiBold });
        var haActions = new WrapPanel();
        haActions.Children.Add(BarWindow.Button("Conexión…", "Configurar Home Assistant", host.ShowHomeAssistantSetup));
        haActions.Children.Add(BarWindow.Button("Avisos de entidades…", "Configurar avisos de entidades", () =>
        {
            host.ShowNotificationRules(this, EffectiveBars(), draft.Id);
        }));
        var target = new ComboBox { ItemsSource = new[] { "Ambas vistas", "Compacta", "Expandida" }, SelectedIndex = 0, MinWidth = 125, Margin = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetName(target, "Vistas para añadir entidades"); haActions.Children.Add(target);
        haActions.Children.Add(BarWindow.Button("Elegir entidades…", "Añadir indicadores de Home Assistant", () =>
        {
            var lists = target.SelectedIndex switch { 1 => new[] { draft.Compact }, 2 => new[] { draft.ExpandedWidgets }, _ => new[] { draft.Compact, draft.ExpandedWidgets } };
            var original = lists.SelectMany(list => list).Select(HomeAssistantWidgetSettings.GetIndicatorId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var picker = new EntityPickerWindow(host, original) { Owner = this };
            if (picker.ShowDialog() != true) return;
            var updated = lists.Select(list => EntitySelection.Apply(list, original, picker.SelectedIds)).ToArray();
            if (updated.Any(list => list.Count > 20)) { status.Text = "Máximo 20 módulos por vista. Selecciona menos entidades."; return; }
            for (var i = 0; i < lists.Length; i++) { lists[i].Clear(); lists[i].AddRange(updated[i]); }
            BuildPane(draft);
        }));
        haActions.Children.Add(BarWindow.Button("Monitorización → Proxmox…", "Añadir monitorización Proxmox", () =>
        {
            var lists = target.SelectedIndex switch { 1 => new[] { draft.Compact }, 2 => new[] { draft.ExpandedWidgets }, _ => new[] { draft.Compact, draft.ExpandedWidgets } };
            if (lists.Any(list => list.Count >= 20)) { status.Text = "Máximo 20 módulos por vista."; return; }
            var widget = new WidgetInstance { Type = WidgetCatalog.Proxmox };
            if (new ProxmoxWindow(host, widget) { Owner = this }.ShowDialog() != true) return;
            foreach (var list in lists)
                if (!list.Any(other => other.Type == WidgetCatalog.Proxmox && HomeAssistantWidgetSettings.GetIndicatorId(other) == HomeAssistantWidgetSettings.GetIndicatorId(widget)))
                    list.Add(new() { Type = widget.Type, Alias = widget.Alias, Presentation = widget.Presentation, Settings = new(widget.Settings) });
            BuildPane(draft);
        }));
        ha.Children.Add(haActions); root.Children.Add(ha);
        var grid = new Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
        var compact = ViewEditor("Vista compacta", draft.Compact, draft.Id, compactView: true); var expanded = ViewEditor("Vista expandida", draft.ExpandedWidgets, draft.Id, compactView: false);
        compact.Margin = new Thickness(0, 0, 10, 0); expanded.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(expanded, 1); grid.Children.Add(compact); grid.Children.Add(expanded); root.Children.Add(grid);
        pane.Content = root;
    }
    private string WidgetLabel(WidgetInstance widget)
    {
        var label = WidgetCatalog.Find(widget.Type)?.Name ?? "No compatible: " + widget.Type;
        if (HomeAssistantWidgetSettings.GetIndicatorId(widget) is { } id) label += " · " + HomeEntityCatalog.Name(host.HomeAssistant.State, id);
        if (widget.Type == WidgetCatalog.LightCount) label += " · " + HomeAssistantWidgetSettings.GetLightIds(widget).Count + " seleccionadas";
        return label + (widget.Alias.Length == 0 ? "" : " · " + widget.Alias);
    }
    private IReadOnlyList<BarConfiguration> EffectiveBars() => host.Manager.Configuration.Bars.Select(bar => drafts.GetValueOrDefault(bar.Id) ?? bar).ToArray();
    private void UpdateNotificationIndicators() { foreach (var update in notificationIndicators) update(); }
    private FrameworkElement ViewEditor(string title, List<WidgetInstance> widgets, Guid barId, bool compactView)
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 6) });
        var list = new ListBox { Height = 150 }; AutomationProperties.SetName(list, title + ": módulos y orden"); root.Children.Add(list);
        var labels = new Dictionary<Guid, TextBlock>();
        var alertRefreshers = new Dictionary<Guid, Action>();
        notificationIndicators.Add(() => { foreach (var update in alertRefreshers.Values) update(); });
        var alias = new TextBox { MaxLength = 80, IsEnabled = false }; AutomationProperties.SetName(alias, title + ": alias de módulo");
        var presentation = new ComboBox { ItemsSource = new[] { "Automática", "Solo icono", "Icono y valor", "Solo valor" }, IsEnabled = false };
        AutomationProperties.SetName(presentation, title + ": presentación");
        var click = new ComboBox { ItemsSource = new[] { "Solo información (predeterminado)", "Alternar encendido / apagado" } };
        AutomationProperties.SetName(click, title + ": clic izquierdo de luz");
        var entity = BarWindow.Button("Elegir / cambiar entidades…", title + ": cambiar entidades", () =>
        {
            if (Selected() is not { } widget) return;
            var previous = new Dictionary<string, string>(widget.Settings);
            if (PickEntities(widget))
            {
                if (Duplicate(widget)) { widget.Settings = previous; status.Text = "Esta entidad ya está en la vista."; }
                else Reload(list.SelectedIndex);
            }
        });
        var configure = BarWindow.Button("Configurar dispositivo…", title + ": configurar dispositivo", () =>
        {
            if (Selected() is { } widget && HomeAssistantWidgetSettings.GetIndicatorId(widget) is { } id)
            {
                if (widget.Type == WidgetCatalog.Proxmox || host.Manager.Configuration.HomeDevices.Any(p => p.EntityId == id && HomeDeviceProfile.IsSystem(p.Kind)))
                {
                    if (new ProxmoxWindow(host, widget) { Owner = this }.ShowDialog() == true) Reload(list.SelectedIndex);
                }
                else new HomeDeviceWindow(host, id) { Owner = this }.ShowDialog();
            }
        });
        var settingAlias = false;
        var colors = new StackPanel();
        var activeColor = ColorEditor("Color activa / abierta", EntityPresentation.ActiveColorSetting, out var activeLabel);
        var inactiveColor = ColorEditor("Color inactiva / cerrada", EntityPresentation.InactiveColorSetting, out var inactiveLabel);
        var standbyColor = ColorEditor("Color en espera", DevicePresentation.StandbyColorSetting, out var standbyLabel);
        var showTime = new CheckBox { Content = "Mostrar tiempo en la vista compacta" };
        AutomationProperties.SetName(showTime, title + ": mostrar tiempo");
        showTime.Click += (_, _) =>
        {
            if (Selected() is not { } widget) return;
            if (showTime.IsChecked == true) widget.Settings[DevicePresentation.ShowTimeSetting] = "true";
            else widget.Settings.Remove(DevicePresentation.ShowTimeSetting);
        };
        TextBox ColorEditor(string label, string key, out TextBlock caption)
        {
            var box = new TextBox { MaxLength = 7 };
            AutomationProperties.SetName(box, title + ": " + label);
            caption = new TextBlock { Text = label + " (#RRGGBB)" };
            colors.Children.Add(caption);
            colors.Children.Add(box);
            box.TextChanged += (_, _) =>
            {
                if (settingAlias || Selected() is not { } widget) return;
                if (box.Text.Length == 0) widget.Settings.Remove(key);
                else widget.Settings[key] = box.Text;
            };
            return box;
        }
        void Reload(int selected)
        {
            list.Items.Clear(); labels.Clear(); alertRefreshers.Clear();
            foreach (var widget in widgets)
            {
                var row = new DockPanel { LastChildFill = true };
                var ids = NotificationNavigation.EntityIds(widget);
                if (ids.Count > 0 || WidgetCatalog.IsHomeAssistant(widget.Type))
                {
                    var icon = new TextBlock { Text = "🔔", FontSize = 13 };
                    var button = BarWindow.Button(icon, title + ": avisos " + widget.Id, () => host.ShowNotificationRules(this, EffectiveBars(), barId, ids));
                    button.IsEnabled = ids.Count > 0; ToolTipService.SetShowOnDisabled(button, true);
                    button.Background = button.BorderBrush = Brushes.Transparent; button.Padding = new Thickness(3, 1, 3, 1);
                    button.MinHeight = 22; button.Margin = new Thickness(4, 0, 0, 0);
                    DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
                    void Update()
                    {
                        var config = host.Manager.Configuration;
                        var summary = NotificationNavigation.Summary(config.NotificationRules, ids, config.NotificationsEnabled);
                        icon.Opacity = summary.Total == 0 ? 0.35 : summary.Active == 0 ? 0.6 : 1;
                        icon.Foreground = summary.Active > 0 ? new SolidColorBrush(Color.FromRgb(100, 159, 198)) : Brushes.SlateGray;
                        button.ToolTip = ids.Count == 0 ? "Este módulo no representa una entidad Home Assistant."
                            : "Avisos · " + summary.Label + (ids.Count > 1 ? "\nLuces del contador: " + ids.Count : "\n" + ids[0]);
                        AutomationProperties.SetItemStatus(button, summary.Label);
                    }
                    alertRefreshers[widget.Id] = Update; Update();
                }
                var label = new TextBlock { Text = WidgetLabel(widget), TextWrapping = TextWrapping.Wrap, ToolTip = WidgetLabel(widget) };
                labels[widget.Id] = label; row.Children.Add(label);
                list.Items.Add(new ListBoxItem { Tag = widget, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            }
            list.SelectedIndex = Math.Clamp(selected, -1, list.Items.Count - 1);
        }
        WidgetInstance? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as WidgetInstance;
        bool Duplicate(WidgetInstance widget) => HomeAssistantWidgetSettings.GetIndicatorId(widget) is { } id
            && widgets.Any(other => other.Id != widget.Id && HomeAssistantWidgetSettings.GetIndicatorId(other) == id);
        list.SelectionChanged += (_, _) =>
        {
            settingAlias = true; var widget = Selected(); alias.IsEnabled = presentation.IsEnabled = widget != null; alias.Text = widget?.Alias ?? "";
            presentation.SelectedIndex = widget == null ? 0 : (int)widget.Presentation;
            click.Visibility = widget?.Type == WidgetCatalog.Light ? Visibility.Visible : Visibility.Collapsed;
            click.SelectedIndex = widget != null && HomeAssistantWidgetSettings.CanToggleOnClick(widget) ? 1 : 0;
            entity.Visibility = widget?.Type is WidgetCatalog.Light or WidgetCatalog.LightCount or WidgetCatalog.HomeEntity ? Visibility.Visible : Visibility.Collapsed;
            var domain = widget == null ? null : HomeEntityCatalog.Domain(HomeAssistantWidgetSettings.GetIndicatorId(widget));
            var tv = domain == EntityDomain.MediaPlayer;
            configure.Visibility = widget?.Type == WidgetCatalog.Proxmox || tv || domain == EntityDomain.Sensor ? Visibility.Visible : Visibility.Collapsed;
            showTime.Visibility = compactView && (tv || domain == EntityDomain.Sensor) ? Visibility.Visible : Visibility.Collapsed;
            showTime.IsChecked = widget?.Settings.GetValueOrDefault(DevicePresentation.ShowTimeSetting) == "true";
            colors.Visibility = tv || domain == EntityDomain.BinarySensor ? Visibility.Visible : Visibility.Collapsed;
            standbyColor.Visibility = standbyLabel.Visibility = tv ? Visibility.Visible : Visibility.Collapsed;
            activeLabel.Text = (tv ? "Color encendido" : "Color activa / abierta") + " (#RRGGBB)";
            inactiveLabel.Text = (tv ? "Color apagado" : "Color inactiva / cerrada") + " (#RRGGBB)";
            activeColor.Text = widget?.Settings.GetValueOrDefault(EntityPresentation.ActiveColorSetting) ?? (tv ? DevicePresentation.TvOnColor : EntityPresentation.ActiveColor);
            inactiveColor.Text = widget?.Settings.GetValueOrDefault(EntityPresentation.InactiveColorSetting) ?? (tv ? DevicePresentation.TvOffColor : EntityPresentation.InactiveColor);
            standbyColor.Text = widget?.Settings.GetValueOrDefault(DevicePresentation.StandbyColorSetting) ?? DevicePresentation.TvStandbyColor;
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
            if (definition.Type == WidgetCatalog.Proxmox && new ProxmoxWindow(host, widget) { Owner = this }.ShowDialog() != true) return;
            if (definition.Type is WidgetCatalog.Light or WidgetCatalog.LightCount or WidgetCatalog.HomeEntity && !PickEntities(widget)) return;
            if (Duplicate(widget)) { status.Text = "Esta entidad ya está en la vista."; return; }
            widgets.Add(widget); Reload(widgets.Count - 1);
        }));
        root.Children.Add(new TextBlock { Text = "Alias del módulo seleccionado", Margin = new Thickness(0, 8, 0, 0) }); root.Children.Add(alias);
        alias.TextChanged += (_, _) =>
        {
            if (settingAlias || Selected() is not { } widget || list.SelectedItem is not ListBoxItem item) return;
            widget.Alias = alias.Text;
            labels[widget.Id].Text = WidgetLabel(widget); labels[widget.Id].ToolTip = WidgetLabel(widget);
        };
        root.Children.Add(new TextBlock { Text = "Presentación compacta", Margin = new Thickness(0, 6, 0, 0) }); root.Children.Add(presentation);
        presentation.SelectionChanged += (_, _) => { if (!settingAlias && Selected() is { } widget && presentation.SelectedIndex >= 0) widget.Presentation = (WidgetPresentation)presentation.SelectedIndex; };
        root.Children.Add(entity); root.Children.Add(configure); root.Children.Add(click); root.Children.Add(showTime); root.Children.Add(colors);
        click.SelectionChanged += (_, _) => { if (!settingAlias && Selected() is { Type: WidgetCatalog.Light } widget) widget.Settings[HomeAssistantWidgetSettings.ClickAction] = click.SelectedIndex == 1 ? "toggle" : "information"; };
        Reload(widgets.Count > 0 ? 0 : -1); return root;
    }

    private bool PickEntities(WidgetInstance widget)
    {
        var single = widget.Type != WidgetCatalog.LightCount;
        var ids = single ? new[] { HomeAssistantWidgetSettings.GetIndicatorId(widget) }.OfType<string>() : HomeAssistantWidgetSettings.GetLightIds(widget);
        EntityDomain[] domains = widget.Type == WidgetCatalog.HomeEntity
            ? Enum.GetValues<EntityDomain>().Where(domain => domain != EntityDomain.Light).ToArray() : [EntityDomain.Light];
        var picker = new EntityPickerWindow(host, ids, single, domains) { Owner = this };
        if (picker.ShowDialog() != true) return false;
        if (single) widget.Settings[HomeAssistantWidgetSettings.EntityId] = picker.SelectedIds[0];
        else HomeAssistantWidgetSettings.SetLightIds(widget, picker.SelectedIds);
        return true;
    }
}
