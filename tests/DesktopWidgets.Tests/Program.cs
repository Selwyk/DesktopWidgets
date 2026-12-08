using System.Text.Json;
using DesktopWidgets.Core;

var tests = new List<(string, Action)>();
var root = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/core-tests"); Directory.CreateDirectory(root);
void Test(string name, Action run) => tests.Add((name, run));
void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}"); }
void True(bool value) { if (!value) throw new Exception("Expected true"); }
void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
string PathForTest() => Path.Combine(root, Guid.NewGuid().ToString("N"), "settings.json");

Test("default audio and explicit Home Assistant selection", () =>
{
    Equal(2, BarTemplates.Create("Audio").Compact.Count);
    Equal(0, BarTemplates.Create("Luces").Compact.Count);
    Equal(3, WidgetCatalog.All.Count(w => w.ProviderId == "audio"));
    True(new[] { WidgetCatalog.Light, WidgetCatalog.LightCount, WidgetCatalog.ConnectionStatus, WidgetCatalog.HomeEntity }
        .All(WidgetCatalog.IsHomeAssistant));
});
Test("independent view instances", () => { var bar = BarTemplates.Create("Audio"); bar.Compact[0].Alias = "Salida"; Equal("", bar.ExpandedWidgets[0].Alias); True(bar.Compact[0].Id != bar.ExpandedWidgets[0].Id); });
Test("configuration roundtrip preserves order alias geometry visibility", () =>
{
    var path = PathForTest(); var config = AppConfiguration.Default(); var b = config.Bars[0];
    b.ExpandedWidgets.Reverse(); b.ExpandedWidgets[0].Alias = "Micro estudio"; b.Compact = [new() { Type = WidgetCatalog.Device }];
    b.X = -1920; b.Y = 400; b.Monitor = "DISPLAY2"; b.Scale = UiScale.Large; b.Orientation = BarOrientation.Vertical; b.IsOpen = false;
    new ConfigurationStore(path).Save(config); var loaded = new ConfigurationStore(path).Load().Configuration.Bars[0];
    Equal(b.Id, loaded.Id); Equal("Micro estudio", loaded.ExpandedWidgets[0].Alias); Equal(WidgetCatalog.Device, loaded.Compact[0].Type);
    Equal(WidgetCatalog.Microphone, loaded.ExpandedWidgets[0].Type); Equal(-1920d, loaded.X); Equal(UiScale.Large, loaded.Scale); True(!loaded.IsOpen);
});
Test("atomic replace writes previous valid backup", () => { var path = PathForTest(); var store = new ConfigurationStore(path); var c = AppConfiguration.Default(); store.Save(c); c.Bars[0].Name = "Segundo"; store.Save(c); True(File.Exists(path + ".bak")); Equal("Audio", JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(path + ".bak"), ConfigurationJson.Options)!.Bars[0].Name); Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp-*").Length); });
Test("corrupt primary recovers backup and preserves original", () =>
{
    var path = PathForTest(); var store = new ConfigurationStore(path); var c = AppConfiguration.Default(); c.Bars[0].Name = "Copia"; store.Save(c); c.Bars[0].Name = "Nueva"; store.Save(c);
    File.WriteAllText(path, "{bad"); var result = store.Load(); Equal("Copia", result.Configuration.Bars[0].Name); True(result.Warning != null); True(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.corrupt-*").Length == 1);
    store.Save(result.Configuration); Equal("Copia", new ConfigurationStore(path).Load().Configuration.Bars[0].Name); True(File.ReadAllText(path + ".bak").Contains("Copia"));
});
Test("corrupt without backup creates recoverable default", () => { var path = PathForTest(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "null"); var r = new ConfigurationStore(path).Load(); Equal(1, r.Configuration.Bars.Count); True(r.Warning != null); });
Test("invalid version types recover safely", () => { foreach (var json in new[] { "{\"Version\":\"bad\"}", "{\"Version\":-1}", "[]" }) { var path = PathForTest(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, json); True(new ConfigurationStore(path).Load().Warning != null); } });
Test("future version read only preserves bytes", () => { var path = PathForTest(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); const string json = "{\"Version\":99,\"Bars\":[]}"; File.WriteAllText(path, json); var store = new ConfigurationStore(path); True(store.Load().ReadOnly); Throws<InvalidOperationException>(() => store.Save(AppConfiguration.Default())); Equal(json, File.ReadAllText(path)); });
Test("v0 migration copies legacy widgets independently", () => { var path = PathForTest(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "{\"bars\":[{\"Name\":\"Legacy\",\"Widgets\":[{\"Type\":\"audio.output.volume\",\"Alias\":\"v0\"}]}]}"); var c = new ConfigurationStore(path).Load().Configuration; Equal(AppConfiguration.CurrentVersion, c.Version); Equal("v0", c.Bars[0].Compact[0].Alias); c.Bars[0].Compact[0].Alias = "cambio"; Equal("v0", c.Bars[0].ExpandedWidgets[0].Alias); });
Test("write failure keeps previous data", () => { var path = PathForTest(); var store = new ConfigurationStore(path); store.Save(AppConfiguration.Default()); var before = File.ReadAllText(path); using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Throws<IOException>(() => store.Save(AppConfiguration.Default())); Equal(before, File.ReadAllText(path)); });
Test("empty config means zero bars not forced mother window", () => { var path = PathForTest(); var store = new ConfigurationStore(path); store.Save(new()); Equal(0, store.Load().Configuration.Bars.Count); });
Test("normalize duplicate IDs invalid coordinates null lists", () => { var b = BarTemplates.Create("Audio"); var other = b.Clone(); b.X = double.NaN; b.Y = double.PositiveInfinity; b.Compact = null!; b.Orientation = (BarOrientation)55; var c = new AppConfiguration { Bars = [b, other] }; c.Normalize(); True(c.Bars[0].Id != c.Bars[1].Id); Equal(null, b.X); Equal(null, b.Y); Equal(0, b.Compact.Count); Equal(BarOrientation.Horizontal, b.Orientation); });
Test("normalize unknown module preserved with settings", () => { var c = AppConfiguration.Default(); c.Bars[0].Compact = [new() { Type = "future.widget", Settings = new() { ["entity_id"] = "light.desk" } }]; c.Normalize(); Equal("light.desk", c.Bars[0].Compact[0].Settings["entity_id"]); });
Test("clone does not share settings lists", () => { var b = BarTemplates.Create("Audio"); b.Compact[0].Settings["x"] = "original"; var clone = b.Clone(); clone.Compact[0].Settings["x"] = "other"; Equal("original", b.Compact[0].Settings["x"]); });
Test("oversized configurations rejected", () => { var c = new AppConfiguration { Bars = Enumerable.Range(0, 101).Select(_ => new BarConfiguration()).ToList() }; Throws<InvalidDataException>(c.Normalize); });
Test("two peer windows close reopen deduplicate", () =>
{
    var config = new AppConfiguration { Bars = [BarTemplates.Create("Audio"), BarTemplates.Create("Luces")] }; var created = new List<FakeWindow>();
    var manager = new BarManager(config, b => { var w = new FakeWindow(b.Id); created.Add(w); return w; }); manager.Restore(); Equal(2, manager.OpenCount);
    manager.Close(config.Bars[0].Id); Equal(1, manager.OpenCount); True(config.Bars[1].IsOpen);
    var reopened = manager.Open(config.Bars[0].Id); Equal(reopened, manager.Open(config.Bars[0].Id)); Equal(3, created.Count); Equal(1, ((FakeWindow)reopened).FocusCount);
});
Test("shutdown retains open flags and releases subscriptions", () => { var config = AppConfiguration.Default(); var w = new FakeWindow(config.Bars[0].Id); var manager = new BarManager(config, _ => w); manager.Restore(); manager.Shutdown(); True(config.Bars[0].IsOpen); Equal(0, manager.OpenCount); Equal(0, w.SubscriberCount); });
Test("close all leaves manager able to reopen", () => { var c = AppConfiguration.Default(); var m = new BarManager(c, b => new FakeWindow(b.Id)); m.Restore(); m.Close(c.Bars[0].Id); Equal(0, m.OpenCount); m.Open(c.Bars[0].Id); Equal(1, m.OpenCount); });
Test("update preserves current geometry and refreshes peer", () => { var c = AppConfiguration.Default(); var w = new FakeWindow(c.Bars[0].Id); var m = new BarManager(c, _ => w); m.Restore(); var draft = c.Bars[0].Clone(); c.Bars[0].X = 800; draft.Name = "Changed"; m.Update(draft); Equal(800d, c.Bars[0].X); Equal(1, w.RefreshCount); Equal("Changed", c.Bars[0].Name); });
Test("create unique names delete only target", () => { var c = AppConfiguration.Default(); var m = new BarManager(c, b => new FakeWindow(b.Id)); var added = m.Create("Audio"); Equal("Audio 2", added.Name); m.Delete(added.Id); Equal(1, c.Bars.Count); });
Test("opening failure cleans lifecycle", () => { var c = AppConfiguration.Default(); var w = new FakeWindow(c.Bars[0].Id) { ThrowOnShow = true }; var m = new BarManager(c, _ => w); Throws<InvalidOperationException>(() => m.Restore()); Equal(0, m.OpenCount); Equal(0, w.SubscriberCount); });
Test("monitor removed clamps offscreen rectangle", () => { var r = Placement.Clamp(-3000, 9000, 300, 400, "gone", [new("primary", new(0, 0, 1920, 1040))]); Equal(0d, r.X); Equal(640d, r.Y); });
Test("negative monitor retained and expansion goes upward", () => { var r = Placement.Clamp(-1700, 1000, 300, 200, "left", [new("left", new(-1920, 0, 1920, 1080), 1.5)]); Equal(-1700d, r.X); Equal(880d, r.Y); });
Test("large content bounded to work area", () => { var r = Placement.Clamp(null, null, 5000, 5000, "", [new("small", new(0, 0, 800, 600))]); Equal(new DesktopRect(0, 0, 800, 600), r); });
Test("monitor name changed finds coordinate monitor", () => { var r = Placement.Clamp(2000, 300, 350, 100, "old", [new("one", new(0, 0, 1920, 1080)), new("renamed", new(1920, 0, 1920, 1080), 2)]); Equal(2000d, r.X); });
Test("audio start once state shared by two observers", () => { using var backend = new FakeAudio(); using var provider = new AudioProvider(backend); var a = 0; var b = 0; provider.Changed += () => a++; provider.Changed += () => b++; provider.Start(); provider.Start(); backend.Emit(45, false); Equal(1, backend.StartCount); Equal(1, a); Equal(1, b); Equal(45, provider.State.Output.Volume); });
Test("audio volume clamped and mute uses endpoint state", () => { using var backend = new FakeAudio(); using var p = new AudioProvider(backend); backend.Emit(55, false); p.SetVolume(150); Equal(100, backend.LastVolume); p.ToggleMute(); Equal(true, backend.LastMute); });
Test("audio unavailable suppresses controls and keeps unknown", () => { using var backend = new FakeAudio(); using var p = new AudioProvider(backend); backend.EmitMissing(); p.ToggleMute(); p.SetVolume(40); Equal(-1, backend.LastVolume); Equal(null, p.State.Input.Muted); });
Test("audio dispose unsubscribes and rejects new actions", () => { var backend = new FakeAudio(); var p = new AudioProvider(backend); p.Dispose(); Equal(0, backend.SubscriberCount); True(backend.Disposed); Throws<ObjectDisposedException>(() => p.SetVolume(4)); });
Test("HA only light domain accepted", () => { True(HomeAssistantContract.IsLight("light.desk")); True(!HomeAssistantContract.IsLight("switch.desk")); True(!HomeAssistantContract.IsLight("light.")); True(!HomeAssistantContract.IsLight("Light.desk")); });
Test("v1 migration preserves IDs lists positions and immutable rollback", () =>
{
    var path = PathForTest(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var original = AppConfiguration.Default(); original.Version = 1; var b = original.Bars[0]; b.X = -1500; b.Y = 125; b.Compact[0].Alias = "Mesa"; b.ExpandedWidgets.Reverse();
    var bytes = JsonSerializer.Serialize(original, ConfigurationJson.Options); File.WriteAllText(path, bytes);
    var store = new ConfigurationStore(path); var migrated = store.Load().Configuration;
    Equal(AppConfiguration.CurrentVersion, migrated.Version); Equal(b.Id, migrated.Bars[0].Id); Equal(b.Compact[0].Id, migrated.Bars[0].Compact[0].Id); Equal(-1500d, migrated.Bars[0].X); Equal("Mesa", migrated.Bars[0].Compact[0].Alias); Equal(WidgetCatalog.Microphone, migrated.Bars[0].ExpandedWidgets[0].Type);
    store.Save(migrated); store.Save(migrated);
    var backups = Directory.GetFiles(Path.GetDirectoryName(path)!, "*.v1-*.bak"); Equal(1, backups.Length); Equal(bytes, File.ReadAllText(backups[0]));
});
Test("HA address rejects embedded credentials queries and foreign schemes", () =>
{
    foreach (var url in new[] { "file:///foo", "https://user:secret@ha.local", "http://ha.local/?token=x", "http://ha.local/#token", "invalid" }) Throws<ArgumentException>(() => HomeAssistantAddress.Parse(url));
    var server = HomeAssistantAddress.Parse("https://ha.local:8123/base"); Equal("https://ha.local:8123/base/", server.AbsoluteUri); Equal("wss://ha.local:8123/base/api/websocket", HomeAssistantAddress.WebSocket(server).AbsoluteUri);
});
Test("HA selection presentation actions and v2 settings roundtrip", () =>
{
    var path = PathForTest(); var c = AppConfiguration.Default(); c.HomeAssistant = new() { ServerUrl = "http://ha.local:8123/", Enabled = true };
    var light = new WidgetInstance { Type = WidgetCatalog.Light, Alias = "Mesa", Presentation = WidgetPresentation.IconOnly, Settings = new() { ["entity_id"] = "light.desk" } };
    var count = new WidgetInstance { Type = WidgetCatalog.LightCount, Presentation = WidgetPresentation.ValueOnly }; HomeAssistantWidgetSettings.SetLightIds(count, ["light.desk", "light.sofa", "light.desk"]);
    True(!HomeAssistantWidgetSettings.CanToggleOnClick(light)); Equal(WidgetPresentation.IconOnly, WidgetCatalog.ResolvePresentation(new() { Type = WidgetCatalog.Light }));
    c.Bars[0].Compact.Add(light); c.Bars[0].Compact.Add(count); new ConfigurationStore(path).Save(c);
    var result = new ConfigurationStore(path).Load().Configuration; Equal(WidgetPresentation.IconOnly, result.Bars[0].Compact[2].Presentation); Equal("light.desk", HomeAssistantWidgetSettings.GetLightId(result.Bars[0].Compact[2])); Equal(2, HomeAssistantWidgetSettings.GetLightIds(result.Bars[0].Compact[3]).Count);
    True(!File.ReadAllText(path).Contains("access_token"));
});
Test("HA malformed selected IDs and unknown disconnected state stay honest", () =>
{
    var widget = new WidgetInstance { Type = WidgetCatalog.LightCount, Settings = new() { ["entity_ids"] = "invalid" } }; Equal(0, HomeAssistantWidgetSettings.GetLightIds(widget).Count);
    widget.Settings["entity_ids"] = "[null,\"switch.x\",\"light.desk\",\"light.desk\"]"; Equal(1, HomeAssistantWidgetSettings.GetLightIds(widget).Count);
    var lights = new Dictionary<string, HomeAssistantLight> { ["light.desk"] = new("light.desk", "Escritorio", LightPowerState.On, 50, true, DateTimeOffset.UtcNow) };
    var state = new HomeAssistantViewState(HomeAssistantConnectionState.Connected, lights, new Dictionary<string, LightOperation>()); Equal("1/1", HomeAssistantPresentation.CountText(state, widget));
    state = state with { Connection = HomeAssistantConnectionState.Reconnecting }; Equal("?/1", HomeAssistantPresentation.CountText(state, widget));
    var lightWidget = new WidgetInstance { Type = WidgetCatalog.Light, Alias = "Mesa", Settings = new() { ["entity_id"] = "light.desk" } }; var view = HomeAssistantPresentation.Light(state, lightWidget);
    Equal(LightPowerState.Unknown, view.Power); True(!view.CanControl); True(HomeAssistantPresentation.LightTooltip(state, lightWidget).Contains("Escritorio"));
});

Test("microphone input action preserves output and waits for confirmed state", () =>
{
    using var backend = new FakeAudio();
    using var provider = new AudioProvider(backend);
    backend.Emit(55, false);
    provider.ToggleMicrophoneMute();
    Equal(1, backend.InputToggles);
    Equal(false, provider.State.Input.Muted);
    Equal(null, backend.LastMute);
    backend.EmitInput(new(Availability.Available, "Input", Muted: true, MuteControlSupported: false));
    provider.ToggleMicrophoneMute();
    Equal(1, backend.InputToggles);
    Equal(true, provider.State.Input.Muted);
    backend.EmitMissing();
    provider.ToggleMicrophoneMute();
    Equal(1, backend.InputToggles);
});

Test("v2 upgrades atomically with no rules and a byte-identical rollback", () =>
{
    var path = PathForTest();
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    const string legacy = """
        {
          "Version": 2,
          "HomeAssistant": { "ServerUrl": "http://localhost:8123/", "Enabled": true },
          "Bars": [{ "Id": "F310A072-85AA-4C3C-A002-829FB46C3856", "Name": "Luces", "X": -220, "Y": 340,
                     "Compact": [{ "Id": "0CF884F2-C199-466B-8063-8B343060A4F5", "Type": "HomeAssistant.Light",
                                   "Alias": "Entrada", "Presentation": "IconOnly", "Settings": { "entity_id": "light.desk", "click_action": "toggle" } }] }]
        }
        """;
    File.WriteAllText(path, legacy);
    var store = new ConfigurationStore(path);
    var configuration = store.Load().Configuration;
    Equal(AppConfiguration.CurrentVersion, configuration.Version);
    Equal(0, configuration.NotificationRules.Count);
    Equal("http://localhost:8123/", configuration.HomeAssistant.ServerUrl);
    Equal(-220d, configuration.Bars.Single().X);
    var widget = configuration.Bars.Single().Compact.Single();
    Equal(Guid.Parse("0CF884F2-C199-466B-8063-8B343060A4F5"), widget.Id);
    Equal("Entrada", widget.Alias);
    True(HomeAssistantWidgetSettings.CanToggleOnClick(widget));

    var rule = new NotificationRule
    {
        EntityId = "light.desk", Trigger = EntityTrigger.Enter, To = "on",
        Sound = new(NotificationSound.Custom, 28, @"C:\synthetic\chime.mp3"),
        Blink = new(700, 400, "#123456"), CooldownSeconds = 22
    };
    configuration.NotificationsEnabled = false;
    configuration.NotificationRules = [rule];
    store.Save(configuration);
    store.Save(configuration);
    var loaded = store.Load().Configuration;
    Equal(false, loaded.NotificationsEnabled);
    Equal(rule, loaded.NotificationRules.Single());
    Equal(legacy, File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(path)!, "settings.json.v2-*.bak").Single()));
    Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp-*").Length);
});

Test("rule normalization bounds persisted controls and deduplicates identical conditions", () =>
{
    var config = new AppConfiguration
    {
        NotificationRules =
        [
            new() { EntityId = "light.desk", Sound = new((NotificationSound)90, 183), Blink = new(-1, 40, "invalid"), CooldownSeconds = -5 },
            new() { EntityId = "light.desk", Enabled = false },
            new() { EntityId = " " },
            null!
        ]
    };
    config.Normalize();
    var normalized = config.NotificationRules.Single();
    Equal(NotificationSound.Off, normalized.Sound.Source);
    Equal(100, normalized.Sound.Volume);
    Equal(1, normalized.CooldownSeconds);
    Equal(new BlinkEffect(500, 400), normalized.Blink);
});

Test("event rules match transition enter and leave on a non-light domain", () =>
{
    var time = DateTimeOffset.UnixEpoch;
    foreach (var (trigger, from, to) in new[]
    {
        (EntityTrigger.Transition, null, null), (EntityTrigger.Transition, "idle", "playing"),
        (EntityTrigger.Enter, null, "playing"), (EntityTrigger.Leave, "idle", null),
    })
    {
        var rule = new NotificationRule { EntityId = "media_player.test", Trigger = trigger, From = from, To = to, Blink = new() };
        var engine = new EntityEventEngine();
        engine.ReplaceRules([rule], true);
        Equal(0, engine.Process(new EntityUpdate(new(rule.EntityId, time, true, "playing"))).Count);
        Equal(0, engine.Process(new EntityBaseline([new(rule.EntityId, time, true, "idle")])).Count);
        Equal(0, engine.Process(new EntityUpdate(new(rule.EntityId, time.AddSeconds(1), true, "idle"))).Count);
        Equal(rule, engine.Process(new EntityUpdate(new(rule.EntityId, time.AddSeconds(2), true, "playing"))).Single());
    }
});

Test("nonfunctional state changes only match explicit availability rules", () =>
{
    var time = DateTimeOffset.UnixEpoch;
    const string id = "light.desk";
    var rule = new NotificationRule { EntityId = id, Blink = new() };
    var clock = new ManualClock();
    var engine = new EntityEventEngine(clock);
    engine.ReplaceRules([rule], true);
    engine.Process(new EntityBaseline([new(id, time, true, "on")]));
    Equal(0, engine.Process(new EntityUpdate(new(id, time.AddSeconds(1), true, "unknown"))).Count);
    Equal(0, engine.Process(new EntityUpdate(new(id, time.AddSeconds(2), true, "off"))).Count);
    var lost = rule with { Trigger = EntityTrigger.AvailabilityLost };
    engine.ReplaceRules([lost], true);
    Equal(lost, engine.Process(new EntityUpdate(new(id, time.AddSeconds(3), false, "unavailable"))).Single());
    Equal(0, engine.Process(new EntityUpdate(new(id, time.AddSeconds(4), false, "unknown"))).Count);
    var restored = rule with { Trigger = EntityTrigger.AvailabilityRestored };
    engine.ReplaceRules([restored], true);
    clock.Advance(6);
    Equal(restored, engine.Process(new EntityUpdate(new(id, time.AddSeconds(5), true, "on"))).Single());
});

Test("reconnect and duplicates stay silent and cooldown tracks intervening states", () =>
{
    var clock = new ManualClock();
    var engine = new EntityEventEngine(clock);
    var time = DateTimeOffset.UnixEpoch;
    const string id = "light.desk";
    var rule = new NotificationRule { EntityId = id, Blink = new(), CooldownSeconds = 5 };
    EntityObservation State(int second, string value) => new(id, time.AddSeconds(second), true, value);
    engine.ReplaceRules([rule, rule], true);
    Equal(0, engine.Process(new EntityBaseline([State(0, "off")])).Count);
    Equal(rule, engine.Process(new EntityUpdate(State(1, "on"))).Single());
    Equal(0, engine.Process(new EntityUpdate(State(1, "on"))).Count);
    Equal(0, engine.Process(new EntityUpdate(State(2, "off"))).Count);
    clock.Advance(5);
    Equal(0, engine.Process(new EntityUpdate(State(1, "on"))).Count);
    Equal(0, engine.Process(new EntityUpdate(State(3, "off"))).Count);
    Equal(rule, engine.Process(new EntityUpdate(State(4, "on"))).Single());
    Equal(0, engine.Process(new EntityFeedDisconnected()).Count);
    Equal(0, engine.Process(new EntityUpdate(State(5, "off"))).Count);
    Equal(0, engine.Process(new EntityBaseline([State(6, "off")])).Count);
    Equal(0, engine.Process(new EntityUpdate(State(5, "on"))).Count);
    Equal(0, engine.Process(new EntityUpdate(State(7, "on"))).Count);
    clock.Advance(5);
    Equal(rule, engine.Process(new EntityUpdate(State(8, "off"))).Single());
    engine.ReplaceRules([rule], false);
    clock.Advance(5);
    Equal(0, engine.Process(new EntityUpdate(State(9, "on"))).Count);
});

Test("point occurrences use identity and type even when consecutive types repeat", () =>
{
    var time = DateTimeOffset.UnixEpoch;
    const string id = "event.door";
    var rule = new NotificationRule { EntityId = id, Trigger = EntityTrigger.Occurrence, OccurrenceType = "press", Blink = new(), CooldownSeconds = 1 };
    var clock = new ManualClock();
    var engine = new EntityEventEngine(clock);
    EntityObservation Point(int at, int fired, string type = "press") => new(id, time.AddSeconds(at), true, Occurrence: new(time.AddSeconds(fired), type));
    engine.ReplaceRules([rule], true);
    Equal(0, engine.Process(new EntityBaseline([Point(0, 0)])).Count);
    Equal(0, engine.Process(new EntityUpdate(Point(1, 0))).Count);
    Equal(rule, engine.Process(new EntityUpdate(Point(2, 2))).Single());
    clock.Advance(1);
    Equal(0, engine.Process(new EntityUpdate(Point(3, 3, "hold"))).Count);
    Equal(rule, engine.Process(new EntityUpdate(Point(4, 4))).Single());
    clock.Advance(1);
    Equal(0, engine.Process(new EntityUpdate(new(id, time.AddSeconds(5), false))).Count);
    Equal(0, engine.Process(new EntityUpdate(Point(6, 4))).Count);
    Equal(rule, engine.Process(new EntityUpdate(Point(7, 7))).Single());
    engine.Process(new EntityFeedDisconnected());
    Equal(0, engine.Process(new EntityBaseline([Point(9, 8)])).Count);
    clock.Advance(1);
    Equal(0, engine.Process(new EntityUpdate(Point(10, 8))).Count);
    Equal(rule, engine.Process(new EntityUpdate(Point(11, 11))).Single());
});

Test("entity catalog searches friendly names and IDs and scopes the supported domains", () =>
{
    var now = DateTimeOffset.UtcNow;
    var state = HomeAssistantViewState.Empty with { Entities = new Dictionary<string, EntityObservation>
    {
        ["binary_sensor.sample_contact"] = new("binary_sensor.sample_contact", now, true, "off", Details: new("Entrada de prueba", "door", now, [])),
        ["alarm_control_panel.sample_panel"] = new("alarm_control_panel.sample_panel", now, false, "unavailable"),
        ["switch.sample_other"] = new("switch.sample_other", now, true, "25")
    } };
    Equal("binary_sensor.sample_contact", HomeEntityCatalog.Search(state, [], [EntityDomain.BinarySensor], "entrada").Single().Id);
    Equal("Entrada de prueba · binary_sensor.sample_contact", HomeEntityCatalog.Search(state, [], [EntityDomain.BinarySensor], "sample_contact").Single().Label);
    Equal(0, HomeEntityCatalog.Search(state, [], [EntityDomain.Alarm], "entrada").Count);
    Equal(3, HomeEntityCatalog.Search(state, ["event.saved", "button.invalid", "event.bad/path"], Enum.GetValues<EntityDomain>(), "").Count);
});

Test("alarm presentation distinguishes all alarm modes, trigger, unknown and offline", () =>
{
    const string id = "alarm_control_panel.sample_panel";
    var now = DateTimeOffset.UtcNow;
    var widget = new WidgetInstance { Type = WidgetCatalog.HomeEntity, Settings = new() { ["entity_id"] = id } };
    var states = new Dictionary<string, EntityObservation>();
    var view = HomeAssistantViewState.Empty with { Connection = HomeAssistantConnectionState.Connected, Entities = states };
    var supported = EntityPresentation.KnownStates(EntityDomain.Alarm, null);
    Equal(10, supported.Count);
    foreach (var choice in supported)
    {
        states[id] = new(id, now, true, choice.Value);
        var display = EntityPresentation.Describe(view, widget);
        Equal(choice.Label, display.State);
        Equal(choice.Value == "triggered" ? EntityIcon.Alarm : EntityIcon.Shield, display.Icon);
    }
    states[id] = new(id, now, false, "unknown");
    Equal("Estado desconocido", EntityPresentation.Describe(view, widget).State);
    states[id] = new(id, now, false, "unavailable");
    Equal("No disponible", EntityPresentation.Describe(view, widget).State);
    states[id] = new(id, now, true, "disarmed");
    Equal(EntityIcon.Unknown, EntityPresentation.Describe(view with { Connection = HomeAssistantConnectionState.Reconnecting }, widget).Icon);
});

Test("binary and event presentation uses class and the right timestamps", () =>
{
    var now = DateTimeOffset.UtcNow;
    var states = new Dictionary<string, EntityObservation>();
    var view = HomeAssistantViewState.Empty with { Connection = HomeAssistantConnectionState.Connected, Entities = states };
    var widget = new WidgetInstance { Type = WidgetCatalog.HomeEntity, Settings = new() { ["entity_id"] = "binary_sensor.contact" } };
    widget.Settings[EntityPresentation.InactiveColorSetting] = "#11AB22";
    var door = new EntityObservation("binary_sensor.contact", now, true, "off", Details: new("Entrada", "door", now.AddMinutes(-135), []));
    states[door.EntityId] = door;
    var display = EntityPresentation.Describe(view, widget);
    Equal("Cerrada", display.State); Equal(EntityIcon.DoorClosed, display.Icon); Equal("#11AB22", display.Color);
    True(display.Tooltip(door.EntityId, now).Contains("hace 2 h 15 min"));
    states[door.EntityId] = door with { Value = "on" };
    Equal(EntityIcon.DoorOpen, EntityPresentation.Describe(view, widget).Icon);
    states[door.EntityId] = door with { Value = "on", Details = door.Details! with { DeviceClass = "lock", ChangedAt = null } };
    display = EntityPresentation.Describe(view, widget);
    Equal("Desbloqueado", display.State); True(display.Tooltip(door.EntityId, now).Contains("Fecha desconocida"));
    const string bell = "event.sample_bell";
    widget.Settings["entity_id"] = bell;
    states[bell] = new(bell, now, true, Occurrence: new(now.AddMinutes(-10), "ring"), Details: new("Avisador", "doorbell", now.AddMinutes(1), ["ring"]));
    var tooltip = EntityPresentation.Describe(view, widget).Tooltip(bell, now);
    True(tooltip.Contains("Última llamada (ring)") && tooltip.Contains("hace 10 min") && tooltip.Contains("Tiempo transcurrido desconocido"));
});

Test("door conditions have independent effects and cooldowns and resume after availability loss", () =>
{
    const string id = "binary_sensor.sample_contact";
    var time = DateTimeOffset.UnixEpoch;
    var clock = new ManualClock();
    var engine = new EntityEventEngine(clock);
    var open = new NotificationRule { EntityId = id, Trigger = EntityTrigger.Enter, To = "on", Sound = new(NotificationSound.Notice) };
    var close = open with { To = "off", Sound = new(NotificationSound.Off), Blink = new() };
    var lost = open with { Trigger = EntityTrigger.AvailabilityLost, To = null };
    var restored = lost with { Trigger = EntityTrigger.AvailabilityRestored };
    var both = open with { Trigger = EntityTrigger.Transition, From = "off", To = "on" };
    engine.ReplaceRules([open, close, lost, restored, both], true);
    IReadOnlyList<NotificationRule> Update(int t, string value) => engine.Process(new EntityUpdate(new(id, time.AddSeconds(t), value != "unavailable", value)));
    Equal(0, engine.Process(new EntityBaseline([new(id, time, true, "off")])).Count);
    True(Update(1, "on").SequenceEqual([open, both]));
    Equal(close, Update(2, "off").Single());
    Equal(0, Update(3, "on").Count);
    Equal(lost, Update(4, "unavailable").Single());
    Equal(restored, Update(5, "on").Single());
    clock.Advance(5);
    Equal(close, Update(6, "off").Single());
    engine.ReplaceRules([open, close], false);
    Equal(0, Update(7, "on").Count);
});

Test("V3 profile rolls back byte-for-byte and V4 saves separate alarm and door rules", () =>
{
    var path = PathForTest();
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    const string previous = """
        {"Version":3,"HomeAssistant":{"Enabled":true,"ServerUrl":"http://127.0.0.1:8123/"},"NotificationsEnabled":false,
         "Bars":[{"Name":"Fixture","Compact":[{"Type":"HomeAssistant.Light","Settings":{"entity_id":"light.fake","click_action":"toggle"}}]}],
         "NotificationRules":[{"EntityId":"light.fake","Trigger":"Enter","To":"on","Sound":{"Source":"Soft","Volume":22}}]}
        """;
    File.WriteAllText(path, previous);
    var store = new ConfigurationStore(path);
    var config = store.Load().Configuration;
    Equal(AppConfiguration.CurrentVersion, config.Version); Equal(false, config.NotificationsEnabled);
    Equal(NotificationPriority.Informational, config.NotificationRules.Single().Priority);
    var widget = config.Bars.Single().Compact.Single();
    True(HomeAssistantWidgetSettings.CanToggleOnClick(widget));
    var door = new NotificationRule { EntityId = "binary_sensor.test", Trigger = EntityTrigger.Enter, To = "on", Blink = new() };
    var panel = new NotificationRule { EntityId = "alarm_control_panel.test", Trigger = EntityTrigger.Transition, From = "pending", To = "triggered", Priority = NotificationPriority.Critical, Sound = new(NotificationSound.Alert) };
    config.NotificationRules.AddRange([door, door with { To = "off" }, panel, door]);
    store.Save(config);
    var loaded = store.Load().Configuration;
    Equal(widget.Id, loaded.Bars.Single().Compact.Single().Id);
    Equal(4, loaded.NotificationRules.Count); Equal(panel, loaded.NotificationRules.Last());
    Equal(previous, File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(path)!, "settings.json.v3-*.bak").Single()));
});

DeviceTests.Register(Test, PathForTest);
UxFixTests.Register(Test, PathForTest);
HierarchyTests.Register(Test);
NotificationNavigationTests.Register(Test, PathForTest);
ProxmoxTests.Register(Test, PathForTest);
var failed = 0;
foreach (var (name, action) in tests)
{
    try { action(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex); }
}
Console.WriteLine($"RESULT {tests.Count - failed}/{tests.Count} passed"); return failed == 0 ? 0 : 1;

sealed class FakeWindow(Guid id) : IBarWindow
{
    public Guid BarId => id;
    public event Action<Guid>? Closed;
    public int SubscriberCount => Closed?.GetInvocationList().Length ?? 0;
    public int FocusCount, RefreshCount;
    public bool ThrowOnShow;
    public void Show() { if (ThrowOnShow) throw new InvalidOperationException(); }
    public void FocusBar() => FocusCount++;
    public void Refresh() => RefreshCount++;
    public void Close() => Closed?.Invoke(id);
}
sealed class FakeAudio : IAudioBackend
{
    public event Action<AudioState>? Changed;
    public int StartCount, LastVolume = -1;
    public bool? LastMute;
    public bool Disposed;
    public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;
    public void Start() => StartCount++;
    public void Emit(int volume, bool mute) => Changed?.Invoke(new(new(Availability.Available, "Output", volume, mute), new(Availability.Available, "Input", 100, false)));
    public void EmitMissing() => Changed?.Invoke(new(EndpointState.Missing, new(Availability.Unknown, "Unknown")));
    public void EmitInput(EndpointState input) => Changed?.Invoke(new(new(Availability.Available, "Output", 55, false), input));
    public void SetOutputVolume(int value) => LastVolume = value;
    public void SetOutputMute(bool mute) => LastMute = mute;
    public int InputToggles;
    public void ToggleInputMute() => InputToggles++;
    public void Dispose() { Disposed = true; Changed = null; }
}

sealed class ManualClock : TimeProvider
{
    private long seconds;
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => seconds;
    public void Advance(long value) => seconds += value;
}
