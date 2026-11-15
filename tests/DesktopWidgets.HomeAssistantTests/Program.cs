using System.Diagnostics;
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
    Assert(fixture.Connections == 1 && p.State.Lights.Count == 0 && !p.State.Error!.Contains(FakeHomeAssistant.Token));
});
Test("REST unauthorized and subscription refusal are visible", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RestUnauthorized = true; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.AuthenticationFailed);
    fixture.RestUnauthorized = false; fixture.RejectSubscription = true;
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.AuthenticationFailed); Assert(p.State.Lights.Count == 0);
});
Test("REST redirects are blocked before credentials can follow", async () =>
{
    await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RedirectSnapshot = true; using var p = Provider();
    await Configure(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Reconnecting && p.State.Error?.Contains("Redirección") == true);
    Assert(fixture.TrapHits == 0 && p.State.Lights.Count == 0);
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

var results = new List<object>(); var failures = 0;
foreach (var test in tests)
{
    var watch = Stopwatch.StartNew();
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); results.Add(new { test.Name, result = "passed", elapsedMs = watch.ElapsedMilliseconds }); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + test.Name + ": " + ex); results.Add(new { test.Name, result = "failed", elapsedMs = watch.ElapsedMilliseconds, error = ex.GetType().Name }); }
}
File.WriteAllText(Path.Combine(evidence, "results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"RESULT {tests.Count - failures}/{tests.Count} passed; real loopback REST/WebSocket, simulated HA only"); return failures == 0 ? 0 : 1;
