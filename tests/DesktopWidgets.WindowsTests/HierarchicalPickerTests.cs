using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static void CheckHierarchicalPicker()
    {
        var ha = new TestHomeAssistant();
        var registry = new Dictionary<string, RegistryEntity>();
        const string longDevice = "Medidor de temperatura y humedad con un nombre deliberadamente muy largo para comprobar la navegación completa";
        for (var i = 0; i < 5000; i++)
        {
            var id = (i < 46 ? "event." : "sensor.") + "hierarchy_" + i;
            registry[id] = new(id, i == 46 ? "office" : null, "device_" + i % 10, i % 2 == 0 ? "mqtt" : "template", "Entidad de jerarquía " + i.ToString("D4"));
        }
        ha.Registry = new() { Entities = registry.ToImmutableDictionary(), Devices = Enumerable.Range(0, 10).ToImmutableDictionary(i => "device_" + i,
            i => new RegistryDevice("device_" + i, i % 2 == 0 ? "living" : "office", i == 0 ? longDevice : "Dispositivo " + i)),
            Areas = new Dictionary<string, RegistryArea> { ["living"] = new("living", "Salón"), ["office"] = new("office", "Despacho") }.ToImmutableDictionary(),
            EntitiesAvailable = true, DevicesAvailable = true, AreasAvailable = true };
        using var host = new AppHost(Path.Combine(evidence, "hierarchy-" + Guid.NewGuid().ToString("N")), new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: ha);
        host.Start(); ha.Emit(); Pump();
        Check("hierarchical picker expands multiple levels and roots, searches metadata and restores manual branches", () =>
        {
            var picker = new EntityPickerWindow(host, ["sensor.hierarchy_48", "event.hierarchy_2"]) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            picker.Show(); Pump();
            try
            {
                var list = Named<ListBox>(picker, "Árbol de entidades");
                EntityTreeRow Group(string label) => list.Items.OfType<EntityTreeRow>().Single(r => !r.Node.IsEntity && r.Node.Label == label);
                Assert(list.Items.Count == 6); Group("Sensores").Expanded = true; Group("Salón").Expanded = true;
                var device = list.Items.OfType<EntityTreeRow>().Single(r => r.Node.Label == longDevice); device.Expanded = true;
                Group("Eventos").Expanded = true; Pump();
                Assert(Group("Sensores").Expanded && Group("Eventos").Expanded && list.Items.OfType<EntityTreeRow>().Any(r => r.Node.IsEntity));
                var control = Named<Expander>(picker, longDevice);
                Assert((string)control.ToolTip == longDevice + "\ndevice_0" && ((TextBlock)control.Header).TextWrapping == TextWrapping.Wrap);
                var before = list.Items.OfType<EntityTreeRow>().Where(r => r.Expanded).Select(r => r.Node.Key).ToHashSet();
                var search = Named<TextBox>(picker, "Buscar entidades"); search.Text = "Despacho"; Pump();
                Assert(list.Items.OfType<EntityTreeRow>().Where(r => !r.Node.IsEntity).All(r => r.Expanded));
                Assert(list.Items.OfType<EntityTreeRow>().Where(r => r.Node.IsEntity).All(r => r.Node.Tooltip.Contains("Despacho")));
                search.Text = "sensor.hierarchy_46"; Pump(); Assert(list.Items.OfType<EntityTreeRow>().Single(r => r.Node.Entity?.Id == "sensor.hierarchy_46").Node.Tooltip.Contains("Despacho"));
                search.Text = ""; Pump(); Assert(before.SetEquals(list.Items.OfType<EntityTreeRow>().Where(r => r.Expanded).Select(r => r.Node.Key)));
                list.ScrollIntoView(list.Items[0]); Pump(); Capture(picker, "hierarchical-picker.png");
                Named<ComboBox>(picker, "Agrupar entidades").SelectedIndex = 1; Pump();
                Assert(list.Items.OfType<EntityTreeRow>().All(r => !r.Node.IsEntity && r.Node.Label is "Salón" or "Despacho" or "Sin área"));
                Named<ComboBox>(picker, "Agrupar entidades").SelectedIndex = 2; Pump();
                Assert(list.Items.OfType<EntityTreeRow>().Any(r => r.Node.Label == "mqtt") && list.Items.OfType<EntityTreeRow>().Any(r => r.Node.Label == "template"));
            }
            finally { picker.Close(); Pump(); }
        });
        Check("hierarchical selector preserves selection order, counts each ancestor and synchronizes Selected across grouping modes", () =>
        {
            var picker = new EntityPickerWindow(host, ["sensor.hierarchy_48", "event.hierarchy_2"]) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            picker.Show(); Pump();
            try
            {
                var list = Named<ListBox>(picker, "Árbol de entidades");
                Named<TextBox>(picker, "Buscar entidades").Text = "sensor.hierarchy_50"; Pump(); Named<CheckBox>(picker, "sensor.hierarchy_50").IsChecked = true;
                Assert(picker.SelectedIds.SequenceEqual(["sensor.hierarchy_48", "event.hierarchy_2", "sensor.hierarchy_50"]));
                var chosen = picker.SelectedIds.ToHashSet(StringComparer.Ordinal);
                Assert(list.Items.OfType<EntityTreeRow>().Where(r => !r.Node.IsEntity).All(r => r.Heading.EndsWith(r.Node.SelectedCount(chosen) + " seleccionadas", StringComparison.Ordinal)));
                Click(picker, "Quitar selección sensor.hierarchy_50"); Assert(Named<CheckBox>(picker, "sensor.hierarchy_50").IsChecked == false && picker.SelectedIds.Count == 2);
                Named<ComboBox>(picker, "Agrupar entidades").SelectedIndex = 1; Pump(); Named<CheckBox>(picker, "sensor.hierarchy_50").IsChecked = true;
                Named<TextBox>(picker, "Buscar entidades").Text = ""; Pump(); Assert(picker.SelectedIds.SequenceEqual(["sensor.hierarchy_48", "event.hierarchy_2", "sensor.hierarchy_50"]));
            }
            finally { picker.Close(); Pump(); }
        });
        Check("virtualized picker navigates 5000 entities with bounded realized controls and updates without selection loss", () =>
        {
            var watch = Stopwatch.StartNew();
            var picker = new EntityPickerWindow(host) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }; picker.Show(); Pump();
            try
            {
                ExpandPicker(picker); var list = Named<ListBox>(picker, "Árbol de entidades");
                Assert(list.Items.Count > 5000 && Descendants<CheckBox>(picker).Count() < 100);
                list.ScrollIntoView(list.Items[list.Items.Count - 1]); Pump(); Assert(Descendants<CheckBox>(picker).Count() < 100);
                Named<TextBox>(picker, "Buscar entidades").Text = "sensor.hierarchy_4999"; Pump(); Named<CheckBox>(picker, "sensor.hierarchy_4999").IsChecked = true;
                ha.Set("light.desk", LightPowerState.On); Pump(); Assert(picker.SelectedIds.SequenceEqual(["sensor.hierarchy_4999"]) && ha.StartCount == 1);
                watch.Stop(); Assert(watch.Elapsed < TimeSpan.FromSeconds(10));
                Console.WriteLine($"PICKER PERF entities=5000 navigateAndSelectMs={watch.ElapsedMilliseconds} realizedCheckboxes={Descendants<CheckBox>(picker).Count()}");
            }
            finally { picker.Close(); Pump(); }
        });
    }
}
