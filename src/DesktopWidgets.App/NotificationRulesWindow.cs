using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace DesktopWidgets.App;

public sealed class NotificationRulesWindow : Window
{
    private static readonly TriggerChoice[] TriggerOptions =
    [
        new("Cambia de estado", EntityTrigger.Transition),
        new("Entra en un estado", EntityTrigger.Enter),
        new("Sale de un estado", EntityTrigger.Leave),
        new("Ocurre un evento", EntityTrigger.Occurrence),
        new("Pierde disponibilidad", EntityTrigger.AvailabilityLost),
        new("Recupera disponibilidad", EntityTrigger.AvailabilityRestored)
    ];
    private static readonly SoundChoice[] SoundChoices =
    [
        new("Sin sonido", NotificationSound.Off), new("Notificación suave", NotificationSound.Soft),
        new("Cambio de estado", NotificationSound.StateChange), new("Aviso", NotificationSound.Notice),
        new("Alerta", NotificationSound.Alert), new("Archivo WAV o MP3", NotificationSound.Custom)
    ];

    private readonly AppHost host;
    private readonly Dictionary<string, List<NotificationRule>> drafts;
    private readonly StackPanel navigation = new();
    private readonly TextBlock contextHeading = Named(new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold }, "Entidad contextual del aviso");
    private readonly StackPanel entityFields = new();
    private Button showNavigation = null!;
    private readonly ComboBox scope = Named(new ComboBox { DisplayMemberPath = "Label" }, "Ámbito de avisos");
    private readonly TextBox search = Named(new TextBox(), "Buscar en avisos");
    private readonly CheckBox configuredOnly = Named(new CheckBox { Content = "Con avisos configurados (todas las entidades)" }, "Con avisos configurados");
    private readonly TextBlock navigationStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private IReadOnlyList<BarConfiguration>? contextBars;
    private Guid? currentBarId;
    private IReadOnlyList<string>? directIds;
    private readonly HashSet<string> extraIds = new(StringComparer.Ordinal);
    private int navigationScope;
    private string navigationQuery = "";
    private bool navigationConfigured;
    private readonly CheckBox enabled = new() { Content = "Activar avisos de Desktop Widgets" };
    private readonly CheckBox ruleEnabled = new() { Content = "Activar este aviso" };
    private readonly CheckBox blinkEnabled = new() { Content = "Parpadear" };
    private readonly ComboBox entity = Named(new ComboBox { DisplayMemberPath = "Label" }, "Entidad del aviso");
    private readonly ComboBox ruleList = Named(new ComboBox(), "Regla de la entidad");
    private readonly ComboBox trigger = Named(new ComboBox { DisplayMemberPath = "Label" }, "Condición del aviso");
    private readonly ComboBox from = Named(new ComboBox { DisplayMemberPath = "Label" }, "Estado de origen");
    private readonly ComboBox to = Named(new ComboBox { DisplayMemberPath = "Label" }, "Estado de destino");
    private readonly ComboBox eventType = Named(new ComboBox { IsEditable = true }, "Tipo de evento");
    private readonly ComboBox priority = Named(new ComboBox { ItemsSource = new[] { "Informativa", "Importante", "Crítica" } }, "Prioridad del aviso");
    private readonly StackPanel fromFields = new(), toFields = new(), eventFields = new();
    private readonly StackPanel ruleEditor = new();
    private readonly TextBlock confirmationHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };
    private readonly ComboBox sound = Named(new ComboBox { DisplayMemberPath = "Label", ItemsSource = SoundChoices }, "Sonido del aviso");
    private readonly TextBox file = Named(new TextBox { IsReadOnly = true }, "Archivo de sonido");
    private readonly Slider volume = Named(new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true }, "Volumen del aviso");
    private readonly TextBox cooldown = Named(new TextBox { MaxLength = 4 }, "Intervalo mínimo entre avisos");
    private readonly TextBox duration = Named(new TextBox { MaxLength = 5 }, "Duración del parpadeo");
    private readonly TextBox period = Named(new TextBox { MaxLength = 4 }, "Periodo del parpadeo");
    private readonly TextBox color = Named(new TextBox { MaxLength = 7 }, "Color de parpadeo");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Border sample = new() { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 3, 6, 3), Child = new TextBlock { Text = "Vista previa" } };
    private NotificationEntityChoice? selected;
    private int ruleIndex;
    private bool loading, closed;
    private int previewVersion;
    private int catalogQueued;

    public NotificationRulesWindow(AppHost host, IReadOnlyList<BarConfiguration>? bars = null, Guid? barId = null, IReadOnlyList<string>? entityIds = null)
    {
        this.host = host;
        contextBars = bars; currentBarId = barId; directIds = entityIds;
        var configuration = host.Manager.Configuration;
        drafts = configuration.NotificationRules.GroupBy(rule => rule.EntityId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        enabled.IsChecked = configuration.NotificationsEnabled;

        Title = "Desktop Widgets · Avisos de entidades";
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Width = 600; Height = 760; MinWidth = 440; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel();
        var commands = new WrapPanel();
        commands.Children.Add(BarWindow.Button("Guardar", "Guardar avisos de entidades", Save));
        commands.Children.Add(BarWindow.Button("Cerrar", "Cerrar avisos de entidades", Close));
        footer.Children.Add(commands); footer.Children.Add(status);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var body = new StackPanel();
        body.Children.Add(enabled);
        scope.ItemsSource = new ScopeChoice[] { new("En esta barra", NotificationScope.CurrentBar), new("En mis barras", NotificationScope.AllBars), new("Otras entidades", NotificationScope.OtherEntities) };
        navigationScope = barId.HasValue ? 0 : 1; scope.SelectedIndex = navigationScope;
        AddField(navigation, "Ámbito", scope);
        AddField(navigation, "Buscar por nombre o entity_id", search); navigation.Children.Add(configuredOnly);
        navigation.Children.Add(navigationStatus); body.Children.Add(navigation); body.Children.Add(contextHeading);
        AddField(entityFields, "Entidad", entity); body.Children.Add(entityFields);
        VirtualizingPanel.SetIsVirtualizing(entity, true); VirtualizingPanel.SetVirtualizationMode(entity, VirtualizationMode.Recycling);
        entity.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        entity.SetValue(ScrollViewer.CanContentScrollProperty, true);
        var entityStyle = new Style(typeof(ComboBoxItem));
        entityStyle.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding("Label"))); entity.ItemContainerStyle = entityStyle;
        var browse = BarWindow.Button("Buscar entidad…", "Buscar entidad para el aviso", () => ChooseEntity());
        navigation.Children.Add(browse);
        showNavigation = BarWindow.Button("Ver todos los avisos…", "Ver navegación de avisos", () =>
        {
            if (!StoreDraft()) return;
            directIds = null; navigation.Visibility = Visibility.Visible; contextHeading.Visibility = Visibility.Collapsed;
            showNavigation.Visibility = Visibility.Collapsed; entityFields.Visibility = Visibility.Visible;
            LoadNavigation(selected?.Id);
        });
        body.Children.Add(showNavigation);
        AddField(ruleEditor, "Reglas de la entidad", ruleList);
        var ruleCommands = new WrapPanel();
        ruleCommands.Children.Add(BarWindow.Button("Añadir regla", "Añadir regla de aviso", AddRule));
        ruleCommands.Children.Add(BarWindow.Button("Quitar regla", "Quitar regla de aviso", RemoveRule));
        ruleEditor.Children.Add(ruleCommands);
        ruleEditor.Children.Add(confirmationHint);
        ruleEditor.Children.Add(BuildForm());
        ruleEditor.Visibility = Visibility.Collapsed;
        body.Children.Add(ruleEditor);

        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        host.Notifications.BlinkChanged += UpdateSample;
        host.HomeAssistant.Changed += OnCatalogChanged;
        Closed += (_, _) =>
        {
            closed = true;
            host.Notifications.BlinkChanged -= UpdateSample;
            host.HomeAssistant.Changed -= OnCatalogChanged;
            host.Notifications.StopSoundPreview();
        };
        entity.SelectionChanged += (_, _) => OnSelectionChanged();
        ruleList.SelectionChanged += (_, _) => OnRuleChanged();
        scope.SelectionChanged += (_, _) => ChangeNavigation(); search.TextChanged += (_, _) => ChangeNavigation();
        configuredOnly.Click += (_, _) => ChangeNavigation(); enabled.Click += (_, _) => ChangeNavigation();
        navigation.Visibility = directIds is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        contextHeading.Visibility = directIds is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        showNavigation.Visibility = contextHeading.Visibility;
        entityFields.Visibility = directIds is { Count: 1 } ? Visibility.Collapsed : Visibility.Visible;
        LoadNavigation(directIds?.FirstOrDefault());
    }

    private IEnumerable<BarConfiguration> Bars => contextBars ?? host.Manager.Configuration.Bars;
    private IEnumerable<NotificationRule> DraftRules => drafts.Values.SelectMany(list => list);
    private void ChooseEntity()
    {
        if (!StoreDraft()) return;
        var picker = new EntityPickerWindow(host, selected == null ? [] : [selected.Id], single: true) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var id = picker.SelectedIds[0]; extraIds.Add(id);
        loading = true;
        try { scope.SelectedIndex = 2; configuredOnly.IsChecked = false; search.Text = ""; }
        finally { loading = false; }
        RememberNavigation(); LoadNavigation(id);
    }
    private void RememberNavigation() { navigationScope = scope.SelectedIndex; navigationQuery = search.Text; navigationConfigured = configuredOnly.IsChecked == true; }
    private void ChangeNavigation()
    {
        if (loading) return;
        if (!StoreDraft())
        {
            loading = true;
            try { scope.SelectedIndex = navigationScope; search.Text = navigationQuery; configuredOnly.IsChecked = navigationConfigured; }
            finally { loading = false; }
            return;
        }
        RememberNavigation(); LoadNavigation(selected?.Id);
    }
    private void LoadNavigation(string? preferId)
    {
        var previousId = selected?.Id; var previousRule = ruleIndex;
        loading = true;
        try
        {
            scope.IsEnabled = !navigationConfigured;
            var choices = NotificationNavigation.Choices(host.HomeAssistant.State, Bars, currentBarId,
                (scope.SelectedItem as ScopeChoice)?.Scope ?? NotificationScope.AllBars, DraftRules, enabled.IsChecked == true,
                navigationConfigured, extraIds, directIds != null ? "" : search.Text, directIds, host.Manager.Configuration.HomeDevices);
            entity.ItemsSource = choices;
            selected = choices.FirstOrDefault(choice => choice.Id == preferId) ?? choices.FirstOrDefault(choice => choice.Summary.Total > 0) ?? choices.FirstOrDefault();
            entity.SelectedItem = selected;
            ruleEditor.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
            if (selected != null) LoadRule(selected.Id == previousId ? Math.Clamp(previousRule, 0, Math.Max(0, Rules.Count - 1)) : 0);
            contextHeading.Text = selected?.Label ?? "Sin entidades compatibles";
            navigationStatus.Text = navigationConfigured ? "Todas las reglas, también de entidades sin indicadores o no encontradas."
                : scope.SelectedIndex == 2 ? "Usa Buscar entidad… para elegir cualquier entidad con el selector jerárquico."
                : scope.SelectedIndex == 0 && currentBarId == null ? "Abre los avisos desde el editor de una barra para usar este ámbito."
                : choices.Count + " entidades · " + (scope.SelectedIndex == 0 ? "Vistas compacta y expandida de esta barra." : "Todas las barras configuradas.");
            if (choices.Count == 0) navigationStatus.Text += " Sin coincidencias.";
        }
        finally { loading = false; }
    }
    public void Navigate(IReadOnlyList<BarConfiguration>? bars, Guid? barId, IReadOnlyList<string>? ids)
    {
        if (ids == null && barId == currentBarId) { contextBars = bars; if (Opacity > 0) Activate(); return; }
        if (!StoreDraft()) { if (Opacity > 0) Activate(); return; }
        contextBars = bars; currentBarId = barId; directIds = ids;
        loading = true;
        try { scope.SelectedIndex = barId.HasValue ? 0 : 1; search.Text = ""; configuredOnly.IsChecked = false; }
        finally { loading = false; }
        RememberNavigation(); navigation.Visibility = ids is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        contextHeading.Visibility = ids is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        showNavigation.Visibility = contextHeading.Visibility; entityFields.Visibility = ids is { Count: 1 } ? Visibility.Collapsed : Visibility.Visible;
        LoadNavigation(ids?.FirstOrDefault()); if (Opacity > 0) Activate();
    }
    private void OnCatalogChanged()
    {
        if (closed || Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref catalogQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref catalogQueued, 0);
            if (closed) return;
            // Refresh names/availability without storing or replacing the in-progress rule form.
            var choices = NotificationNavigation.Choices(host.HomeAssistant.State, Bars, currentBarId,
                (scope.SelectedItem as ScopeChoice)?.Scope ?? NotificationScope.AllBars, DraftRules, enabled.IsChecked == true,
                navigationConfigured, extraIds, directIds != null ? "" : search.Text, directIds, host.Manager.Configuration.HomeDevices);
            if (choices.SequenceEqual(entity.Items.OfType<NotificationEntityChoice>())) return;
            var replacement = choices.FirstOrDefault(choice => choice.Id == selected?.Id);
            if (selected != null && replacement == null) return;
            loading = true;
            try { selected = replacement; entity.ItemsSource = choices; entity.SelectedItem = selected; }
            finally { loading = false; }
            if (selected != null) contextHeading.Text = selected.Label;
        });
    }

    private StackPanel BuildForm()
    {
        var form = new StackPanel();
        form.Children.Add(ruleEnabled);
        AddField(form, "Avisar cuando", trigger);
        AddField(fromFields, "Estado de origen", from);
        AddField(toFields, "Estado de destino", to);
        AddField(eventFields, "Tipo de evento (vacío para cualquiera)", eventType);
        form.Children.Add(fromFields); form.Children.Add(toFields); form.Children.Add(eventFields);
        trigger.SelectionChanged += (_, _) => UpdateTriggerFields();
        AddField(form, "Prioridad", priority);
        AddField(form, "Intervalo mínimo entre avisos (s)", cooldown);
        AddField(form, "Sonido", sound);
        var filePanel = new StackPanel();
        filePanel.Children.Add(file);
        filePanel.Children.Add(BarWindow.Button("Seleccionar archivo…", "Seleccionar archivo WAV o MP3", ChooseSound));
        form.Children.Add(filePanel);
        var level = new TextBlock { Text = "Volumen · 0%" };
        volume.ValueChanged += (_, _) => level.Text = $"Volumen · {volume.Value:0}%";
        form.Children.Add(level); form.Children.Add(volume);
        var play = BarWindow.Button("Probar sonido", "Probar sonido del aviso", () => _ = PreviewSoundAsync());
        form.Children.Add(play);
        sound.SelectionChanged += (_, _) =>
        {
            var source = (sound.SelectedItem as SoundChoice)?.Source ?? NotificationSound.Off;
            filePanel.Visibility = source == NotificationSound.Custom ? Visibility.Visible : Visibility.Collapsed;
            volume.IsEnabled = play.IsEnabled = source != NotificationSound.Off;
        };

        form.Children.Add(blinkEnabled);
        var blinkFields = new StackPanel { IsEnabled = false };
        var timing = new UniformGrid { Columns = 2 };
        var durationField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var periodField = new StackPanel();
        AddField(durationField, "Duración (ms)", duration); AddField(periodField, "Periodo (ms por ciclo)", period);
        timing.Children.Add(durationField); timing.Children.Add(periodField);
        blinkFields.Children.Add(timing); AddField(blinkFields, "Color (#RRGGBB)", color);
        var preview = new WrapPanel();
        preview.Children.Add(BarWindow.Button("Probar parpadeo", "Probar parpadeo del aviso", PreviewBlink));
        preview.Children.Add(sample); blinkFields.Children.Add(preview);
        form.Children.Add(blinkFields);
        blinkEnabled.Checked += (_, _) => blinkFields.IsEnabled = true;
        blinkEnabled.Unchecked += (_, _) => blinkFields.IsEnabled = false;
        return form;
    }

    private void OnSelectionChanged()
    {
        if (loading) return;
        loading = true;
        try
        {
            if (!StoreDraft())
            {
                entity.SelectedItem = selected;
                return;
            }
            selected = entity.SelectedItem as NotificationEntityChoice;
            contextHeading.Text = selected?.Label ?? "Sin entidades compatibles";
            ruleEditor.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
            if (selected != null) LoadRule(0);
        }
        finally { loading = false; }
    }

    private List<NotificationRule> Rules
    {
        get
        {
            var id = selected!.Id;
            if (!drafts.TryGetValue(id, out var list)) drafts.Add(id, list = []);
            return list;
        }
    }

    private NotificationRule DefaultRule() => new()
    {
        EntityId = selected!.Id, Enabled = false,
        Trigger = IsSystemProfile ? EntityTrigger.Occurrence : selected.Domain == EntityDomain.Event ? EntityTrigger.Occurrence : EntityTrigger.Transition,
        OccurrenceType = IsSystemProfile ? ProxmoxSystems.Unavailable : null
    };
    private bool IsSystemProfile => host.Manager.Configuration.HomeDevices.Any(profile => profile.EntityId == selected?.Id && HomeDeviceProfile.IsSystem(profile.Kind));

    private void LoadRule(int index)
    {
        ruleIndex = index;
        var rule = Rules.ElementAtOrDefault(index) ?? DefaultRule();
        var observation = host.HomeAssistant.State.Entities.GetValueOrDefault(selected!.Id);
        var profile = host.Manager.Configuration.HomeDevices.FirstOrDefault(item => item.EntityId == selected.Id);
        var washer = selected.Domain == EntityDomain.Sensor && (HomeDeviceProjection.UsesWasher(profile, observation)
            || host.Notifications.ReadDevice(selected.Id)?.IsWasher == true);
        var system = profile != null && HomeDeviceProfile.IsSystem(profile.Kind);
        confirmationHint.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        confirmationHint.Text = system ? $"Las condiciones confirmadas esperan {profile!.ConfirmationSeconds} s. Las reglas anteriores de estado o disponibilidad se conservan y actúan sin esa espera." : "";
        var signals = system ? ProxmoxSystems.Signals.Where(signal => signal != ProxmoxSystems.UnexpectedStop || profile!.ExpectedState == ExpectedSystemState.Running)
                .Where(signal => signal != ProxmoxSystems.UnexpectedStart || profile!.ExpectedState == ExpectedSystemState.Stopped)
                .Where(signal => signal != ProxmoxSystems.NodeUnresponsive || profile!.Kind == HomeDeviceKind.ProxmoxNode).ToArray()
            : washer ? new[] { HomeDeviceProjection.CycleCompleted, HomeDeviceProjection.DeviceError }
            : selected.Domain == EntityDomain.MediaPlayer ? [HomeDeviceProjection.PowerOn, HomeDeviceProjection.PowerOff] : [];
        var states = (washer ? DevicePresentation.WasherStates : EntityPresentation.KnownStates(selected.Domain, observation?.Details?.DeviceClass))
            .Concat(new[] { observation?.Value, rule.From, rule.To }.OfType<string>().Where(value => value is not ("unknown" or "unavailable"))
                .Select(value => new EntityStateChoice(value, value))).DistinctBy(choice => choice.Value);
        var stateChoices = new EntityStateChoice[] { new("", "Cualquiera") }.Concat(states).ToArray();
        from.ItemsSource = to.ItemsSource = stateChoices;
        from.SelectedItem = stateChoices.FirstOrDefault(choice => choice.Value == rule.From) ?? stateChoices[0];
        to.SelectedItem = stateChoices.FirstOrDefault(choice => choice.Value == rule.To) ?? stateChoices[0];
        var isEvent = selected.Domain == EntityDomain.Event;
        var choices = TriggerOptions.Where(option => option.Trigger == rule.Trigger && (option.Trigger != EntityTrigger.Occurrence
                || !signals.Contains(rule.OccurrenceType))
            || !system && ((option.Trigger is EntityTrigger.AvailabilityLost or EntityTrigger.AvailabilityRestored)
            || (option.Trigger == EntityTrigger.Occurrence) == isEvent))
            .Concat(signals.Select(type => new TriggerChoice(DevicePresentation.SignalLabel(type), EntityTrigger.Occurrence, type))).ToArray();
        trigger.ItemsSource = choices;
        trigger.SelectedItem = choices.First(option => option.Trigger == rule.Trigger && option.Signal == (signals.Contains(rule.OccurrenceType) ? rule.OccurrenceType : null));
        UpdateTriggerFields();
        eventType.ItemsSource = (observation?.Details?.EventTypes ?? []).Concat(
            new[] { observation?.Occurrence?.Type, rule.OccurrenceType }.OfType<string>()).Distinct(StringComparer.Ordinal).ToArray();
        eventType.Text = rule.OccurrenceType ?? "";
        ruleEnabled.IsChecked = rule.Enabled;
        priority.SelectedIndex = (int)rule.Priority;
        sound.SelectedItem = SoundChoices.Single(option => option.Source == rule.Sound.Source);
        volume.Value = rule.Sound.Volume;
        file.Text = rule.Sound.FilePath ?? "";
        var blink = rule.Blink ?? new BlinkEffect();
        blinkEnabled.IsChecked = rule.Blink?.Enabled == true;
        duration.Text = blink.DurationMs.ToString(CultureInfo.InvariantCulture);
        period.Text = blink.PeriodMs.ToString(CultureInfo.InvariantCulture);
        color.Text = blink.Color;
        cooldown.Text = rule.CooldownSeconds.ToString(CultureInfo.InvariantCulture);
        UpdateRuleList();
        previewVersion++;
        status.Text = "";
        UpdateSample();
    }

    private void UpdateTriggerFields()
    {
        var value = (trigger.SelectedItem as TriggerChoice)?.Trigger;
        fromFields.Visibility = value is EntityTrigger.Transition or EntityTrigger.Leave ? Visibility.Visible : Visibility.Collapsed;
        toFields.Visibility = value is EntityTrigger.Transition or EntityTrigger.Enter ? Visibility.Visible : Visibility.Collapsed;
        eventFields.Visibility = trigger.SelectedItem is TriggerChoice { Trigger: EntityTrigger.Occurrence, Signal: null }
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRuleList()
    {
        var labels = Rules.Select((rule, index) =>
            $"{index + 1}. {TriggerOptions.First(x => x.Trigger == rule.Trigger).Label}"
            + (rule.From is { } origin ? " · " + origin : "")
            + (rule.To is { } target ? " → " + target : "")
            + (rule.OccurrenceType is { } type ? " · " + DevicePresentation.SignalLabel(type) : "")
            + (rule.Enabled ? "" : " · Desactivada"));
        ruleList.ItemsSource = (ruleIndex == Rules.Count ? labels.Append("Nueva regla") : labels).ToArray();
        ruleList.SelectedIndex = ruleIndex;
    }

    private void OnRuleChanged()
    {
        if (loading || selected == null || ruleList.SelectedIndex < 0) return;
        loading = true;
        try { if (StoreDraft()) LoadRule(ruleList.SelectedIndex); else ruleList.SelectedIndex = ruleIndex; }
        finally { loading = false; }
    }

    private void AddRule()
    {
        if (selected == null || !StoreDraft()) return;
        loading = true;
        try
        {
            LoadRule(Rules.Count);
            trigger.Focus();
        }
        finally { loading = false; }
    }

    private void RemoveRule()
    {
        if (selected == null) return;
        loading = true;
        try
        {
            if (ruleIndex < Rules.Count) Rules.RemoveAt(ruleIndex);
            LoadRule(Math.Clamp(ruleIndex, 0, Math.Max(0, Rules.Count - 1)));
        }
        finally { loading = false; }
    }

    private bool StoreDraft()
    {
        if (selected == null) return true;
        if (!ReadBlink(out var blink)) return false;
        var previous = Rules.ElementAtOrDefault(ruleIndex) ?? DefaultRule();
        if (blink == null && previous.Blink is { } previousBlink) blink = previousBlink with { Enabled = false };
        if (!ReadNumber(cooldown, 1, NotificationRule.MaxCooldownSeconds, "Intervalo", out var seconds)) return false;
        var cue = SelectedSound();
        if (ruleEnabled.IsChecked == true && cue.Source == NotificationSound.Custom && cue.FilePath == null)
        {
            status.Text = "Selecciona un archivo de sonido.";
            return false;
        }
        if (trigger.SelectedItem is not TriggerChoice choice) return false;
        var origin = fromFields.Visibility == Visibility.Visible ? SelectedValue(from) : null;
        var target = toFields.Visibility == Visibility.Visible ? SelectedValue(to) : null;
        var type = choice.Signal ?? (eventFields.Visibility == Visibility.Visible ? eventType.Text.Trim() : "");
        var active = ruleEnabled.IsChecked == true;
        if (active && (choice.Trigger == EntityTrigger.Enter && target == null || choice.Trigger == EntityTrigger.Leave && origin == null
            || choice.Trigger == EntityTrigger.Transition && origin != null && origin == target))
        {
            status.Text = "Selecciona un estado válido para la condición. Origen y destino deben ser distintos.";
            return false;
        }
        if (type.Length > 255) { status.Text = "El tipo de evento admite hasta 255 caracteres."; return false; }
        var rule = previous with
        {
            Enabled = active, Trigger = choice.Trigger, From = origin, To = target, OccurrenceType = type.Length > 0 ? type : null,
            Sound = cue, Blink = blink, CooldownSeconds = seconds, Priority = (NotificationPriority)priority.SelectedIndex
        };
        if ((ruleIndex < Rules.Count || rule != DefaultRule()) && Rules.Where((_, index) => index != ruleIndex).Any(other =>
            other.Trigger == rule.Trigger && other.From == rule.From && other.To == rule.To && other.OccurrenceType == rule.OccurrenceType))
        {
            status.Text = "Ya existe una regla con esa condición para esta entidad.";
            return false;
        }
        if (ruleIndex < Rules.Count) Rules[ruleIndex] = rule;
        else if (rule != DefaultRule()) Rules.Add(rule);
        return true;
    }

    private static string? SelectedValue(ComboBox box) =>
        (box.SelectedItem as EntityStateChoice)?.Value is { Length: > 0 } value ? value : null;

    private bool ReadBlink(out BlinkEffect? blink)
    {
        blink = null;
        if (blinkEnabled.IsChecked != true) return true;
        if (!ReadNumber(duration, BlinkEffect.MinimumDurationMs, BlinkEffect.MaximumDurationMs, "Duración", out var milliseconds)
            || !ReadNumber(period, BlinkEffect.MinimumPeriodMs, BlinkEffect.MaximumPeriodMs, "Periodo", out var cycle))
            return false;
        var hex = color.Text;
        if (!EntityPresentation.IsColor(hex))
        {
            status.Text = "Introduce un color con formato #RRGGBB.";
            return false;
        }
        blink = new(milliseconds, cycle, hex.ToUpperInvariant());
        return true;
    }

    private bool ReadNumber(TextBox box, int min, int max, string label, out int value)
    {
        if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max) return true;
        status.Text = $"{label} debe estar entre {min} y {max}.";
        return false;
    }

    private SoundCue SelectedSound() => new(((SoundChoice)sound.SelectedItem).Source, (int)volume.Value,
        file.Text.Length == 0 ? null : file.Text);

    private void ChooseSound()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Sonidos WAV y MP3|*.wav;*.mp3", CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog(this) == true) file.Text = picker.FileName;
    }

    private async Task PreviewSoundAsync()
    {
        var cue = SelectedSound();
        var version = ++previewVersion;
        if (cue.Volume == 0) { status.Text = "Sube el volumen para escuchar la vista previa."; return; }
        status.Text = "Probando sonido…";
        var error = await host.Notifications.PreviewSoundAsync(cue);
        if (!closed && previewVersion == version) status.Text = error ?? "";
    }

    private void PreviewBlink()
    {
        if (selected == null || !ReadBlink(out var blink) || blink == null) return;
        status.Text = "";
        host.Notifications.PreviewBlink(selected.Id, blink);
    }

    private void UpdateSample() => sample.Background = selected == null ? null : host.Notifications.AccentFor(selected.Id);

    private void Save()
    {
        previewVersion++;
        if (!StoreDraft()) return;
        var rules = drafts.Values.SelectMany(list => list).ToList();
        if (rules.Count > NotificationRule.MaxRules) { status.Text = "Se alcanzó el máximo de avisos."; return; }
        loading = true;
        try { if (selected != null) UpdateRuleList(); }
        finally { loading = false; }
        if (host.SaveNotificationSettings(enabled.IsChecked == true, rules)) { LoadNavigation(selected?.Id); status.Text = "Avisos guardados."; }
        else status.Text = host.Status;
    }

    private static void AddField(Panel parent, string label, FrameworkElement control)
    {
        parent.Children.Add(new TextBlock { Text = label });
        parent.Children.Add(control);
    }

    private static T Named<T>(T control, string name) where T : FrameworkElement
    {
        AutomationProperties.SetName(control, name);
        return control;
    }
    private sealed record TriggerChoice(string Label, EntityTrigger Trigger, string? Signal = null);
    private sealed record SoundChoice(string Label, NotificationSound Source);
    private sealed record ScopeChoice(string Label, NotificationScope Scope);
}
