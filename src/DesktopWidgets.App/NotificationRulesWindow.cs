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
    private readonly ComboBox sound = Named(new ComboBox { DisplayMemberPath = "Label", ItemsSource = SoundChoices }, "Sonido del aviso");
    private readonly TextBox file = Named(new TextBox { IsReadOnly = true }, "Archivo de sonido");
    private readonly Slider volume = Named(new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true }, "Volumen del aviso");
    private readonly TextBox cooldown = Named(new TextBox { MaxLength = 4 }, "Intervalo mínimo entre avisos");
    private readonly TextBox duration = Named(new TextBox { MaxLength = 5 }, "Duración del parpadeo");
    private readonly TextBox period = Named(new TextBox { MaxLength = 4 }, "Periodo del parpadeo");
    private readonly TextBox color = Named(new TextBox { MaxLength = 7 }, "Color de parpadeo");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Border sample = new() { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 3, 6, 3), Child = new TextBlock { Text = "Vista previa" } };
    private EntityChoice? selected;
    private int ruleIndex;
    private bool loading, closed;
    private int previewVersion;

    public NotificationRulesWindow(AppHost host, IEnumerable<string>? draftIds = null)
    {
        this.host = host;
        var configuration = host.Manager.Configuration;
        drafts = configuration.NotificationRules.GroupBy(rule => rule.EntityId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        enabled.IsChecked = configuration.NotificationsEnabled;
        var ids = configuration.Bars.SelectMany(bar => bar.Compact.Concat(bar.ExpandedWidgets))
            .Select(HomeAssistantWidgetSettings.GetIndicatorId).OfType<string>()
            .Concat(drafts.Keys).Concat(draftIds ?? []).Distinct(StringComparer.Ordinal).ToArray();
        var choices = HomeEntityCatalog.Search(host.HomeAssistant.State, ids, Enum.GetValues<EntityDomain>(), "");
        entity.ItemsSource = choices;

        Title = "Desktop Widgets · Avisos de entidades";
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Width = 540; Height = 700; MinWidth = 400; MinHeight = 440;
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
        AddField(body, "Entidad", entity);
        body.Children.Add(BarWindow.Button("Buscar entidad…", "Buscar entidad para el aviso", () =>
        {
            if (!StoreDraft()) return;
            var picker = new EntityPickerWindow(host, selected == null ? [] : [selected.Id], single: true) { Owner = this };
            if (picker.ShowDialog() != true) return;
            var id = picker.SelectedIds[0];
            var latest = HomeEntityCatalog.Search(host.HomeAssistant.State, ids.Concat(drafts.Keys).Append(id), Enum.GetValues<EntityDomain>(), "");
            loading = true;
            entity.ItemsSource = latest;
            entity.SelectedItem = latest.Single(choice => choice.Id == id);
            loading = false;
            OnSelectionChanged();
        }));
        AddField(ruleEditor, "Reglas de la entidad", ruleList);
        var ruleCommands = new WrapPanel();
        ruleCommands.Children.Add(BarWindow.Button("Añadir regla", "Añadir regla de aviso", AddRule));
        ruleCommands.Children.Add(BarWindow.Button("Quitar regla", "Quitar regla de aviso", RemoveRule));
        ruleEditor.Children.Add(ruleCommands);
        ruleEditor.Children.Add(BuildForm());
        ruleEditor.Visibility = Visibility.Collapsed;
        body.Children.Add(ruleEditor);

        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        host.Notifications.BlinkChanged += UpdateSample;
        Closed += (_, _) =>
        {
            closed = true;
            host.Notifications.BlinkChanged -= UpdateSample;
            host.Notifications.StopSoundPreview();
        };
        entity.SelectionChanged += (_, _) => OnSelectionChanged();
        ruleList.SelectionChanged += (_, _) => OnRuleChanged();
        entity.SelectedItem = choices.FirstOrDefault(choice => drafts.ContainsKey(choice.Id)) ?? choices.FirstOrDefault();
        if (entity.SelectedItem == null) status.Text = "Conecta Home Assistant y elige una entidad para configurar su aviso.";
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
            selected = entity.SelectedItem as EntityChoice;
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
        Trigger = selected.Domain == EntityDomain.Event ? EntityTrigger.Occurrence : EntityTrigger.Transition
    };

    private void LoadRule(int index)
    {
        ruleIndex = index;
        var rule = Rules.ElementAtOrDefault(index) ?? DefaultRule();
        var observation = host.HomeAssistant.State.Entities.GetValueOrDefault(selected!.Id);
        var profile = host.Manager.Configuration.HomeDevices.FirstOrDefault(item => item.EntityId == selected.Id);
        var washer = selected.Domain == EntityDomain.Sensor && (HomeDeviceProjection.UsesWasher(profile, observation)
            || host.Notifications.ReadDevice(selected.Id)?.IsWasher == true);
        var signals = washer ? new[] { HomeDeviceProjection.CycleCompleted, HomeDeviceProjection.DeviceError }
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
            || (option.Trigger is EntityTrigger.AvailabilityLost or EntityTrigger.AvailabilityRestored)
            || (option.Trigger == EntityTrigger.Occurrence) == isEvent)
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
        status.Text = host.SaveNotificationSettings(enabled.IsChecked == true, rules)
            ? "Avisos guardados." : host.Status;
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
}
