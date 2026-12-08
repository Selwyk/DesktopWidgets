using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    private const string NodeStatus = "binary_sensor.synthetic_node", VmStatus = "binary_sensor.synthetic_vm", VmRaw = "sensor.synthetic_vm_state", LxcStatus = "binary_sensor.synthetic_lxc";
    private sealed class SystemFixture : IDisposable
    {
        public string Data { get; } = Path.Combine(evidence, "proxmox-" + Guid.NewGuid().ToString("N"));
        public TestHomeAssistant Ha { get; } = new();
        public AppHost Host { get; }
        public DateTimeOffset Origin { get; } = DateTimeOffset.UtcNow;
        public Guid BarId { get; }
        public SystemFixture()
        {
            var bar = new BarConfiguration { Name = "Sintético", Compact = [], ExpandedWidgets = [] }; BarId = bar.Id;
            new ConfigurationStore(Path.Combine(Data, "settings.json")).Save(new() { Bars = [bar] });
            var entities = new[] { new RegistryEntity(NodeStatus, null, "n", "proxmoxve", "Nodo sintético", "status"), new RegistryEntity("sensor.synthetic_node_raw", null, "n", "proxmoxve", "Nodo estado explícito", "node_status"),
                new RegistryEntity("sensor.synthetic_cpu", null, "n", "proxmoxve", "CPU sintética", "cpu_used"), new RegistryEntity("sensor.synthetic_ram", null, "n", "proxmoxve", "RAM sintética", "memory_used_perc"),
                new RegistryEntity("sensor.synthetic_bytes", null, "n", "proxmoxve", "RAM bytes", "memory_used"), new RegistryEntity(VmStatus, null, "v", "proxmoxve", "VM sintética", "status"),
                new RegistryEntity(VmRaw, null, "v", "proxmoxve", "VM estado detallado", "status_raw"), new RegistryEntity(LxcStatus, null, "l", "proxmoxve", "LXC sintético", "status") };
            Ha.Registry = new() { Entities = entities.ToImmutableDictionary(e => e.Id), Devices = new[] { new RegistryDevice("n", null, "Servidor sintético", Model: "CPU hardware"),
                new RegistryDevice("v", null, "VM sintética", "n", "QEMU"), new RegistryDevice("l", null, "LXC sintético", "n", "LXC") }.ToImmutableDictionary(d => d.Id), EntitiesAvailable = true, DevicesAvailable = true };
            Set(NodeStatus, "on"); Set("sensor.synthetic_node_raw", "online"); Set(VmStatus, "on"); Set(VmRaw, "running"); Set(LxcStatus, "off");
            Set("sensor.synthetic_cpu", "17", "%"); Set("sensor.synthetic_ram", "43", "%"); Set("sensor.synthetic_bytes", "8", "GiB");
            Host = new(Data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: Ha); Host.Start(); Ha.Emit(); Ha.Baseline(); Pump();
        }
        public void Set(string id, string value, string? unit = null, int seconds = 0) => Ha.SetEntity(new(id, Origin.AddSeconds(seconds), value is not ("unknown" or "unavailable"), value,
            Details: new(Ha.Registry.Entities.GetValueOrDefault(id)?.Name ?? id, id.StartsWith("binary_sensor.", StringComparison.Ordinal) ? "running" : null, Origin, []) { Attributes = unit == null ? null : new Dictionary<string, string> { ["unit_of_measurement"] = unit } }));
        public EditorWindow Editor() { var editor = new EditorWindow(Host) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }; editor.Select(BarId); editor.Show(); Pump(); return editor; }
        public void Dispose() => Host.Dispose();
    }
    private static void InSystemDialog(Action open, Action<ProxmoxWindow> check)
    {
        Exception? error = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            var window = Application.Current.Windows.OfType<ProxmoxWindow>().Single();
            try { check(window); } catch (Exception ex) { error = ex; }
            finally { if (window.IsVisible) window.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        open(); if (error != null) throw new InvalidOperationException("Proxmox dialog test failed", error);
    }
    private static void ChooseSystem(ProxmoxWindow window, string device, string state)
    {
        var devices = Named<ComboBox>(window, "Dispositivo Proxmox"); devices.SelectedItem = devices.Items.Cast<ProxmoxCandidate>().Single(c => c.Device.Id == device);
        var states = Named<ComboBox>(window, "Estado Proxmox"); states.SelectedItem = states.Items.Cast<EntityChoice>().Single(c => c.Id == state); Pump();
    }
    private static WidgetInstance SystemWidget(string id) => new() { Type = WidgetCatalog.Proxmox, Settings = new() { ["entity_id"] = id } };
    private static void CheckProxmox()
    {
        Check("Proxmox editor adds one composite indicator per view and configures each selected guest expectation without creating rules", () =>
        {
            using var f = new SystemFixture(); var editor = f.Editor();
            try
            {
                Named<TextBox>(editor, "Nombre de barra").Text = "Borrador conservado";
                InSystemDialog(() => Click(editor, "Añadir monitorización Proxmox"), window =>
                {
                    ChooseSystem(window, "n", NodeStatus);
                    Assert(Named<ComboBox>(window, "Estado esperado Proxmox").SelectedIndex == 0);
                    var ram = Named<ComboBox>(window, "Candidatos métrica Proxmox Memory"); ram.SelectedItem = ram.Items.Cast<EntityChoice>().Single(c => c.Id == "sensor.synthetic_ram");
                    var rows = Named<ListBox>(window, "Sistemas Proxmox supervisados").Items.Cast<ProxmoxWindow.MemberChoice>().ToArray();
                    var vm = rows.Single(r => r.Sources.Any(source => source.Id == VmStatus));
                    Assert(vm.SelectedSource == null && vm.ExpectedIndex == 0); vm.Selected = true; vm.SelectedSource = vm.Sources.Single(source => source.Id == VmStatus); vm.ExpectedIndex = 1; vm.Delay = "1";
                    var lxc = rows.Single(r => r.Sources.Any(source => source.Id == LxcStatus)); lxc.Selected = true; lxc.ExpectedIndex = 2;
                    Named<TextBox>(window, "Texto compacto Proxmox").Text = "Mi resumen"; Click(window, "Guardar monitorización Proxmox");
                });
                Pump(); Assert(Named<TextBox>(editor, "Nombre de barra").Text == "Borrador conservado");
                Click(editor, "Guardar configuración de barras"); var bar = f.Host.Manager.Configuration.Bars.Single();
                Assert(bar.Compact.Single().Type == WidgetCatalog.Proxmox && bar.ExpandedWidgets.Single().Alias == "Mi resumen");
                Assert(bar.Compact.Single().Id != bar.ExpandedWidgets.Single().Id && f.Host.Manager.Configuration.NotificationRules.Count == 0);
                var profiles = f.Host.Manager.Configuration.HomeDevices;
                Assert(profiles.Single(p => p.EntityId == VmStatus) is { ExpectedState: ExpectedSystemState.Running, ConfirmationSeconds: 1 });
                Assert(profiles.Single(p => p.EntityId == LxcStatus).ExpectedState == ExpectedSystemState.Stopped && profiles.Single(p => p.EntityId == NodeStatus).Members.Count == 2);
                Assert(f.Ha.Actions == 0 && f.Ha.StartCount == 1);
                f.Host.Manager.Configuration.Bars[0].Expanded = true; f.Host.Manager.RefreshAll(); Pump(); Capture(f.Host.Windows.Single(), "proxmox-expanded.png");
            }
            finally { editor.Close(); }
        });
        Check("Proxmox manual selection reuses the hierarchical picker when registry metadata is absent", () =>
        {
            using var f = new SystemFixture(); f.Ha.Registry = EntityRegistryCatalog.Empty; f.Ha.Emit(); var widget = new WidgetInstance { Type = WidgetCatalog.Proxmox };
            InSystemDialog(() => new ProxmoxWindow(f.Host, widget) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }.ShowDialog(), window =>
            {
                Named<ComboBox>(window, "Tipo de sistema Proxmox").SelectedIndex = 1;
                Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                {
                    var picker = Application.Current.Windows.OfType<EntityPickerWindow>().Single(); Named<TextBox>(picker, "Buscar entidades").Text = VmStatus; Pump();
                    Named<ListBox>(picker, "Árbol de entidades").Items.Cast<EntityTreeRow>().Single(row => row.Node.Entity?.Id == VmStatus).Selected = true;
                    Click(picker, "Usar entidades seleccionadas");
                }, DispatcherPriority.ApplicationIdle);
                Click(window, "Elegir estado Proxmox"); Click(window, "Guardar monitorización Proxmox");
            });
            Assert(HomeAssistantWidgetSettings.GetIndicatorId(widget) == VmStatus && f.Host.Manager.Configuration.HomeDevices.Single().ExpectedState == ExpectedSystemState.InformOnly && f.Ha.Actions == 0);
        });
        Check("contextual Proxmox rules offer confirmed signals and dispatch once across peer bars after a local duration", () =>
        {
            using var f = new SystemFixture();
            Assert(f.Host.SaveDeviceProfile(new(VmStatus) { Kind = HomeDeviceKind.ProxmoxVm, ExpectedState = ExpectedSystemState.Running, ConfirmationSeconds = 1 }));
            var first = f.Host.Manager.Configuration.Bars.Single(); first.Compact = [SystemWidget(VmStatus)]; first.ExpandedWidgets = [SystemWidget(VmStatus)];
            f.Host.Manager.Create("Luces"); var second = f.Host.Manager.Configuration.Bars.Last(); second.Compact = [SystemWidget(VmStatus)]; f.Host.Manager.RefreshAll(); f.Ha.Baseline();
            var editor = f.Editor();
            try
            {
                InAlertDialog(() => Click(editor, "Vista compacta: avisos " + first.Compact[0].Id), window =>
                {
                    var triggers = Named<ComboBox>(window, "Condición del aviso");
                    Assert(triggers.Items.Cast<object>().All(item => Equals(item.GetType().GetProperty("Trigger")?.GetValue(item), EntityTrigger.Occurrence)));
                    var stop = triggers.Items.Cast<object>().Single(item => Equals(item.GetType().GetProperty("Signal")?.GetValue(item), ProxmoxSystems.UnexpectedStop));
                    Assert(!triggers.Items.Cast<object>().Any(item => Equals(item.GetType().GetProperty("Signal")?.GetValue(item), ProxmoxSystems.UnexpectedStart)));
                    triggers.SelectedItem = stop; SetAlertEnabled(window, true); Descendants<CheckBox>(window).Single(box => Equals(box.Content, "Parpadear")).IsChecked = true;
                    Click(window, "Guardar avisos de entidades");
                });
                var rule = f.Host.Manager.Configuration.NotificationRules.Single();
                var absentSound = rule with { Sound = new(NotificationSound.Custom, 1, Path.Combine(f.Data, "synthetic-no-sound.wav")) };
                Assert(f.Host.SaveNotificationSettings(true, [absentSound]));
                f.Set(VmStatus, "off", seconds: 1); Assert(f.Host.Notifications.ReadDevice(VmStatus)?.Observation.Occurrence == null);
                Pump(2300); Assert(f.Host.Notifications.ReadDevice(VmStatus)?.Observation.Occurrence?.Type == ProxmoxSystems.UnexpectedStop);
                f.Set(VmStatus, "off", seconds: 4); Pump(200);
                Assert(File.ReadAllLines(Path.Combine(f.Data, "errors.log")).Count(line => line.Contains("Aviso sonoro", StringComparison.Ordinal)) == 1);
                Assert(f.Ha.Actions == 0 && f.Host.Manager.Configuration.NotificationRules.Count == 1);
            }
            finally { editor.Close(); }
        });
        Check("Proxmox rendering exposes only valid metrics and reports HA loss without claiming a physical outage", () =>
        {
            using var f = new SystemFixture(); var profile = new HomeDeviceProfile(NodeStatus) { Kind = HomeDeviceKind.ProxmoxNode, Members = [VmStatus, LxcStatus], Links = new() { [DeviceRole.Cpu] = "sensor.synthetic_cpu", [DeviceRole.Memory] = "sensor.synthetic_ram" } };
            Assert(f.Host.SaveDeviceProfile(profile)); var bar = f.Host.Manager.Configuration.Bars.Single(); bar.Compact = [SystemWidget(NodeStatus)]; bar.ExpandedWidgets = [SystemWidget(NodeStatus)]; bar.Expanded = true; f.Host.Manager.RefreshAll(); Pump();
            Assert(Descendants<TextBlock>(f.Host.Windows.Single()).Any(t => t.Text == "CPU: 17 %"));
            f.Set("sensor.synthetic_cpu", "NaN", "%", 1); f.Ha.Connection = HomeAssistantConnectionState.Reconnecting; f.Ha.DisconnectFeed(); f.Ha.Emit(); Pump();
            var names = Descendants<Border>(f.Host.Windows.Single()).Select(AutomationProperties.GetName).Where(name => name.Contains("Conexión Home Assistant perdida", StringComparison.Ordinal)).ToArray();
            Assert(names.Length >= 1 && f.Ha.Actions == 0);
        });
        Check("Proxmox profiles preserve independent rules and sources after restart and reject an alternate primary for the same device", () =>
        {
            string data;
            using (var f = new SystemFixture())
            {
                data = f.Data; Assert(f.Host.SaveDeviceProfile(new(VmStatus) { Kind = HomeDeviceKind.ProxmoxVm, ExpectedState = ExpectedSystemState.Stopped }));
                Assert(f.Host.SaveNotificationSettings(true, [new() { EntityId = VmStatus, Trigger = EntityTrigger.Occurrence, OccurrenceType = ProxmoxSystems.UnexpectedStart, Blink = new() }]));
                var widget = new WidgetInstance { Type = WidgetCatalog.Proxmox };
                InSystemDialog(() => new ProxmoxWindow(f.Host, widget) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }.ShowDialog(), window =>
                {
                    ChooseSystem(window, "v", VmRaw); Click(window, "Guardar monitorización Proxmox");
                    Assert(window.IsVisible && !widget.Settings.ContainsKey("entity_id") && f.Host.Manager.Configuration.HomeDevices.Count == 1);
                    ChooseSystem(window, "v", VmStatus); Click(window, "Guardar monitorización Proxmox");
                });
                Assert(f.Host.Manager.Configuration.HomeDevices.Single().ExpectedState == ExpectedSystemState.Stopped);
                foreach (var bar in f.Host.Manager.Configuration.Bars.ToArray()) f.Host.Manager.Delete(bar.Id); f.Host.SaveNow();
            }
            using var restarted = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: new TestHomeAssistant()); restarted.Start();
            Assert(restarted.Manager.Configuration.Version == 6 && restarted.Manager.Configuration.Bars.Count == 0 && restarted.Manager.Configuration.NotificationRules.Single().EntityId == VmStatus
                && restarted.Manager.Configuration.HomeDevices.Single().ExpectedState == ExpectedSystemState.Stopped);
        });
        Check("invalid or failed Proxmox saves preserve profiles indicators rules and unrelated bar drafts", () =>
        {
            using var f = new SystemFixture(); var widget = new WidgetInstance { Type = WidgetCatalog.Proxmox };
            InSystemDialog(() => new ProxmoxWindow(f.Host, widget) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false }.ShowDialog(), window =>
            {
                ChooseSystem(window, "n", NodeStatus); Named<TextBox>(window, "Confirmación Proxmox segundos").Text = "0"; Click(window, "Guardar monitorización Proxmox");
                Assert(f.Host.Manager.Configuration.HomeDevices.Count == 0 && window.IsVisible);
                Named<TextBox>(window, "Confirmación Proxmox segundos").Text = "30";
                using var locked = new FileStream(Path.Combine(f.Data, "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Click(window, "Guardar monitorización Proxmox"); Assert(window.IsVisible && f.Host.Manager.Configuration.HomeDevices.Count == 0 && widget.Settings.Count == 0);
            });
            Assert(f.Ha.Actions == 0 && f.Host.Manager.Configuration.NotificationRules.Count == 0);
        });
        Check("Proxmox guest selection virtualizes a thousand registry-backed systems without actions or extra provider instances", () =>
        {
            using var f = new SystemFixture(); var entities = f.Ha.Registry.Entities.ToDictionary(pair => pair.Key, pair => pair.Value);
            var devices = f.Ha.Registry.Devices.ToDictionary(pair => pair.Key, pair => pair.Value);
            for (var i = 0; i < 1000; i++)
            {
                var id = "binary_sensor.synthetic_guest_" + i; var device = "bulk_" + i;
                entities[id] = new(id, null, device, "proxmoxve", "Sistema sintético " + i, "status"); devices[device] = new(device, null, "Sistema " + i, "n", i % 2 == 0 ? "QEMU" : "LXC");
            }
            f.Ha.Registry = f.Ha.Registry with { Entities = entities.ToImmutableDictionary(), Devices = devices.ToImmutableDictionary() }; f.Ha.Emit();
            var window = new ProxmoxWindow(f.Host, new() { Type = WidgetCatalog.Proxmox }) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            try
            {
                ChooseSystem(window, "n", NodeStatus); var list = Named<ListBox>(window, "Sistemas Proxmox supervisados"); Assert(list.Items.Count == 1002);
                list.BringIntoView(); list.ScrollIntoView(list.Items[list.Items.Count - 1]); Pump();
                Assert(Descendants<CheckBox>(list).Count() is > 0 and < 50 && f.Ha.StartCount == 1 && f.Ha.Actions == 0);
                Capture(window, "proxmox-configuration.png");
            }
            finally { window.Close(); }
            Assert(f.Host.Manager.Configuration.HomeDevices.Count == 0 && f.Host.Manager.Configuration.NotificationRules.Count == 0);
        });
    }
}
