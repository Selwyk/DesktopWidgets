using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static void CheckAppliances()
    {
        Check("WPF appliance selection, auxiliary binding, time, completion rules and saved configuration", () =>
        {
            const string tv = "media_player.sample_display", washer = "sensor.sample_washer", complete = "binary_sensor.sample_finish";
            var dir = Path.Combine(evidence, "appliances-" + Guid.NewGuid().ToString("N"));
            var ha = new TestHomeAssistant();
            using var host = new AppHost(dir, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: ha);
            host.Start(); ha.Emit();
            var now = DateTimeOffset.UtcNow.AddMinutes(-1);
            EntityObservation State(string id, string name, string value, DateTimeOffset updated, Dictionary<string, string>? attributes = null) =>
                new(id, updated, value != "unavailable", value, Details: new EntityDetails(name, null, updated, []) { Attributes = attributes });
            ha.SetEntity(State(tv, "Televisor sintético", "off", now));
            ha.SetEntity(State(washer, "Lavadora sintética", "on", now, new()
            {
                ["icon"] = "mdi:washing-machine", ["run_state"] = "STATE_WASH", ["initial_time"] = "1:00:00",
                ["remain_time"] = "0:32:00", ["current_course"] = "Algodón"
            }));
            ha.SetEntity(State(complete, "Fin sintético", "off", now));
            ha.Baseline(); Pump();
            var barId = host.Manager.Configuration.Bars[0].Id;
            BarConfiguration Bar() => host.Manager.Configuration.Bars.Single(b => b.Id == barId);
            usingEditor();
            void usingEditor()
            {
                var editor = new EditorWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
                editor.Show(); Pump();
                try
                {
                    ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker =>
                    {
                        var domain = Named<ComboBox>(picker, "Dominio de entidades");
                        domain.SelectedIndex = 5; Pump();
                        Named<CheckBox>(picker, tv).IsChecked = true;
                        domain.SelectedIndex = 3; Pump();
                        Named<CheckBox>(picker, washer).IsChecked = true;
                    });
                    Pump();
                    var list = Named<ListBox>(editor, "Vista compacta: módulos y orden");
                    list.SelectedItem = list.Items.Cast<ListBoxItem>().Single(item =>
                        item.Tag is WidgetInstance widget && HomeAssistantWidgetSettings.GetIndicatorId(widget) == washer);
                    Pump();
                    var toggle = Named<CheckBox>(editor, "Vista compacta: mostrar tiempo");
                    toggle.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Exception? dialogError = null;
                    Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                    {
                        var settings = Application.Current.Windows.OfType<HomeDeviceWindow>().Single();
                        try
                        {
                            Named<ComboBox>(settings, "Tipo de dispositivo").SelectedIndex = (int)HomeDeviceKind.Washer;
                            Pump();
                            ChooseInPicker(() => Click(settings, "Elegir Fin de lavado"), picker => Named<CheckBox>(picker, complete).IsChecked = true);
                            Pump();
                            Named<TextBox>(settings, "Validez temporal en minutos").Text = "20";
                            Capture(settings, "appliance-bindings.png");
                            Click(settings, "Guardar dispositivo Home Assistant");
                        }
                        catch (Exception ex) { dialogError = ex; }
                        finally { if (settings.IsVisible) settings.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Click(editor, "Vista compacta: configurar dispositivo");
                    if (dialogError != null) throw new InvalidOperationException("Device profile dialog failed", dialogError);
                    Click(editor, "Guardar configuración de barras"); Pump();
                }
                finally { editor.Close(); Pump(); }
            }

            var window = host.Windows.Single(w => w.BarId == barId);
            Assert(Descendants<TextBlock>(window).Any(item => item.Text == "32 min" && item.IsVisible));
            Assert(!Descendants<Button>(window).Any(item => AutomationProperties.GetName(item).Contains("Televisor")));
            Bar().Expanded = true; host.Manager.RefreshAll(); Pump();
            Assert(Descendants<TextBlock>(window).Any(item => item.Text.Contains("Lavando") && item.Text.Contains("Algodón")));
            Assert(Named<ProgressBar>(window, "Progreso estimado").IsVisible || Descendants<ProgressBar>(window).Count(item => item.IsVisible) == 1);
            ha.SetEntity(State(tv, "Televisor sintético", "playing", now.AddSeconds(10), new() { ["source"] = "HDMI 1" }));
            Pump();
            Assert(Descendants<TextBlock>(window).Any(item => item.Text.Contains("Fuente · HDMI 1")));
            Capture(window, "appliance-expanded.png");

            var rules = new NotificationRulesWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            rules.Show(); Pump();
            try
            {
                var entities = Named<ComboBox>(rules, "Entidad del aviso");
                entities.SelectedItem = entities.Items.Cast<NotificationEntityChoice>().Single(choice => choice.Id == washer);
                var triggers = Named<ComboBox>(rules, "Condición del aviso");
                triggers.SelectedItem = triggers.Items.Cast<object>().Single(item =>
                    item.GetType().GetProperty("Label")?.GetValue(item) as string == "Fin de lavado");
                Descendants<CheckBox>(rules).Single(item => Equals(item.Content, "Activar este aviso")).IsChecked = true;
                Descendants<CheckBox>(rules).Single(item => Equals(item.Content, "Parpadear")).IsChecked = true;
                Click(rules, "Probar parpadeo del aviso");
                Assert(host.Notifications.AccentFor(washer) != null);
                Click(rules, "Guardar avisos de entidades"); Pump();
                Assert(host.Notifications.AccentFor(washer) == null);
                Capture(rules, "appliance-notification.png");
            }
            finally { rules.Close(); Pump(); }
            ha.SetEntity(State(complete, "Fin sintético", "on", now.AddSeconds(20))); Pump();
            Assert(host.Notifications.AccentFor(washer) != null);
            Assert(Descendants<TextBlock>(window).Any(item => item.Text.Contains("Finalizada")));
            var config = new ConfigurationStore(Path.Combine(dir, "settings.json")).Load().Configuration;
            Assert(config.HomeDevices.Single().Links[DeviceRole.Completion] == complete && config.HomeDevices.Single().FreshMinutes == 20);
            Assert(config.NotificationRules.Single().OccurrenceType == HomeDeviceProjection.CycleCompleted);
            Assert(config.Bars.Single().Compact.Single(item => HomeAssistantWidgetSettings.GetIndicatorId(item) == washer)
                .Settings[DevicePresentation.ShowTimeSetting] == "true");
            Assert(ha.Actions == 0 && ha.StartCount == 1);
        });
    }
}
