using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static void CheckDomesticEntities(AppHost host, TestHomeAssistant ha, Guid first, Guid second, string data)
    {
        const string door = "binary_sensor.fixture_contact", panel = "alarm_control_panel.fixture_alarm", bell = "event.fixture_bell";
        var now = DateTimeOffset.UtcNow.AddSeconds(-8);
        var contact = new EntityObservation(door, now, true, "off", Details: new("Entrada simulada", "door", now, []));
        var alarm = new EntityObservation(panel, now, true, "disarmed", Details: new("Alarma simulada", null, now, []));
        var intercom = new EntityObservation(bell, now, true, Details: new("Telefonillo simulado", "doorbell", null, ["ring", "test_other"]));
        ha.SetEntity(contact); ha.SetEntity(alarm); ha.SetEntity(intercom); Pump();
        BarConfiguration Bar(Guid id) => host.Manager.Configuration.Bars.Single(bar => bar.Id == id);
        BarWindow WindowFor(Guid id) => host.Windows.Single(window => window.BarId == id);
        Border Indicator(Guid barId, string entityId) => Descendants<Border>(WindowFor(barId))
            .Single(item => AutomationProperties.GetAutomationId(item) == "entity-" + entityId);

        Check("entity selector filters by domain and name or ID and keeps layouts independent", () =>
        {
            var editor = new EditorWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            editor.Select(first); editor.Show(); Pump();
            try
            {
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker =>
                {
                    var domain = Named<ComboBox>(picker, "Dominio de entidades");
                    domain.SelectedIndex = 2; Pump(); Named<Expander>(picker, "Sensores binarios").IsExpanded = true; Pump();
                    Assert(Descendants<CheckBox>(picker).Count() == 1);
                    var search = Named<TextBox>(picker, "Buscar entidades");
                    search.Text = "Entrada simulada"; Pump();
                    Named<CheckBox>(picker, door).IsChecked = true;
                    search.Text = ""; domain.SelectedIndex = 4; Pump(); Named<Expander>(picker, "Alarmas").IsExpanded = true; Pump();
                    Named<CheckBox>(picker, panel).IsChecked = true;
                    domain.SelectedIndex = 6; search.Text = "fixture_bell"; Pump();
                    Named<CheckBox>(picker, bell).IsChecked = true;
                    Assert(new[] { door, panel, bell }.All(picker.SelectedIds.Contains));
                    Capture(picker, "entity-picker.png");
                });
                Pump();
                var list = Named<ListBox>(editor, "Vista compacta: módulos y orden");
                list.SelectedItem = list.Items.Cast<ListBoxItem>().Single(item => item.Tag is WidgetInstance widget
                    && HomeAssistantWidgetSettings.GetIndicatorId(widget) == door);
                Named<TextBox>(editor, "Vista compacta: Color activa / abierta").Text = "#ABCDEF";
                Click(editor, "Vista compacta: subir módulo");
                Click(editor, "Vista compacta: quitar módulo");
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(!Bar(first).Compact.Any(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) == door));
                Assert(Bar(first).ExpandedWidgets.Any(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) == door));
                Assert(!Bar(second).Compact.Any(widget => widget.Type == WidgetCatalog.HomeEntity));

                editor.Select(second); Pump();
                Named<ComboBox>(editor, "Vistas para añadir entidades").SelectedIndex = 1;
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker => Named<CheckBox>(picker, door).IsChecked = true);
                Pump();
                list = Named<ListBox>(editor, "Vista compacta: módulos y orden");
                list.SelectedIndex = list.Items.Count - 1;
                Named<TextBox>(editor, "Vista compacta: Color activa / abierta").Text = "#ABCDEF";
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(!Bar(second).ExpandedWidgets.Any(widget => widget.Type == WidgetCatalog.HomeEntity));
                Assert(Bar(second).Compact.Last().Settings[EntityPresentation.ActiveColorSetting] == "#ABCDEF");
            }
            finally { editor.Close(); Pump(); }
        });

        Check("passive indicators update in two live bars with inline status and a ticking tooltip", () =>
        {
            Bar(first).Expanded = true; Bar(second).Expanded = false;
            host.Manager.RefreshAll(); Pump();
            var before = ha.Actions;
            var mainDoor = Indicator(first, door);
            var compactDoor = Indicator(second, door);
            var compactIcon = Descendants<System.Windows.Shapes.Path>(compactDoor).Single();
            var closed = compactIcon.Data;
            Assert(AutomationProperties.GetName(mainDoor).Contains("Cerrada"));
            Assert(AutomationProperties.GetName(Indicator(first, panel)).Contains("Desarmada"));
            Assert(!Descendants<Button>(mainDoor).Any() && mainDoor.ContextMenu == null);
            ha.SetEntity(contact with { Value = "on", UpdatedAt = now.AddSeconds(1), Details = contact.Details! with { ChangedAt = now.AddSeconds(1) } });
            ha.SetEntity(alarm with { Value = "triggered", UpdatedAt = now.AddSeconds(1) });
            ha.SetEntity(intercom with { Occurrence = new(now.AddSeconds(2), "ring"), UpdatedAt = now.AddSeconds(2) });
            Pump();
            Assert(AutomationProperties.GetName(compactDoor).Contains("Abierta")
                && AutomationProperties.GetName(mainDoor).Contains("Abierta"));
            Assert(!ReferenceEquals(closed, compactIcon.Data) && compactIcon.Stroke is SolidColorBrush brush && brush.Color == Color.FromRgb(0xAB, 0xCD, 0xEF));
            Assert(AutomationProperties.GetName(Indicator(first, panel)).Contains("ALARMA DISPARADA"));
            Assert(AutomationProperties.GetName(Indicator(first, bell)).Contains("Última llamada"));
            var tooltip = (ToolTip)mainDoor.ToolTip;
            tooltip.Opacity = 0; tooltip.PlacementTarget = mainDoor; tooltip.IsOpen = true; Pump();
            try
            {
                var label = (TextBlock)tooltip.Content;
                var initial = label.Text;
                Assert(initial.Contains("Abierta") && initial.Contains("Último cambio") && initial.Contains("hace "));
                PumpUntil(() => label.Text != initial, 2000);
            }
            finally { tooltip.IsOpen = false; }
            ha.SetEntity(contact with { Value = "unavailable", Available = false, UpdatedAt = now.AddSeconds(3) });
            Pump();
            Assert(AutomationProperties.GetName(mainDoor).Contains("No disponible") && ha.Actions == before && ha.StartCount == 1);
            Capture(WindowFor(first), "domestic-expanded.png");
            Capture(WindowFor(second), "domestic-compact.png");
        });

        Check("common editor saves door open/close, precise critical alarm and a filtered intercom rule", () =>
        {
            var settings = new NotificationRulesWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            settings.Show(); Pump();
            try
            {
                var entities = Named<ComboBox>(settings, "Entidad del aviso");
                void Pick(string id)
                {
                    entities.SelectedItem = entities.Items.Cast<NotificationEntityChoice>().Single(choice => choice.Id == id);
                    Assert(((NotificationEntityChoice)entities.SelectedItem).Id == id);
                }
                var trigger = Named<ComboBox>(settings, "Condición del aviso");
                void State(string name, string value)
                {
                    var box = Named<ComboBox>(settings, name);
                    box.SelectedItem = box.Items.Cast<EntityStateChoice>().Single(x => x.Value == value);
                }
                void Enable() => Descendants<CheckBox>(settings).Single(box => Equals(box.Content, "Activar este aviso")).IsChecked = true;
                void Blink() => Descendants<CheckBox>(settings).Single(box => Equals(box.Content, "Parpadear")).IsChecked = true;
                Pick(door); Enable(); Blink(); trigger.SelectedIndex = 1; State("Estado de destino", "on");
                Click(settings, "Añadir regla de aviso");
                Enable(); Blink(); trigger.SelectedIndex = 1; State("Estado de destino", "off");
                Pick(panel); Enable(); Blink(); trigger.SelectedIndex = 0; State("Estado de origen", "pending"); State("Estado de destino", "triggered");
                Named<ComboBox>(settings, "Prioridad del aviso").SelectedIndex = (int)NotificationPriority.Critical;
                Pick(bell); Enable(); Blink();
                var kinds = Named<ComboBox>(settings, "Tipo de evento");
                Assert(kinds.Items.Cast<string>().Contains("ring"));
                kinds.Text = "ring";
                Named<ComboBox>(settings, "Sonido del aviso").SelectedIndex = (int)NotificationSound.Soft;
                Named<TextBox>(settings, "Intervalo mínimo entre avisos").Text = "2";
                var global = Descendants<CheckBox>(settings).Single(box => Equals(box.Content, "Activar avisos de Desktop Widgets"));
                global.IsChecked = true;
                Click(settings, "Guardar avisos de entidades");
                var saved = new ConfigurationStore(Path.Combine(data, "settings.json")).Load().Configuration;
                Assert(saved.Version == AppConfiguration.CurrentVersion && saved.NotificationsEnabled);
                Assert(saved.NotificationRules.Where(rule => rule.EntityId == door).Select(rule => rule.To).SequenceEqual(["on", "off"]));
                Assert(saved.NotificationRules.Single(rule => rule.EntityId == panel) is
                    { Trigger: EntityTrigger.Transition, From: "pending", To: "triggered", Priority: NotificationPriority.Critical });
                Assert(saved.NotificationRules.Single(rule => rule.EntityId == bell) is
                    { Trigger: EntityTrigger.Occurrence, OccurrenceType: "ring", CooldownSeconds: 2, Sound.Source: NotificationSound.Soft });
                Assert(saved.Bars.Single(bar => bar.Id == first).ExpandedWidgets.Any(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) == bell));
                Assert(saved.Bars.Single(bar => bar.Id == second).Compact.Last().Settings[EntityPresentation.ActiveColorSetting] == "#ABCDEF");
                Capture(settings, "entity-notifications.png");

                var current = DateTimeOffset.UtcNow;
                ha.DisconnectFeed();
                ha.SetEntity(intercom with { Occurrence = new(current, "ring"), UpdatedAt = current });
                ha.Baseline(); Pump();
                Assert(host.Notifications.AccentFor(bell) == null);
                ha.SetEntity(intercom with { Occurrence = new(current.AddTicks(10), "test_other"), UpdatedAt = current.AddTicks(20) }); Pump();
                Assert(host.Notifications.AccentFor(bell) == null);
                // Keep the live blink test quiet; the sound option was already round-tripped with the form.
                Assert(host.SaveNotificationSettings(true, saved.NotificationRules
                    .Select(rule => rule.EntityId == bell ? rule with { Sound = new() } : rule).ToList()));
                ha.SetEntity(intercom with { Occurrence = new(current.AddTicks(30), "ring"), UpdatedAt = current.AddTicks(40) }); Pump();
                Assert(host.Notifications.AccentFor(bell) != null);
                global.IsChecked = false; Click(settings, "Guardar avisos de entidades");
                Assert(host.Notifications.AccentFor(bell) == null);
                ha.SetEntity(intercom with { Occurrence = new(current.AddTicks(50), "ring"), UpdatedAt = current.AddTicks(60) }); Pump();
                Assert(host.Notifications.AccentFor(bell) == null);
            }
            finally { settings.Close(); Pump(); }
        });
    }

    private static void CheckDomesticRestart(string data)
    {
        Check("new host restores domestic indicators, custom colors, and rules from the saved profile", () =>
        {
            var ha = new TestHomeAssistant();
            using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: ha);
            host.Start(); ha.Emit(); Pump();
            const string door = "binary_sensor.fixture_contact";
            var settings = host.Manager.Configuration;
            Assert(!settings.NotificationsEnabled);
            Assert(settings.NotificationRules.Count(rule => rule.EntityId == door) == 2);
            var compact = settings.Bars.Single(bar => bar.Compact.Any(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) == door));
            Assert(compact.Compact.Single(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) == door)
                .Settings[EntityPresentation.ActiveColorSetting] == "#ABCDEF");
            var now = DateTimeOffset.UtcNow;
            ha.SetEntity(new(door, now, true, "off", Details: new("Entrada simulada", "door", now, [])));
            Pump();
            Assert(Descendants<Border>(host.Windows.Single(window => window.BarId == compact.Id))
                .Any(item => AutomationProperties.GetAutomationId(item) == "entity-" + door && AutomationProperties.GetName(item).Contains("Cerrada")));
            Assert(ha.Actions == 0 && ha.StartCount == 1);
        });
    }

    private static void CheckPriorityPlayback(Application app)
    {
        Check("critical media cancels an active informational clip, rejects lower priority and stops immediately", () =>
        {
            var wav = Path.Combine(evidence, "priority-silence.wav");
            using (var writer = new BinaryWriter(File.Create(wav)))
            {
                var samples = new byte[8000 * 2 * 8];
                writer.Write("RIFF"u8); writer.Write(samples.Length + 36); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(samples.Length); writer.Write(samples);
            }
            using var player = new SoundPlayback(app.Dispatcher);
            var clip = new SoundCue(NotificationSound.Custom, 1, wav);
            Task<string?> Play(SoundCue cue, NotificationPriority priority, bool preview = false) =>
                app.Dispatcher.InvokeAsync(() => player.PlayAsync(cue, preview, priority)).Task.Unwrap();
            var first = Play(clip, NotificationPriority.Informational);
            Pump(400);
            Assert(!first.IsCompleted);
            var critical = Play(clip, NotificationPriority.Critical);
            PumpUntil(() => first.IsCompleted, 1200);
            Assert(first.GetAwaiter().GetResult() == null && !critical.IsCompleted);
            var missing = clip with { FilePath = wav + ".missing.wav" };
            var suppressed = Play(missing, NotificationPriority.Important);
            var preview = Play(clip, NotificationPriority.Informational, preview: true);
            PumpUntil(() => suppressed.IsCompleted && preview.IsCompleted, 1200);
            Assert(suppressed.GetAwaiter().GetResult() == null && preview.GetAwaiter().GetResult()?.Contains("prioritario") == true);
            Assert(!critical.IsCompleted);
            player.Stop();
            PumpUntil(() => critical.IsCompleted, 1200);
            Assert(critical.GetAwaiter().GetResult() == null);
            File.Delete(wav);
        });
    }
}
