using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using DesktopWidgets.Core;
using DesktopWidgets.HomeAssistant;

var tests = new List<(string Name, Func<Task> Run)>();
var evidence = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/ha-tests"); Directory.CreateDirectory(evidence);
void Test(string name, Func<Task> test) => tests.Add((name, test));
void Assert(bool value, string detail = "Assertion failed") { if (!value) throw new InvalidOperationException(detail); }
async Task Until(Func<bool> predicate, int timeout = 5000)
{
    var watch = Stopwatch.StartNew(); while (!predicate()) { if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException("Expected condition not observed"); await Task.Delay(10); }
}
HomeAssistantProvider Provider() => new(confirmationTimeout: TimeSpan.FromMilliseconds(700), retryDelay: _ => TimeSpan.FromMilliseconds(150));
Task Configure(HomeAssistantProvider provider, FakeHomeAssistant fixture, string? token = null) => provider.ConfigureAsync(new() { Enabled = true, ServerUrl = fixture.Address.AbsoluteUri }, token ?? FakeHomeAssistant.Token);
HomeAssistantLight Desk(HomeAssistantProvider p) => p.State.Lights["light.desk"];

Test("JSON light capabilities invalid data and rounding", () =>
{
    using var document = JsonDocument.Parse("{\"entity_id\":\"light.desk\",\"state\":\"on\",\"attributes\":{\"brightness\":128,\"supported_color_modes\":[\"brightness\"],\"friendly_name\":\"Mesa\"}}");
    var light = HomeAssistantJson.ParseLight(document.RootElement)!; Assert(light.Name == "Mesa" && light.BrightnessPercent == 50 && light.SupportsBrightness);
    foreach (var json in new[] { "null", "[]", "{\"entity_id\":\"switch.fake\"}", "{\"entity_id\":\"light.desk/invalid\"}" }) { using var invalid = JsonDocument.Parse(json); Assert(HomeAssistantJson.ParseLight(invalid.RootElement) == null); }
    using var unavailable = JsonDocument.Parse("{\"entity_id\":\"light.simple\",\"state\":\"unavailable\",\"attributes\":{\"brightness\":\"bad\",\"supported_color_modes\":[\"onoff\"]}}");
    var simple = HomeAssistantJson.ParseLight(unavailable.RootElement)!; Assert(!simple.SupportsBrightness && simple.Power == LightPowerState.Unavailable && simple.BrightnessPercent == null);
    return Task.CompletedTask;
});
Test("real loopback REST WS snapshot and external events shared observers", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    var a = 0; var b = 0; p.Changed += () => Interlocked.Increment(ref a); p.Changed += () => Interlocked.Increment(ref b);
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(p.State.Lights.Count == 2 && fixture.Connections == 1 && a == b);
    await fixture.ChangeAsync("light.desk", LightPowerState.On, "Nuevo nombre"); await Until(() => Desk(p).Power == LightPowerState.On && Desk(p).Name == "Nuevo nombre");
    Assert(a >= 3 && a == b && fixture.Connections == 1);
    await fixture.ChangeAsync("light.desk", LightPowerState.Unavailable); await Until(() => Desk(p).Power == LightPowerState.Unavailable);
    Assert(!(await p.ToggleAsync("light.desk")).Success && fixture.Services == 0);
});
Test("confirmed REST on off brightness and unsupported capability", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "rest_only"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert((await p.ToggleAsync("light.desk")).Success && Desk(p).Power == LightPowerState.On);
    Assert((await p.SetBrightnessAsync("light.desk", 63)).Success && Desk(p).BrightnessPercent == 63);
    Assert((await p.SetBrightnessAsync("light.desk", 0)).Success && Desk(p).Power == LightPowerState.Off);
    Assert(!(await p.SetBrightnessAsync("light.sofa", 50)).Success && fixture.Services == 3);
    Assert(!(await p.ToggleAsync("switch.fake")).Success && fixture.Services == 3);
});
Test("shared protocol feed alerts once for a light change and skips bootstrap reconnect and replay", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync();
    using var p = Provider();
    var engine = new EntityEventEngine();
    engine.ReplaceRules([new() { EntityId = "light.desk", Blink = new() }], true);
    var feed = new ConcurrentQueue<EntityFeed>();
    var alerts = new ConcurrentQueue<NotificationRule>();
    p.EntityFeedChanged += change =>
    {
        foreach (var response in engine.Process(change)) alerts.Enqueue(response);
        feed.Enqueue(change);
    };

    await Configure(p, fixture);
    await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(feed.OfType<EntityBaseline>().Single().Entities.Any(e => e.EntityId == "sensor.fake"));
    Assert(alerts.IsEmpty);
    Assert((await p.SetPowerAsync("light.desk", true)).Success);
    await Until(() => feed.OfType<EntityUpdate>().Count() == 1);
    Assert(alerts.Count == 1 && fixture.Connections == 1 && fixture.Services == 1);

    var timestamp = Desk(p).UpdatedAt;
    await fixture.ChangeAsync("light.desk", LightPowerState.On, time: timestamp);
    await Until(() => feed.OfType<EntityUpdate>().Count() == 2);
    fixture.Disconnect();
    await Until(() => feed.OfType<EntityBaseline>().Count() == 2);
    await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected && fixture.Connections == 2);
    Assert(feed.OfType<EntityFeedDisconnected>().Count() == 1 && alerts.Count == 1 && fixture.MaxActive == 1);
});

Test("event domain delivers two separate presses of the same type from the existing WebSocket", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync();
    using var p = Provider();
    var engine = new EntityEventEngine();
    engine.ReplaceRules([new() { EntityId = "event.door", Trigger = EntityTrigger.Occurrence, OccurrenceType = "press", Blink = new(), CooldownSeconds = 1 }], true);
    var notices = 0;
    var observations = 0;
    p.EntityFeedChanged += feed =>
    {
        if (engine.Process(feed).Count > 0) Interlocked.Increment(ref notices);
        if (feed is EntityUpdate) Interlocked.Increment(ref observations);
    };

    await Configure(p, fixture);
    await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(p.State.Entities["event.door"].Details!.EventTypes.SequenceEqual(["press", "hold"]));
    Assert(p.State.Entities["event.door"].Details!.DeviceClass == "doorbell");
    var first = DateTimeOffset.UtcNow;
    await fixture.SetDoorEventAsync(first, "press");
    await Until(() => Volatile.Read(ref notices) == 1);
    await fixture.SetDoorEventAsync(first, "press");
    await Until(() => Volatile.Read(ref observations) == 2);
    Assert(Volatile.Read(ref notices) == 1);
    await Task.Delay(1050);
    var second = DateTimeOffset.UtcNow;
    await fixture.SetDoorEventAsync(second, "press");
    await Until(() => Volatile.Read(ref notices) == 2);
    await Until(() => p.State.Entities["event.door"].Occurrence?.Timestamp == second);
    await fixture.SetDoorEventAsync(DateTimeOffset.UtcNow, "press", broadcast: false);
    fixture.Disconnect();
    await Until(() => fixture.Connections == 2 && p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(notices == 2 && p.State.Lights.Count == 2 && fixture.Services == 0);
});
Test("loopback passive catalog, state times, stale updates, and read-only actions", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync();
    using var p = Provider();
    const string door = "binary_sensor.fixture_entry", panel = "alarm_control_panel.fixture_panel";
    var engine = new EntityEventEngine();
    engine.ReplaceRules([
        new() { EntityId = door, Trigger = EntityTrigger.Enter, To = "on", Blink = new() },
        new() { EntityId = panel, Trigger = EntityTrigger.Transition, From = "disarmed", To = "triggered", Priority = NotificationPriority.Critical, Blink = new() }
    ], true);
    var notices = new ConcurrentQueue<NotificationRule>();
    p.EntityFeedChanged += feed => { foreach (var rule in engine.Process(feed)) notices.Enqueue(rule); };
    await Configure(p, fixture);
    await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(HomeEntityCatalog.Search(p.State, [], [EntityDomain.BinarySensor], "Entrada").Single().Id == door);
    Assert(p.State.Entities[panel].Value == "disarmed" && p.State.Entities.ContainsKey("sensor.fake") && notices.IsEmpty);
    var changed = DateTimeOffset.UtcNow;
    var then = changed.AddTicks(10);
    await fixture.SetPassiveAsync(door, "on", "Entrada sintética", "door", changed, changed);
    await fixture.SetPassiveAsync(door, "on", "Nuevo nombre sintético", "door", changed, then);
    await fixture.SetPassiveAsync(door, "off", "Antiguo", "door", changed, changed);
    await fixture.SetPassiveAsync(panel, "triggered", "Panel sintético", null, changed, then);
    await Until(() => p.State.Entities[panel].Value == "triggered");
    var doorState = p.State.Entities[door];
    Assert(doorState.Value == "on" && doorState.UpdatedAt == then && doorState.Details!.ChangedAt == changed
        && doorState.Details.Name == "Nuevo nombre sintético");
    Assert(notices.Count == 2 && notices.Last().Priority == NotificationPriority.Critical);
    Assert(!(await p.ToggleAsync(panel)).Success && !(await p.SetPowerAsync(door, true)).Success);
    var unavailable = DateTimeOffset.UtcNow;
    await fixture.SetPassiveAsync(door, "unavailable", "Entrada sintética", "door", unavailable, unavailable);
    await Until(() => !p.State.Entities[door].Available);
    await fixture.RemoveAsync(panel);
    await Until(() => !p.State.Entities.ContainsKey(panel));
    Assert(fixture.Services == 0 && fixture.Connections == 1);
});
Test("shared REST and WebSocket carry composite attributes without device service calls", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync();
    using var provider = Provider();
    const string washer = "sensor.fixture_washer", tv = "media_player.fixture_screen", complete = "binary_sensor.fixture_cycle_done";
    var now = DateTimeOffset.UtcNow;
    var washerData = new Dictionary<string, object?>
    {
        ["icon"] = "mdi:washing-machine", ["run_state"] = "STATE_WASH", ["remain_time"] = "0:32:00",
        ["initial_time"] = "1:00:00", ["run_completed"] = false, ["error_state"] = "off",
        ["nested_fixture"] = new { private_fixture = true }
    };
    await fixture.SetPassiveAsync(washer, "on", "Lavadora sintética", null, now, now, washerData);
    await fixture.SetPassiveAsync(tv, "off", "Pantalla sintética", "tv", now, now);
    await fixture.SetPassiveAsync(complete, "off", "Fin sintético", null, now, now);
    var projector = new HomeDeviceProjection();
    projector.ReplaceProfiles([new(washer) { Kind = HomeDeviceKind.Washer, Links = new() { [DeviceRole.Completion] = complete } }]);
    var engine = new EntityEventEngine();
    var notices = new ConcurrentQueue<NotificationRule>();
    engine.ReplaceRules([
        new() { EntityId = washer, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.CycleCompleted, Blink = new() },
        new() { EntityId = tv, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.PowerOn, Blink = new() }
    ], true);
    provider.EntityFeedChanged += feed => { foreach (var notice in projector.Apply(feed).SelectMany(engine.Process)) notices.Enqueue(notice); };
    await Configure(provider, fixture);
    await Until(() => provider.State.Connection == HomeAssistantConnectionState.Connected);
    var metadata = provider.State.Entities[washer].Details!.Attributes!;
    Assert(metadata["run_completed"] == "false" && metadata["remain_time"] == "0:32:00" && !metadata.ContainsKey("nested_fixture"));
    Assert(projector.Read(washer)!.Observation.Value == "washing" && notices.IsEmpty);
    now = now.AddSeconds(1);
    await fixture.SetPassiveAsync(tv, "idle", "Pantalla sintética", "tv", now, now, new() { ["source"] = "HDMI 1" });
    await fixture.SetPassiveAsync(complete, "on", "Fin sintético", null, now, now);
    await Until(() => notices.Count == 2);
    now = now.AddSeconds(1);
    washerData["run_completed"] = true; washerData["run_state"] = "STATE_END";
    await fixture.SetPassiveAsync(washer, "on", "Lavadora sintética", null, now, now, washerData);
    await Until(() => provider.State.Entities[washer].UpdatedAt == now);
    Assert(notices.Count == 2 && projector.Read(washer)!.Observation.Value == "completed");
    fixture.Disconnect();
    await Until(() => fixture.Connections == 2 && provider.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(notices.Count == 2 && fixture.MaxActive == 1 && fixture.Services == 0);
    Assert(!(await provider.SetPowerAsync(tv, false)).Success && !(await provider.ToggleAsync(washer)).Success && fixture.Services == 0);
});
Test("malformed and inconsistent entity timestamps are not used as valid change or occurrence dates", () =>
{
    using var document = JsonDocument.Parse("""
        {"entity_id":"binary_sensor.sample","state":"off","last_changed":"12:34",
        "last_updated":"2026-01-05T13:45:00.001234+00:00","attributes":{"device_class":"door"}}
        """);
    var observation = HomeAssistantJson.ParseObservation(document.RootElement)!;
    Assert(observation.UpdatedAt.Year == 2026 && observation.Details!.ChangedAt == null);
    using var inconsistent = JsonDocument.Parse("""
        {"entity_id":"event.sample","state":"2026-01-05T13:45:05Z",
        "last_changed":"2026-01-05T13:45:05Z","last_updated":"2026-01-05T13:45:00Z","attributes":{"event_type":"ring"}}
        """);
    observation = HomeAssistantJson.ParseObservation(inconsistent.RootElement)!;
    Assert(observation.Occurrence == null && observation.Details!.ChangedAt == null && !observation.Available);
    return Task.CompletedTask;
});
Test("event only confirms action without REST changed states", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "event_only"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert((await p.ToggleAsync("light.desk")).Success && Desk(p).Power == LightPowerState.On);
});
Test("pending serializes per entity no optimistic state and timeout error", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "silent"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    var first = p.ToggleAsync("light.desk"); await Until(() => fixture.Services == 1);
    Assert(p.State.Operations["light.desk"].Pending && Desk(p).Power == LightPowerState.Off);
    Assert(!(await p.ToggleAsync("light.desk")).Success);
    Assert(!(await first).Success && !p.State.Operations["light.desk"].Pending && p.State.Operations["light.desk"].Error != null && Desk(p).Power == LightPowerState.Off);
    fixture.ServiceMode = "normal"; Assert((await p.ToggleAsync("light.desk")).Success && p.State.Operations["light.desk"].Error == null);
});
Test("rejected service preserves actual state and reports failure", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "reject"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(!(await p.ToggleAsync("light.desk")).Success && Desk(p).Power == LightPowerState.Off && p.State.Connection == HomeAssistantConnectionState.Connected);
});
Test("event followed by HTTP rejection never claims action success", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "event_then_reject"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(!(await p.ToggleAsync("light.desk")).Success); await Until(() => Desk(p).Power == LightPowerState.On);
});
Test("automatic reconnect refreshes snapshot and stays one active socket", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    fixture.Disconnect(); await Until(() => p.State.Connection == HomeAssistantConnectionState.Reconnecting);
    var widget = new WidgetInstance { Type = WidgetCatalog.Light, Settings = new() { ["entity_id"] = "light.sofa" } };
    Assert(HomeAssistantPresentation.Light(p.State, widget).Power == LightPowerState.Unknown && !HomeAssistantPresentation.Light(p.State, widget).CanControl);
    await Until(() => fixture.Connections >= 2 && p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(fixture.MaxActive == 1 && p.State.Lights.Count == 2);
});
Test("WS token rejection stops automatic retry", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RejectAuth = true; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.AuthenticationFailed); await Task.Delay(350);
    Assert(fixture.Connections == 1, $"Expected one auth attempt, got {fixture.Connections}");
    Assert(p.State.Lights.Count == 0 && !p.State.Error!.Contains(FakeHomeAssistant.Token));
});
Test("subscription refusal is visible", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RejectSubscription = true; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.AuthenticationFailed); Assert(p.State.Lights.Count == 0);
});
Test("snapshot comes from the WebSocket even when REST states fails", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(p.State.Lights.Count == 2 && p.State.Entities.ContainsKey("sensor.fake"));
    Assert(fixture.RestSnapshots == 0 && fixture.Commands.Count(c => c == "get_states") == 1);
});
Test("connection failures are logged once per cause and once on recovery without secrets", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RejectStates = true;
    var lines = new ConcurrentQueue<string>();
    using var p = new HomeAssistantProvider(retryDelay: _ => TimeSpan.FromMilliseconds(50), log: lines.Enqueue);
    await Configure(p, fixture); await Until(() => fixture.Connections >= 3);
    Assert(lines.Count == 1 && p.State.Lights.Count == 0 && p.State.Error?.Contains("lista de estados") == true);
    fixture.RejectStates = false;
    await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected && lines.Count == 2);
    Assert(lines.All(line => line.StartsWith("Home Assistant: ", StringComparison.Ordinal)
        && !line.Contains(FakeHomeAssistant.Token) && !line.Contains(fixture.Address.Authority)));
    Assert(lines.Last().EndsWith("restablecida", StringComparison.Ordinal));
});
Test("REST service redirects are blocked before credentials can follow", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.ServiceMode = "redirect"; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    Assert(!(await p.ToggleAsync("light.desk")).Success && fixture.TrapHits == 0 && Desk(p).Power == LightPowerState.Off);
});
Test("WS handshake redirects are also blocked", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RedirectSocket = true; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Reconnecting);
    Assert(fixture.TrapHits == 0 && fixture.Connections == 0 && p.State.Lights.Count == 0);
});
Test("malformed and non object socket frames recover via reconnect", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    await fixture.SendRawAsync("{bad"); await Until(() => fixture.Connections >= 2 && p.State.Connection == HomeAssistantConnectionState.Connected);
    await fixture.SendRawAsync("[]"); await Until(() => fixture.Connections >= 3 && p.State.Connection == HomeAssistantConnectionState.Connected);
});
Test("older event cannot overwrite newer snapshot and deleted entity becomes unknown", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    var time = Desk(p).UpdatedAt;
    await fixture.ChangeAsync("light.desk", LightPowerState.On, time: time.AddMinutes(-1)); await Task.Delay(100); Assert(Desk(p).Power == LightPowerState.Off);
    await fixture.RemoveAsync("light.desk"); await Until(() => !p.State.Lights.ContainsKey("light.desk"));
    Assert(!(await p.ToggleAsync("light.desk")).Success);
});
Test("reconfigure to another server clears cache actions and subscriptions", async () =>
{
    await using var one = await FakeHomeAssistant.StartAsync(); await using var two = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await Configure(p, one); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
    await one.ChangeAsync("light.desk", LightPowerState.On); await Until(() => Desk(p).Power == LightPowerState.On);
    await Configure(p, two); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected && two.Connections == 1);
    Assert(Desk(p).Power == LightPowerState.Off && p.State.Operations.Count == 0 && one.Connections == 1);
    await p.ConfigureAsync(new(), null); Assert(p.State.Connection == HomeAssistantConnectionState.Unconfigured && p.State.Lights.Count == 0);
});
Test("disabled invalid or missing-token config makes no connection", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); using var p = Provider();
    await p.ConfigureAsync(new() { Enabled = false, ServerUrl = fixture.Address.AbsoluteUri }, FakeHomeAssistant.Token);
    await p.ConfigureAsync(new() { Enabled = true, ServerUrl = fixture.Address.AbsoluteUri }, null); Assert(p.State.Connection == HomeAssistantConnectionState.Unconfigured);
    await p.ConfigureAsync(new() { Enabled = true, ServerUrl = "https://user:secret@wrong.invalid/" }, FakeHomeAssistant.Token);
    Assert(p.State.Connection == HomeAssistantConnectionState.Disconnected && fixture.Connections == 0);
});

RegistryTests.Register(Test);
var results = new List<object>(); var failures = 0;
foreach (var test in tests)
{
    var watch = Stopwatch.StartNew();
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); results.Add(new { test.Name, result = "passed", elapsedMs = watch.ElapsedMilliseconds }); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + test.Name + ": " + ex); results.Add(new { test.Name, result = "failed", elapsedMs = watch.ElapsedMilliseconds, error = ex.GetType().Name }); }
}
File.WriteAllText(Path.Combine(evidence, "results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"RESULT {tests.Count - failures}/{tests.Count} passed; real loopback REST/WebSocket, simulated HA only"); return failures == 0 ? 0 : 1;
