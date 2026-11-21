using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static void CheckGroupedPicker()
    {
        var data = Path.Combine(evidence, "grouped-" + Guid.NewGuid().ToString("N"));
        var ha = new TestHomeAssistant();
        using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: ha);
        host.Start(); ha.Emit();
        foreach (var (id, name) in new[] { ("sensor.z", "Alfa"), ("sensor.a", "Zeta"), ("binary_sensor.door", "Puerta"),
            ("alarm_control_panel.test", "Alarma"), ("media_player.tv", "Televisor"), ("event.bell", "Telefonillo") })
            ha.SetEntity(new(id, DateTimeOffset.UtcNow, true, "off", Details: new(name, null, null, [])));
        for (var i = 0; i < 150; i++)
            ha.SetEntity(new("sensor.many_" + i, DateTimeOffset.UtcNow, true, "10", Details: new("Medida " + i.ToString("D3"), null, null, [])));
        Pump();
        Check("grouped picker six collapsed groups, full-width headers, concurrent expansion and friendly-name order", () =>
        {
            var picker = new EntityPickerWindow(host, ["sensor.a", "light.sofa"]) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            picker.Show(); Pump();
            try
            {
                var groups = Descendants<Expander>(picker).ToArray();
                Assert(groups.Length == 6 && groups.All(g => !g.IsExpanded));
                Assert(Descendants<TextBlock>(picker).Any(t => t.Text == "Seleccionadas (2)"));
                var sensors = Named<Expander>(picker, "Sensores"); var lights = Named<Expander>(picker, "Luces");
                var tree = Named<ListBox>(picker, "Árbol de entidades");
                var header = Descendants<ToggleButton>(sensors).Single();
                Assert(header.ActualWidth >= sensors.ActualWidth - 2);
                ((IToggleProvider)new ToggleButtonAutomationPeer(header).GetPattern(PatternInterface.Toggle)).Toggle();
                tree.Items.OfType<EntityTreeRow>().Single(r => r.Node.Label == "Luces").Expanded = true;
                ExpandPicker(picker, "TypeAreaDevice/type:Sensor");
                Assert(tree.Items.OfType<EntityTreeRow>().Where(r => r.Node.Label is "Sensores" or "Luces").All(r => r.Expanded));
                var ids = tree.Items.OfType<EntityTreeRow>().Where(r => r.Node.Entity?.Domain == EntityDomain.Sensor).Select(r => r.Node.Entity!.Id).ToArray();
                Assert(ids[0] == "sensor.z" && ids[^1] == "sensor.a");
                Named<ComboBox>(picker, "Dominio de entidades").SelectedIndex = 1; // Search must remain global even with a domain filter.
                var search = Named<TextBox>(picker, "Buscar entidades"); search.Text = "Telefonillo"; Pump();
                Assert(Descendants<Expander>(picker).Count() == 1 && Named<Expander>(picker, "Eventos").IsExpanded);
                Assert(Descendants<CheckBox>(picker).Single() is { } match && AutomationProperties.GetName(match) == "event.bell");
                Named<Expander>(picker, "Eventos").IsExpanded = false;
                Named<ComboBox>(picker, "Dominio de entidades").SelectedIndex = 0;
                search.Text = "   "; Pump();
                Assert(Named<Expander>(picker, "Sensores").IsExpanded && Named<Expander>(picker, "Luces").IsExpanded);
                Assert(!Named<Expander>(picker, "Eventos").IsExpanded);
                Capture(picker, "grouped-picker.png");
            }
            finally { picker.Close(); Pump(); }
        });
        Check("selected section keeps configured order and removal synchronizes original category immediately", () =>
        {
            var picker = new EntityPickerWindow(host, ["sensor.a", "light.sofa", "sensor.a"]) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            picker.Show(); Pump();
            try
            {
                Assert(picker.SelectedIds.SequenceEqual(["sensor.a", "light.sofa"]));
                Named<Expander>(picker, "Sensores").IsExpanded = true; Pump();
                Click(picker, "Quitar selección sensor.a");
                Assert(!Named<CheckBox>(picker, "sensor.a").IsChecked!.Value && picker.SelectedIds.SequenceEqual(["light.sofa"]));
                Named<CheckBox>(picker, "sensor.z").IsChecked = true; Pump();
                Assert(picker.SelectedIds.SequenceEqual(["light.sofa", "sensor.z"]));
                Assert(Descendants<Button>(picker).Any(b => AutomationProperties.GetName(b) == "Quitar selección sensor.z"));
                Assert(((TextBlock)Named<Expander>(picker, "Sensores").Header).Text.Contains("152 entidades · 1 seleccionadas"));
                var removeButton = Named<Button>(picker, "Quitar selección sensor.z");
                ha.Set("light.desk", LightPowerState.On); Pump();
                Assert(ReferenceEquals(removeButton, Named<Button>(picker, "Quitar selección sensor.z")));
                Assert(Named<Expander>(picker, "Sensores").IsExpanded && picker.SelectedIds.Count == 2);
                var search = Named<TextBox>(picker, "Buscar entidades"); search.Text = "light.sofa"; Pump();
                Assert(!Descendants<Button>(picker).Any(b => AutomationProperties.GetName(b) == "Quitar selección sensor.z"));
                Click(picker, "Quitar selección light.sofa"); search.Text = ""; Pump();
                Click(picker, "Quitar selección sensor.z");
                Assert(picker.SelectedIds.Count == 0 && Descendants<TextBlock>(picker).Any(t => t.Text == "Aún no hay entidades seleccionadas."));
            }
            finally { picker.Close(); Pump(); }
        });
        Check("editor global picker initializes selection and applies per-view deltas without duplicate or cross-view changes", () =>
        {
            var first = host.Manager.Configuration.Bars[0]; var second = host.Manager.Create("Luces");
            WidgetInstance Widget(string id) => new() { Type = WidgetCatalog.HomeEntity, Alias = "Conservar", Settings = new() { ["entity_id"] = id } };
            first.Compact = [Widget("sensor.z"), Widget("sensor.a")]; first.ExpandedWidgets = [Widget("sensor.a")];
            second.Compact = [Widget("sensor.a")]; var retainedId = first.Compact[0].Id;
            var editor = new EditorWindow(host) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }; editor.Select(first.Id); editor.Show(); Pump();
            try
            {
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker =>
                {
                    Assert(picker.SelectedIds.SequenceEqual(["sensor.z", "sensor.a"]));
                    Click(picker, "Quitar selección sensor.a");
                    Named<TextBox>(picker, "Buscar entidades").Text = "event.bell"; Pump(); Named<CheckBox>(picker, "event.bell").IsChecked = true;
                });
                Click(editor, "Guardar configuración de barras"); Pump();
                first = host.Manager.Configuration.Bars.Single(b => b.Id == first.Id);
                Assert(first.Compact.Select(HomeAssistantWidgetSettings.GetIndicatorId).SequenceEqual(["sensor.z", "event.bell"]));
                Assert(first.ExpandedWidgets.Select(HomeAssistantWidgetSettings.GetIndicatorId).SequenceEqual(["event.bell"]));
                Assert(first.Compact[0].Id == retainedId && first.Compact[0].Alias == "Conservar");
                Assert(host.Manager.Configuration.Bars.Single(b => b.Id == second.Id).Compact.Count == 1);
                Named<ComboBox>(editor, "Vistas para añadir entidades").SelectedIndex = 1;
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker => { Assert(picker.SelectedIds.SequenceEqual(["sensor.z", "event.bell"])); });
                Click(editor, "Guardar configuración de barras"); Pump();
                var saved = new ConfigurationStore(Path.Combine(data, "settings.json")).Load().Configuration.Bars.Single(b => b.Id == first.Id);
                Assert(saved.Compact.Count == 2 && saved.ExpandedWidgets.Count == 1 && saved.Compact[0].Id == retainedId);
            }
            finally { editor.Close(); Pump(); }
        });
        Check("editor rejects duplicate indicators through add and remap and cancels picker changes", () =>
        {
            var first = host.Manager.Configuration.Bars[0];
            var original = first.Compact.Select(HomeAssistantWidgetSettings.GetIndicatorId).ToArray();
            var editor = new EditorWindow(host) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }; editor.Select(first.Id); editor.Show(); Pump();
            try
            {
                var list = Named<ListBox>(editor, "Vista compacta: módulos y orden");
                Named<ComboBox>(editor, "Vista compacta: catálogo").SelectedItem = WidgetCatalog.Find(WidgetCatalog.HomeEntity);
                ChooseInPicker(() => Click(editor, "Vista compacta: añadir módulo"), picker => Named<CheckBox>(picker, "sensor.z").IsChecked = true);
                Assert(list.Items.Count == 2 && Descendants<TextBlock>(editor).Any(t => t.Text == "Esta entidad ya está en la vista."));
                list.SelectedIndex = 0;
                ChooseInPicker(() => Click(editor, "Vista compacta: cambiar entidades"), picker => Named<CheckBox>(picker, "event.bell").IsChecked = true);
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(host.Manager.Configuration.Bars[0].Compact.Select(HomeAssistantWidgetSettings.GetIndicatorId).SequenceEqual(original));
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    var picker = Application.Current.Windows.OfType<EntityPickerWindow>().Single();
                    try { Click(picker, "Quitar selección sensor.z"); Click(picker, "Cancelar selección"); }
                    catch (Exception ex) { error = ex; picker.Close(); }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Click(editor, "Añadir indicadores de Home Assistant"); Assert(error == null);
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(host.Manager.Configuration.Bars[0].Compact.Select(HomeAssistantWidgetSettings.GetIndicatorId).SequenceEqual(original));
                Named<ComboBox>(editor, "Vistas para añadir entidades").SelectedIndex = 1;
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), picker => Click(picker, "Quitar selección sensor.z"));
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(host.Manager.Configuration.Bars[0].Compact.Select(HomeAssistantWidgetSettings.GetIndicatorId).SequenceEqual(["event.bell"]));
                Assert(host.Manager.Configuration.Bars[0].ExpandedWidgets.Count == 1);
            }
            finally { editor.Close(); Pump(); }
        });
    }
}
