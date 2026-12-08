using System.Collections.Immutable;
using DesktopWidgets.Core;

internal static class ProxmoxTests
{
    private const string Main = "binary_sensor.arbitrary_status", Cpu = "sensor.random_metric";
    private static readonly DateTimeOffset Origin = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Proxmox assertion failed"); }
    private static EntityObservation Observation(string id, string value, int seconds = 0, string? unit = null, string? deviceClass = null) =>
        new(id, Origin.AddSeconds(seconds), value is not ("unknown" or "unavailable"), value,
            Details: new(id, deviceClass, Origin.AddSeconds(seconds), []) { Attributes = unit == null ? null : new Dictionary<string, string> { ["unit_of_measurement"] = unit } });
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => Origin.AddSeconds(Seconds);
        public void Advance(int seconds) => Seconds += seconds;
    }
    private static HomeDeviceProfile Profile(ExpectedSystemState expected = ExpectedSystemState.Running) => new(Main)
    { Kind = HomeDeviceKind.ProxmoxVm, ExpectedState = expected, ConfirmationSeconds = 10, Links = new() { [DeviceRole.Cpu] = Cpu } };
    public static void Register(Action<string, Action> test, Func<string> path)
    {
        test("Proxmox discovery uses registry identity, model and explicit parent rather than names", () =>
        {
            var entities = new[] { new RegistryEntity(Main, null, "v", "proxmoxve", "Not a VM name", "status"),
                new RegistryEntity(Cpu, null, "v", "proxmoxve", "Not CPU", "vm_cpu"),
                new RegistryEntity("sensor.a", null, "n", "proxmoxve", "Random", "node_status"),
                new RegistryEntity("binary_sensor.b", null, "l", "proxmoxve", "Random", "status"),
                new RegistryEntity("sensor.proxmox_vm_103_cpu", null, "fake", "mqtt", "Proxmox VM CPU", "cpu_used") };
            var registry = new EntityRegistryCatalog { Entities = entities.ToImmutableDictionary(e => e.Id), Devices = new[] {
                new RegistryDevice("v", null, "A", "n", "QEMU"), new RegistryDevice("n", null, "B", Model: "CPU hardware"),
                new RegistryDevice("l", null, "C", "n", "LXC"), new RegistryDevice("fake", null, "D", Model: "VM") }.ToImmutableDictionary(d => d.Id) };
            var discovered = ProxmoxSystems.Discover(registry);
            Require(discovered.Count == 3 && discovered.Single(c => c.Device.Id == "v").Kind == HomeDeviceKind.ProxmoxVm);
            Require(discovered.Single(c => c.Device.Id == "n").Kind == HomeDeviceKind.ProxmoxNode && discovered.Single(c => c.Device.Id == "l").Kind == HomeDeviceKind.ProxmoxLxc);
            Require(ProxmoxSystems.MetricCandidates(discovered.Single(c => c.Device.Id == "v"), DeviceRole.Cpu).Single().Id == Cpu);
            Require(discovered.All(c => c.Entities.All(e => e.DeviceId == c.Device.Id)));
        });
        test("Proxmox metric semantics support official keys and observed custom keys without guessing ambiguous sources", () =>
        {
            var entries = new[] { new RegistryEntity(Main, null, "d", "proxmoxve", null, "status"),
                new RegistryEntity("sensor.raw", null, "d", "proxmoxve", null, "status_raw"),
                new RegistryEntity(Cpu, null, "d", "proxmoxve", null, "cpu_used"),
                new RegistryEntity("sensor.ram", null, "d", "proxmoxve", null, "memory_used"),
                new RegistryEntity("sensor.rampct", null, "d", "proxmoxve", null, "memory_used_perc"),
                new RegistryEntity("binary_sensor.agent", null, "d", "proxmoxve", null, "guest_agent"),
                new RegistryEntity("binary_sensor.backup", null, "d", "proxmoxve", null, "backup_running") };
            var candidate = new ProxmoxCandidate(new("d", null, "VM", Model: "QEMU"), HomeDeviceKind.ProxmoxVm, entries);
            var state = HomeAssistantViewState.Empty with { Entities = entries.ToImmutableDictionary(e => e.Id, e => Observation(e.Id, "on", deviceClass: "running")) };
            Require(ProxmoxSystems.StateCandidates(candidate, state).Count == 2);
            Require(ProxmoxSystems.MetricCandidates(candidate, DeviceRole.Memory).Count == 2);
            Require(ProxmoxSystems.MetricCandidates(candidate, DeviceRole.Cpu).Single().Id == Cpu);
            var official = candidate with { Entities = [new(Cpu, null, "d", "proxmoxve", "Anything", UniqueId: "opaque_entry_101_vm_cpu")] };
            Require(ProxmoxSystems.MetricCandidates(official, DeviceRole.Cpu).Single().Id == Cpu);
            Require(ProxmoxSystems.MetricCandidates(official with { Entities = [official.Entities[0] with { TranslationKey = "not_cpu" }] }, DeviceRole.Cpu).Count == 0);
        });
        test("system profiles preserve V6 and normalize kinds roles members delay and safe defaults", () =>
        {
            var profile = (Profile() with { ConfirmationSeconds = 0, ExpectedState = (ExpectedSystemState)999,
                Members = [Main, "binary_sensor.child", "binary_sensor.child", "button.power"], FractionMetrics = [DeviceRole.Cpu, DeviceRole.Cpu, DeviceRole.Error] }).Normalize()!;
            Require(profile.ConfirmationSeconds == 1 && profile.ExpectedState == ExpectedSystemState.InformOnly);
            Require(profile.Members.SequenceEqual(["binary_sensor.child"]) && profile.FractionMetrics.SequenceEqual([DeviceRole.Cpu]));
            Require(new HomeDeviceProfile(Main) { Kind = HomeDeviceKind.Washer }.Normalize() == null);
            Require(!HomeDeviceProjection.UsesWasher(Profile() with { EntityId = "sensor.status" }, Observation("sensor.status", "running")));
            var config = new AppConfiguration { HomeDevices = [profile], Bars = [], NotificationRules = [] };
            var store = new ConfigurationStore(path()); store.Save(config); var restored = store.Load().Configuration;
            Require(restored.Version == 6 && restored.HomeDevices.Single().Kind == HomeDeviceKind.ProxmoxVm && restored.NotificationRules.Count == 0);
            Require(restored.HomeDevices.Single().Links[DeviceRole.Cpu] == Cpu);
        });
        test("binary running sources do not invent paused or physical-down states and expectations are opt-in", () =>
        {
            Require(ProxmoxSystems.RunState(Observation(Main, "off"), HomeDeviceKind.ProxmoxVm) == SystemRunState.Stopped);
            Require(ProxmoxSystems.RunState(Observation(Main, "paused"), HomeDeviceKind.ProxmoxVm) == SystemRunState.Paused);
            Require(ProxmoxSystems.RunState(Observation(Main, "paused"), HomeDeviceKind.ProxmoxNode) == SystemRunState.Unknown);
            Require(ProxmoxSystems.Incident(Profile(ExpectedSystemState.InformOnly), SystemRunState.Stopped) == null);
            Require(ProxmoxSystems.Incident(Profile(ExpectedSystemState.Stopped), SystemRunState.Stopped) == null);
            Require(ProxmoxSystems.Incident(Profile(ExpectedSystemState.Stopped), SystemRunState.Running) == ProxmoxSystems.UnexpectedStart);
            Require(ProxmoxSystems.Incident(Profile(), SystemRunState.Unavailable) == ProxmoxSystems.Unavailable);
            Require(ProxmoxSystems.Incident(Profile() with { Kind = HomeDeviceKind.ProxmoxNode }, SystemRunState.Stopped) == ProxmoxSystems.NodeUnresponsive);
        });
        test("system metrics normalize only explicit percentages fractions durations timestamps and data units", () =>
        {
            Require(ProxmoxSystems.Metric(Observation(Cpu, "0.2", unit: "%"), DeviceRole.Cpu, false, Origin)!.Percent == 0.2);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "0.2"), DeviceRole.Cpu, false, Origin) == null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "0.2"), DeviceRole.Cpu, true, Origin)!.Percent == 20);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "20", unit: "%"), DeviceRole.Cpu, true, Origin) == null);
            foreach (var invalid in new[] { "NaN", "Infinity", "-1", "101", "n/a" }) Require(ProxmoxSystems.Metric(Observation(Cpu, invalid, unit: "%"), DeviceRole.Cpu, false, Origin) == null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "4", unit: "GiB"), DeviceRole.Memory, false, Origin) is { Percent: null, Text: "4 GiB" });
            Require(ProxmoxSystems.Metric(Observation(Cpu, "120", unit: "s"), DeviceRole.Uptime, false, Origin) != null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "120"), DeviceRole.Uptime, false, Origin) == null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, Origin.AddDays(-3).ToString("O"), deviceClass: "timestamp"), DeviceRole.Uptime, false, Origin) != null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, Origin.AddDays(3).ToString("O"), deviceClass: "timestamp"), DeviceRole.Uptime, false, Origin) == null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "unavailable"), DeviceRole.Memory, false, Origin) == null);
            Require(ProxmoxSystems.Metric(Observation(Cpu, "on", deviceClass: "problem"), DeviceRole.BackupStatus, false, Origin)!.Text == "Error de copia");
            Require(ProxmoxSystems.Metric(Observation(Cpu, "off", deviceClass: "running"), DeviceRole.BackupStatus, false, Origin)!.Text == "Sin copia en curso");
        });
        test("node display counts only selected systems and distinguishes unknown readings and HA loss", () =>
        {
            var node = Profile(ExpectedSystemState.InformOnly) with { Kind = HomeDeviceKind.ProxmoxNode, Members = ["binary_sensor.one", "binary_sensor.two", "binary_sensor.missing"] };
            var state = HomeAssistantViewState.Empty with { Connection = HomeAssistantConnectionState.Connected, Entities = new[] { Observation(Main, "on"), Observation("binary_sensor.one", "on"), Observation("binary_sensor.two", "off"), Observation(Cpu, "25", unit: "%"), Observation("binary_sensor.unselected", "on") }.ToImmutableDictionary(e => e.EntityId) };
            var widget = new WidgetInstance { Type = WidgetCatalog.Proxmox, Settings = new() { ["entity_id"] = Main } };
            var view = ProxmoxPresentation.Describe(state, widget, [node], Origin);
            Require(view.Compact.EndsWith("1/3 ?") && view.Members.Count == 3 && view.Tooltip.Contains("seleccionados"));
            var bar = new BarConfiguration { Compact = [widget], ExpandedWidgets = [widget] };
            Require(NotificationNavigation.Choices(state, [bar], bar.Id, NotificationScope.CurrentBar, [], true, false, [], "", profiles: [node]).Count == 4);
            var lost = ProxmoxPresentation.Describe(state with { Connection = HomeAssistantConnectionState.Reconnecting }, widget, [node], Origin);
            Require(lost.Status == "Conexión Home Assistant perdida" && lost.Metrics.Count == 0 && !lost.Tooltip.Contains("Servidor caído"));
        });
        test("unexpected stop confirms once after monotonic duration and recovery follows only a confirmed incident", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile()]);
            projection.Apply(new EntityBaseline([Observation(Main, "on"), Observation(Cpu, "10", unit: "%")]));
            Require(projection.Apply(new EntityUpdate(Observation(Main, "off", 1))).OfType<EntityUpdate>().All(feed => feed.Observation.Occurrence == null));
            clock.Advance(9); Require(projection.Tick().Count == 0);
            clock.Advance(1); var confirmed = projection.Tick().OfType<EntityUpdate>().Single().Observation;
            Require(confirmed.Occurrence?.Type == ProxmoxSystems.UnexpectedStop && confirmed.Occurrence.ConfirmedDeviceSignal);
            Require(projection.Tick().Count == 0);
            clock.Advance(1); var recovered = projection.Apply(new EntityUpdate(Observation(Main, "on", 11))).OfType<EntityUpdate>().Single().Observation;
            Require(recovered.Occurrence?.Type == ProxmoxSystems.Recovered);
        });
        test("brief incidents disappear without stop or recovery alerts and attributes never restart the confirmation clock", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile()]); projection.Apply(new EntityBaseline([Observation(Main, "on")]));
            projection.Apply(new EntityUpdate(Observation(Main, "off", 1))); clock.Advance(5);
            Require(projection.Apply(new EntityUpdate(Observation(Main, "on", 6))).OfType<EntityUpdate>().Single().Observation.Occurrence == null);
            clock.Advance(20); Require(projection.Tick().Count == 0);
            projection.Apply(new EntityUpdate(Observation(Main, "off", 26))); clock.Advance(6);
            projection.Apply(new EntityUpdate(Observation(Main, "off", 32))); clock.Advance(4);
            Require(projection.Tick().OfType<EntityUpdate>().Single().Observation.Occurrence?.Type == ProxmoxSystems.UnexpectedStop);
        });
        test("initial bad state and disconnected history establish silent baselines rather than fabricated incidents", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile()]);
            projection.Apply(new EntityBaseline([Observation(Main, "off")])); clock.Advance(100); Require(projection.Tick().Count == 0);
            Require(projection.Apply(new EntityUpdate(Observation(Main, "on", 101))).OfType<EntityUpdate>().Single().Observation.Occurrence == null);
            projection.Apply(new EntityUpdate(Observation(Main, "off", 102))); projection.Apply(new EntityFeedDisconnected()); clock.Advance(100);
            Require(projection.Tick().Count == 0); projection.Apply(new EntityBaseline([Observation(Main, "off", 202)])); clock.Advance(100); Require(projection.Tick().Count == 0);
            Require(projection.Apply(new EntityUpdate(Observation(Main, "on", 303))).OfType<EntityUpdate>().Single().Observation.Occurrence == null);
        });
        test("several metric changes and duplicated bars feed one global incident through the unchanged event engine", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile()]); var engine = new EntityEventEngine(clock);
            var rule = new NotificationRule { EntityId = Main, Trigger = EntityTrigger.Occurrence, OccurrenceType = ProxmoxSystems.UnexpectedStop, Blink = new() };
            engine.ReplaceRules([rule, rule], true);
            foreach (var feed in projection.Apply(new EntityBaseline([Observation(Main, "on"), Observation(Cpu, "20", unit: "%")]))) engine.Process(feed);
            foreach (var feed in projection.Apply(new EntityUpdate(Observation(Main, "off", 1)))) Require(engine.Process(feed).Count == 0);
            foreach (var feed in projection.Apply(new EntityUpdate(Observation(Cpu, "21", 2, "%")))) Require(engine.Process(feed).Count == 0);
            clock.Advance(10); Require(projection.Tick().SelectMany(engine.Process).Single() == rule);
            Require(projection.Tick().Count == 0);
            foreach (var feed in projection.Apply(new EntityUpdate(Observation(Cpu, "22", 12, "%")))) Require(engine.Process(feed).Count == 0);
        });
        test("system availability confirms separately from node-off evidence and unknown never reports recovery", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile() with { Kind = HomeDeviceKind.ProxmoxNode }]);
            projection.Apply(new EntityBaseline([Observation(Main, "on")])); projection.Apply(new EntityUpdate(Observation(Main, "unavailable", 1))); clock.Advance(10);
            Require(projection.Tick().OfType<EntityUpdate>().Single().Observation.Occurrence?.Type == ProxmoxSystems.Unavailable);
            Require(projection.Apply(new EntityUpdate(Observation(Main, "unknown", 11))).OfType<EntityUpdate>().Single().Observation.Occurrence == null);
            Require(projection.Apply(new EntityUpdate(Observation(Main, "on", 12))).OfType<EntityUpdate>().Single().Observation.Occurrence?.Type == ProxmoxSystems.Recovered);
        });
        test("changing profiles rebaselines quietly and removes obsolete metric dependencies", () =>
        {
            var clock = new Clock(); var projection = new HomeDeviceProjection(clock); projection.ReplaceProfiles([Profile()]);
            projection.Apply(new EntityBaseline([Observation(Main, "on"), Observation(Cpu, "20", unit: "%")]));
            projection.Apply(new EntityUpdate(Observation(Main, "off", 1)));
            Require(projection.ReplaceProfiles([Profile(ExpectedSystemState.InformOnly) with { Links = [] }]) is EntityBaseline);
            clock.Advance(20); Require(projection.Tick().Count == 0);
            Require(projection.Apply(new EntityUpdate(Observation(Cpu, "25", 21, "%"))).Count == 1);
        });
    }
}
