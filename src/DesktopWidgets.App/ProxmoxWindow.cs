using System.Globalization;
using System.Windows.Automation;
using System.Windows.Data;

namespace DesktopWidgets.App;

// Edits the existing global composite profile; indicators remain independent per view.
public sealed class ProxmoxWindow : Window
{
    private readonly AppHost host;
    private readonly WidgetInstance widget;
    private readonly string? originalId;
    private readonly ComboBox device = new() { DisplayMemberPath = "Label" }, stateEntity = new() { DisplayMemberPath = "Label" };
    private readonly ComboBox kind = new() { ItemsSource = new[] { "Nodo Proxmox", "Máquina virtual QEMU", "Contenedor LXC" }, SelectedIndex = 0 };
    private readonly ComboBox expected = new() { ItemsSource = new[] { "Sin expectativa / solo informar", "Debe estar encendida", "Debe estar apagada" }, SelectedIndex = 0 };
    private readonly ComboBox compactMetric = new() { ItemsSource = new[] { "Sin métrica compacta", "CPU", "Memoria" }, SelectedIndex = 0 };
    private readonly TextBox delay = new() { Text = "30", MaxLength = 4 }, alias = new() { MaxLength = 80 };
    private readonly TextBox onColor = new(), offColor = new();
    private readonly CheckBox counter = new() { Content = "Mostrar contador de sistemas seleccionados" };
    private readonly StackPanel metrics = new(), membersPanel = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private Dictionary<DeviceRole, string> links = [];
    private readonly HashSet<DeviceRole> fractions = [];
    private readonly HashSet<string> members = new(StringComparer.Ordinal);
    private readonly List<MemberChoice> memberRows = [];
    private HomeDeviceKind Kind => (HomeDeviceKind)((int)HomeDeviceKind.ProxmoxNode + kind.SelectedIndex);
    public ProxmoxWindow(AppHost host, WidgetInstance widget)
    {
        this.host = host; this.widget = widget; originalId = HomeAssistantWidgetSettings.GetIndicatorId(widget);
        Title = "Desktop Widgets · Monitorización Proxmox"; Width = 620; Height = 760; MinWidth = 440; MinHeight = 440;
        Style = (Style)Application.Current.FindResource(typeof(Window)); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => { if (Owner?.Opacity == 0) { Opacity = 0; ShowActivated = false; ShowInTaskbar = false; } };
        var root = new DockPanel { Margin = new Thickness(16) }; var footer = new StackPanel(); var actions = new WrapPanel();
        actions.Children.Add(BarWindow.Button("Usar monitorización", "Guardar monitorización Proxmox", Save));
        actions.Children.Add(BarWindow.Button("Cancelar", "Cancelar monitorización Proxmox", () => DialogResult = false));
        footer.Children.Add(actions); footer.Children.Add(status); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = "Solo lectura mediante Home Assistant. Los vínculos y las expectativas son globales; la presentación pertenece a este indicador.", TextWrapping = TextWrapping.Wrap });
        Field(body, "Dispositivo detectado (opcional)", device); Field(body, "Tipo de sistema", kind); Field(body, "Entidad de estado", stateEntity);
        body.Children.Add(BarWindow.Button("Elegir estado manualmente…", "Elegir estado Proxmox", () =>
        {
            var picker = new EntityPickerWindow(host, SelectedId() is { } id ? [id] : [], single: true, domains: [EntityDomain.BinarySensor, EntityDomain.Sensor]) { Owner = this };
            if (picker.ShowDialog() != true) return;
            SetStates([picker.SelectedIds[0]]);
        }));
        Field(body, "Estado esperado", expected); Field(body, "Confirmación de incidencia (1–3600 segundos)", delay);
        body.Children.Add(new TextBlock { Text = "No se crean avisos automáticamente. Tras guardar, usa la campana y elige una condición confirmada. Cambiar expectativas no cambia las máquinas.", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(metrics); body.Children.Add(membersPanel);
        Field(body, "Texto corto / alias del indicador", alias); Field(body, "Métrica adicional compacta", compactMetric);
        body.Children.Add(counter); Field(body, "Color de ejecución / disponible (#RRGGBB)", onColor); Field(body, "Color de parada esperada (#RRGGBB)", offColor);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Content = root;
        AutomationProperties.SetName(device, "Dispositivo Proxmox"); AutomationProperties.SetName(stateEntity, "Estado Proxmox");
        AutomationProperties.SetName(kind, "Tipo de sistema Proxmox"); AutomationProperties.SetName(expected, "Estado esperado Proxmox");
        AutomationProperties.SetName(delay, "Confirmación Proxmox segundos"); AutomationProperties.SetName(alias, "Texto compacto Proxmox");
        AutomationProperties.SetName(compactMetric, "Métrica compacta Proxmox"); AutomationProperties.SetName(counter, "Contador Proxmox seleccionado");
        device.ItemsSource = ProxmoxSystems.Discover(host.HomeAssistant.State.Registry);
        device.IsEnabled = originalId == null;
        stateEntity.IsEnabled = originalId == null;
        device.SelectionChanged += (_, _) =>
        {
            if (device.SelectedItem is not ProxmoxCandidate candidate) return;
            StoreMembers(); members.Clear(); memberRows.Clear();
            if (candidate.Kind is { } detected) kind.SelectedIndex = (int)detected - (int)HomeDeviceKind.ProxmoxNode;
            links.Clear(); fractions.Clear();
            expected.SelectedIndex = 0; delay.Text = "30";
            foreach (var role in HomeDeviceProfile.Roles(EntityDomain.Sensor, Kind))
            {
                var candidates = ProxmoxSystems.MetricCandidates(candidate, role);
                if (candidates.Count == 1) links[role] = candidates[0].Id;
            }
            SetStates(ProxmoxSystems.StateCandidates(candidate, host.HomeAssistant.State).Select(e => e.Id));
            var shared = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => HomeDeviceProfile.IsSystem(p.Kind)
                && host.HomeAssistant.State.Registry.Entities.GetValueOrDefault(p.EntityId)?.DeviceId == candidate.Device.Id);
            if (shared != null)
            {
                stateEntity.SelectedItem = stateEntity.Items.Cast<EntityChoice>().FirstOrDefault(choice => choice.Id == shared.EntityId);
                links = new(shared.Links); fractions.UnionWith(shared.FractionMetrics); members.UnionWith(shared.Members);
                expected.SelectedIndex = (int)shared.ExpectedState; delay.Text = shared.ConfirmationSeconds.ToString(CultureInfo.InvariantCulture);
            }
            BuildMetrics(); BuildMembers();
        };
        kind.SelectionChanged += (_, _) => { StoreMembers(); BuildMembers(); };
        alias.Text = widget.Alias; counter.IsChecked = widget.Settings.GetValueOrDefault("system_counter") != "false";
        compactMetric.SelectedIndex = widget.Settings.GetValueOrDefault("system_compact_metric") switch { "Cpu" => 1, "Memory" => 2, _ => 0 };
        onColor.Text = widget.Settings.GetValueOrDefault(EntityPresentation.ActiveColorSetting) ?? "#84BAA0";
        offColor.Text = widget.Settings.GetValueOrDefault(EntityPresentation.InactiveColorSetting) ?? "#94A3B8";
        if (originalId != null)
        {
            var existing = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => p.EntityId == originalId);
            if (existing != null && HomeDeviceProfile.IsSystem(existing.Kind))
            {
                kind.SelectedIndex = (int)existing.Kind - (int)HomeDeviceKind.ProxmoxNode;
                links = new(existing.Links); fractions.UnionWith(existing.FractionMetrics); members.UnionWith(existing.Members);
                expected.SelectedIndex = (int)existing.ExpectedState; delay.Text = existing.ConfirmationSeconds.ToString(CultureInfo.InvariantCulture);
            }
            SetStates([originalId]);
        }
        BuildMetrics(); BuildMembers();
    }
    private static void Field(Panel panel, string label, UIElement control) { panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 7, 0, 2) }); panel.Children.Add(control); }
    private string? SelectedId() => (stateEntity.SelectedItem as EntityChoice)?.Id;
    private void SetStates(IEnumerable<string> ids)
    {
        var choices = ids.Distinct(StringComparer.Ordinal).Select(id => new EntityChoice(id, HomeEntityCatalog.Name(host.HomeAssistant.State, id), HomeEntityCatalog.Domain(id)!.Value)).ToArray();
        stateEntity.ItemsSource = choices; stateEntity.SelectedIndex = choices.Length == 1 ? 0 : -1;
        status.Text = choices.Length > 1 ? "Hay varios candidatos de estado: selecciona el correcto." : choices.Length == 0 ? "No hay estado inequívoco. Elige una entidad manualmente." : "";
    }
    private void BuildMetrics()
    {
        metrics.Children.Clear();
        foreach (var role in HomeDeviceProfile.Roles(EntityDomain.Sensor, HomeDeviceKind.ProxmoxNode))
        {
            var id = links.GetValueOrDefault(role);
            var line = new StackPanel(); var commands = new WrapPanel();
            line.Children.Add(new TextBlock { Text = ProxmoxSystems.RoleLabel(role) + ": " + (id == null ? "Sin vínculo" : HomeEntityCatalog.Name(host.HomeAssistant.State, id) + " · " + id), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            var candidate = device.SelectedItem as ProxmoxCandidate;
            if (candidate == null && originalId != null) candidate = ProxmoxSystems.Discover(host.HomeAssistant.State.Registry).FirstOrDefault(c => c.Entities.Any(e => e.Id == originalId));
            var suggestions = candidate == null ? [] : ProxmoxSystems.MetricCandidates(candidate, role)
                .Select(entity => new EntityChoice(entity.Id, HomeEntityCatalog.Name(host.HomeAssistant.State, entity.Id), HomeEntityCatalog.Domain(entity.Id)!.Value)).ToArray();
            if (suggestions.Length > 1)
            {
                var options = new ComboBox { ItemsSource = suggestions, DisplayMemberPath = "Label", SelectedItem = suggestions.FirstOrDefault(choice => choice.Id == id) };
                AutomationProperties.SetName(options, "Candidatos métrica Proxmox " + role);
                options.SelectionChanged += (_, _) => { if (options.SelectedItem is EntityChoice choice) { links[role] = choice.Id; BuildMetrics(); } };
                line.Children.Add(options);
            }
            commands.Children.Add(BarWindow.Button("Elegir…", "Elegir métrica Proxmox " + role, () =>
            {
                var picker = new EntityPickerWindow(host, id == null ? [] : [id], single: true, domains: HomeDeviceProfile.LinkDomains(role)) { Owner = this };
                if (picker.ShowDialog() != true) return;
                if (picker.SelectedIds[0] == SelectedId() || links.Any(pair => pair.Key != role && pair.Value == picker.SelectedIds[0])) { status.Text = "Cada vínculo debe ser distinto del estado y de las demás métricas."; return; }
                links[role] = picker.SelectedIds[0]; BuildMetrics();
            }));
            if (id != null) commands.Children.Add(BarWindow.Button("Quitar", "Quitar métrica Proxmox " + role, () => { links.Remove(role); fractions.Remove(role); BuildMetrics(); }));
            line.Children.Add(commands);
            if (role is DeviceRole.Cpu or DeviceRole.Memory or DeviceRole.Disk)
            {
                var fraction = new CheckBox { Content = "La fuente expresa una fracción 0–1 (confirmación manual)", IsChecked = fractions.Contains(role) };
                AutomationProperties.SetName(fraction, "Fracción Proxmox " + role);
                fraction.Click += (_, _) => { if (fraction.IsChecked == true) fractions.Add(role); else fractions.Remove(role); }; line.Children.Add(fraction);
            }
            metrics.Children.Add(line);
        }
    }
    private void StoreMembers()
    {
        foreach (var row in memberRows)
        {
            foreach (var source in row.Sources) members.Remove(source.Id);
            if (row.Selected && row.Id.Length > 0) members.Add(row.Id);
        }
    }
    private void BuildMembers()
    {
        membersPanel.Children.Clear(); memberRows.Clear();
        counter.Visibility = Kind == HomeDeviceKind.ProxmoxNode ? Visibility.Visible : Visibility.Collapsed;
        if (Kind != HomeDeviceKind.ProxmoxNode) return;
        var parent = (device.SelectedItem as ProxmoxCandidate)?.Device.Id ?? (originalId == null ? null : host.HomeAssistant.State.Registry.Entities.GetValueOrDefault(originalId)?.DeviceId);
        foreach (var candidate in ProxmoxSystems.Discover(host.HomeAssistant.State.Registry).Where(c => c.Device.ParentId == parent && parent != null && c.Kind is HomeDeviceKind.ProxmoxVm or HomeDeviceKind.ProxmoxLxc))
        {
            var states = ProxmoxSystems.StateCandidates(candidate, host.HomeAssistant.State);
            if (states.Count > 0) memberRows.Add(new(states.Select(entity => new EntityChoice(entity.Id, HomeEntityCatalog.Name(host.HomeAssistant.State, entity.Id), HomeEntityCatalog.Domain(entity.Id)!.Value)).ToArray(),
                candidate.Label, members, host.Manager.Configuration.HomeDevices, candidate.Kind));
        }
        foreach (var id in members.Where(id => memberRows.All(row => row.Sources.All(source => source.Id != id))))
            memberRows.Add(new([new(id, HomeEntityCatalog.Name(host.HomeAssistant.State, id), HomeEntityCatalog.Domain(id)!.Value)], HomeEntityCatalog.Name(host.HomeAssistant.State, id), members, host.Manager.Configuration.HomeDevices, null));
        membersPanel.Children.Add(new TextBlock { Text = "Sistemas supervisados (solo los seleccionados)", FontWeight = FontWeights.SemiBold });
        var list = new ListBox { ItemsSource = memberRows, MaxHeight = 150 };
        var item = new FrameworkElementFactory(typeof(StackPanel));
        var check = new FrameworkElementFactory(typeof(CheckBox)); check.SetBinding(ContentControl.ContentProperty, new Binding("Label"));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay });
        item.AppendChild(check);
        var sourceBox = new FrameworkElementFactory(typeof(ComboBox)); sourceBox.SetValue(System.Windows.Controls.Primitives.Selector.IsSynchronizedWithCurrentItemProperty, false);
        sourceBox.SetValue(ComboBox.DisplayMemberPathProperty, "Label"); sourceBox.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Sources"));
        sourceBox.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding("SelectedSource") { Mode = BindingMode.TwoWay }); item.AppendChild(sourceBox);
        var expectation = new FrameworkElementFactory(typeof(ComboBox)); expectation.SetValue(ItemsControl.ItemsSourceProperty, new[] { "Solo informar", "Debe estar encendida", "Debe estar apagada" });
        expectation.SetValue(ToolTipProperty, "Estado esperado de este sistema");
        expectation.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, new Binding("ExpectedIndex") { Mode = BindingMode.TwoWay }); item.AppendChild(expectation);
        var confirmation = new FrameworkElementFactory(typeof(TextBox)); confirmation.SetValue(ToolTipProperty, "Confirmación de incidencia en segundos (1–3600)");
        confirmation.SetBinding(TextBox.TextProperty, new Binding("Delay") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }); item.AppendChild(confirmation);
        list.ItemTemplate = new DataTemplate { VisualTree = item }; VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        AutomationProperties.SetName(list, "Sistemas Proxmox supervisados"); membersPanel.Children.Add(list);
        membersPanel.Children.Add(BarWindow.Button("Seleccionar estados manualmente…", "Elegir sistemas Proxmox supervisados", () =>
        {
            StoreMembers(); var picker = new EntityPickerWindow(host, members, domains: [EntityDomain.BinarySensor, EntityDomain.Sensor]) { Owner = this };
            if (picker.ShowDialog() != true) return; members.Clear(); members.UnionWith(picker.SelectedIds); BuildMembers();
        }));
    }
    private void Save()
    {
        if (SelectedId() is not { } id) { status.Text = "Selecciona una entidad de estado."; return; }
        if (originalId != null && originalId != id) { status.Text = "Añade otro indicador para cambiar la entidad principal."; return; }
        var existing = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => p.EntityId == id);
        if (existing != null && !HomeDeviceProfile.IsSystem(existing.Kind)) { status.Text = "Esta entidad ya tiene otro tipo de dispositivo compuesto. Elige su estado específico."; return; }
        if (ConflictsWithExistingSource(id)) { status.Text = "Este dispositivo ya tiene una fuente global de estado. Selecciona la entidad usada por sus otros indicadores."; return; }
        if (!int.TryParse(delay.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 3600) { status.Text = "Introduce una confirmación entre 1 y 3600 segundos."; return; }
        if (!EntityPresentation.IsColor(onColor.Text) || !EntityPresentation.IsColor(offColor.Text)) { status.Text = "Usa colores #RRGGBB."; return; }
        if (links.Values.Contains(id)) { status.Text = "El estado no puede ser también una métrica."; return; }
        if (memberRows.Any(row => row.Selected && row.SelectedSource == null)) { status.Text = "Elige una fuente de estado para cada sistema seleccionado."; return; }
        if (Kind == HomeDeviceKind.ProxmoxNode && memberRows.Any(row => row.Selected && (ConflictsWithExistingSource(row.Id)
            || !int.TryParse(row.Delay, out var memberSeconds) || memberSeconds is < 1 or > 3600 || row.SystemKind == null && row.ExpectedIndex != 0)))
        { status.Text = "Revisa el estado global, tipo y confirmación de cada sistema seleccionado."; return; }
        StoreMembers();
        if (members.Where(member => host.HomeAssistant.State.Registry.Entities.GetValueOrDefault(member)?.DeviceId != null)
            .GroupBy(member => host.HomeAssistant.State.Registry.Entities[member].DeviceId).Any(group => group.Count() > 1))
        { status.Text = "Selecciona una única fuente de estado por dispositivo supervisado."; return; }
        var profile = new HomeDeviceProfile(id) { Kind = Kind, Links = new(links), ExpectedState = (ExpectedSystemState)expected.SelectedIndex,
            ConfirmationSeconds = seconds, Members = Kind == HomeDeviceKind.ProxmoxNode ? members.Where(member => member != id).ToList() : [], FractionMetrics = fractions.ToList() }.Normalize()!;
        var profiles = new List<HomeDeviceProfile> { profile };
        var candidatesByEntity = ProxmoxSystems.Discover(host.HomeAssistant.State.Registry).SelectMany(candidate => candidate.Entities.Select(entity => (entity.Id, Candidate: candidate))).ToLookup(pair => pair.Id, pair => pair.Candidate, StringComparer.Ordinal);
        foreach (var row in memberRows.Where(row => profile.Members.Contains(row.Id) && row.SystemKind != null))
        {
            var saved = host.Manager.Configuration.HomeDevices.FirstOrDefault(p => p.EntityId == row.Id);
            var candidate = candidatesByEntity[row.Id].FirstOrDefault();
            var suggested = candidate == null ? new Dictionary<DeviceRole, string>() : HomeDeviceProfile.Roles(EntityDomain.Sensor, row.SystemKind!.Value)
                .Select(role => (Role: role, Sources: ProxmoxSystems.MetricCandidates(candidate, role)))
                .Where(pair => pair.Sources.Count == 1 && pair.Sources[0].Id != row.Id).ToDictionary(pair => pair.Role, pair => pair.Sources[0].Id);
            profiles.Add((saved ?? new(row.Id) { Kind = row.SystemKind!.Value, Links = suggested }) with
                { ExpectedState = (ExpectedSystemState)row.ExpectedIndex, ConfirmationSeconds = int.Parse(row.Delay, CultureInfo.InvariantCulture) });
        }
        if (!host.SaveDeviceProfiles(profiles)) { status.Text = host.Status; return; }
        widget.Settings[HomeAssistantWidgetSettings.EntityId] = id; widget.Alias = alias.Text.Trim();
        widget.Settings["system_counter"] = (counter.IsChecked == true).ToString().ToLowerInvariant();
        widget.Settings["system_compact_metric"] = compactMetric.SelectedIndex switch { 1 => "Cpu", 2 => "Memory", _ => "" };
        widget.Settings[EntityPresentation.ActiveColorSetting] = onColor.Text; widget.Settings[EntityPresentation.InactiveColorSetting] = offColor.Text;
        DialogResult = true;
    }
    private bool ConflictsWithExistingSource(string id) => host.HomeAssistant.State.Registry.Entities.GetValueOrDefault(id)?.DeviceId is { } deviceId
        && host.Manager.Configuration.HomeDevices.Any(p => p.EntityId != id && HomeDeviceProfile.IsSystem(p.Kind)
            && host.HomeAssistant.State.Registry.Entities.GetValueOrDefault(p.EntityId)?.DeviceId == deviceId);
    public sealed class MemberChoice
    {
        public IReadOnlyList<EntityChoice> Sources { get; }
        public EntityChoice? SelectedSource { get; set; }
        public string Id => SelectedSource?.Id ?? "";
        public string Label { get; }
        public bool Selected { get; set; }
        public int ExpectedIndex { get; set; }
        public string Delay { get; set; } = "30";
        public HomeDeviceKind? SystemKind { get; }
        public MemberChoice(IReadOnlyList<EntityChoice> sources, string label, IReadOnlySet<string> selected, IReadOnlyList<HomeDeviceProfile> profiles, HomeDeviceKind? kind)
        {
            Sources = sources; Label = label; SelectedSource = sources.FirstOrDefault(source => selected.Contains(source.Id)) ?? (sources.Count == 1 ? sources[0] : null);
            Selected = sources.Any(source => selected.Contains(source.Id));
            var profile = profiles.FirstOrDefault(p => sources.Any(source => source.Id == p.EntityId) && HomeDeviceProfile.IsSystem(p.Kind));
            if (profile != null) { SelectedSource ??= sources.First(source => source.Id == profile.EntityId); ExpectedIndex = (int)profile.ExpectedState; Delay = profile.ConfirmationSeconds.ToString(CultureInfo.InvariantCulture); }
            SystemKind = kind ?? profile?.Kind;
        }
    }
}
