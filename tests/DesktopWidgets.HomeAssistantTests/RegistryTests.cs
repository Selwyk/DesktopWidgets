using System.Diagnostics;
using System.Text.Json;
using DesktopWidgets.Core;
using DesktopWidgets.HomeAssistant;

internal static class RegistryTests
{
    private static void Require(bool value) { if (!value) throw new InvalidOperationException("Registry assertion failed"); }
    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition()) { if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(); await Task.Delay(10); }
    }
    private static HomeAssistantProvider Provider() => new(retryDelay: _ => TimeSpan.FromMilliseconds(150));
    private static Task Connect(HomeAssistantProvider p, FakeHomeAssistant f) => p.ConfigureAsync(new() { ServerUrl = f.Address.AbsoluteUri, Enabled = true }, FakeHomeAssistant.Token);
    public static void Register(Action<string, Func<Task>> test)
    {
        test("registry parser accepts compact and verbose entries, malformed values and direct areas without guessing", () =>
        {
            using var entities = JsonDocument.Parse("""{"entities":[null,5,{"ei":"sensor.one","di":"device","ai":"override","pl":"mqtt","en":"Nombre"},{"entity_id":"sensor.two","device_id":"device","platform":"template"},{"entity_id":"sensor.disabled","disabled_by":"user"}]}""");
            using var devices = JsonDocument.Parse("""[null,{"id":"device","area_id":"default","name":"Original","name_by_user":"Personalizado"}]""");
            using var areas = JsonDocument.Parse("""[false,{"area_id":"override","name":"Despacho"},{"area_id":"default","name":"Salón"}]""");
            var catalog = RegistryJson.Parse(entities.RootElement, devices.RootElement, areas.RootElement);
            Require(catalog.IsComplete && catalog.Entities.Count == 2 && catalog.Devices["device"].Name == "Personalizado");
            Require(catalog.AreaFor(catalog.Entities["sensor.one"]) == "override" && catalog.AreaFor(catalog.Entities["sensor.two"]) == "default");
            using var invalid = JsonDocument.Parse("[]"); Require(!RegistryJson.Parse(null, invalid.RootElement, null).IsComplete);
            return Task.CompletedTask;
        });
        test("shared WebSocket caches registries, buffers state changes and refreshes read-only on registry events", async () =>
        {
            await using var fixture = await FakeHomeAssistant.StartAsync();
            var sent = false;
            fixture.OnCommand = async type =>
            {
                if (!sent && type == "config/entity_registry/list_for_display") { sent = true; await fixture.ChangeAsync("light.desk", LightPowerState.On); }
            };
            using var provider = Provider(); await Connect(provider, fixture);
            await Until(() => provider.State.Connection == HomeAssistantConnectionState.Connected && provider.State.Lights["light.desk"].Power == LightPowerState.On);
            var catalog = provider.State.Registry;
            Require(catalog.IsComplete && catalog.Entities["binary_sensor.fixture_entry"].Integration == "mqtt");
            Require(catalog.AreaFor(catalog.Entities["binary_sensor.fixture_entry"]) == "hall");
            var commandCount = fixture.Commands.Count;
            for (var i = 0; i < 10; i++)
            {
                var tree = EntityHierarchy.Build(provider.State, [], EntitySelection.DomainOrder, EntityGrouping.AreaTypeDevice);
                EntityHierarchy.Search(tree, "Entrada");
            }
            Require(fixture.Commands.Count == commandCount && fixture.Connections == 1 && fixture.Services == 0);
            fixture.AreaRegistry = new[] { new { area_id = "hall", name = "Entrada actualizada" } };
            await fixture.RegistryChangedAsync(); await Until(() => provider.State.Registry.Areas["hall"].Name == "Entrada actualizada");
            Require(fixture.Commands.Count == commandCount + 3 && fixture.Connections == 1 && fixture.Services == 0);
            Require(fixture.Commands.All(type => type == "subscribe_events" || type.EndsWith("/list", StringComparison.Ordinal) || type.EndsWith("/list_for_display", StringComparison.Ordinal)));
            await provider.ConfigureAsync(new(), null);
            Require(provider.State.Registry.Entities.Count == 0 && provider.State.Registry.Devices.Count == 0);
        });
        test("older HA falls back once to full entity registry on the same connection", async () =>
        {
            await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.LegacyRegistry = true;
            using var p = Provider(); await Connect(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
            Require(p.State.Registry.IsComplete && p.State.Registry.Entities["binary_sensor.fixture_entry"].Integration == "mqtt");
            Require(fixture.Commands.Count(c => c == "config/entity_registry/list") == 1 && fixture.Connections == 1);
        });
        test("registry permissions rejected or malformed preserve state connection and fallback navigation", async () =>
        {
            foreach (var rejected in new[] { true, false })
            {
                await using var fixture = await FakeHomeAssistant.StartAsync(); fixture.RejectRegistries = rejected; fixture.MalformedRegistries = !rejected;
                using var p = Provider(); await Connect(p, fixture); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
                Require(!p.State.Registry.IsComplete && p.State.Lights.Count == 2);
                await fixture.ChangeAsync("light.desk", LightPowerState.On); await Until(() => p.State.Lights["light.desk"].Power == LightPowerState.On);
                Require(fixture.Connections == 1 && fixture.Services == 0);
            }
        });
        test("reconnect reloads metadata and does not retain another server registry", async () =>
        {
            await using var one = await FakeHomeAssistant.StartAsync(); await using var two = await FakeHomeAssistant.StartAsync();
            using var p = Provider(); await Connect(p, one); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected);
            one.AreaRegistry = new[] { new { area_id = "hall", name = "Después de reconectar" } }; one.Disconnect();
            await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected && p.State.Registry.Areas["hall"].Name == "Después de reconectar");
            Require(one.MaxActive == 1 && one.Connections == 2);
            two.RejectRegistries = true; await Connect(p, two); await Until(() => p.State.Connection == HomeAssistantConnectionState.Connected && two.Connections == 1);
            Require(p.State.Registry.Areas.Count == 0);
        });
    }
}
