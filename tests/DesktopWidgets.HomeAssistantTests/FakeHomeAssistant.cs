using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DesktopWidgets.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal sealed class FakeHomeAssistant : IAsyncDisposable
{
    // Synthetic fixture credential only. Never reads the real app profile or contacts the LAN.
    public const string Token = "synthetic-local-test-token";
    private readonly WebApplication app;
    private readonly ConcurrentDictionary<string, HomeAssistantLight> lights = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, object> observations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<int, Peer> peers = new();
    private object doorState = DoorState(null, null);
    private int next, connections, services, maxActive, trapHits;
    public int Connections => Volatile.Read(ref connections);
    public int Services => Volatile.Read(ref services);
    public int MaxActive => Volatile.Read(ref maxActive);
    public int TrapHits => Volatile.Read(ref trapHits);
    public bool RejectAuth, RejectSubscription, RejectStates, RedirectSocket;
    private int restSnapshots;
    public int RestSnapshots => Volatile.Read(ref restSnapshots);
    public string ServiceMode = "normal";
    public ConcurrentQueue<string> Commands { get; } = new();
    public bool RejectRegistries, LegacyRegistry, MalformedRegistries;
    public object EntityRegistry { get; set; } = new { entities = new[] { new { ei = "binary_sensor.fixture_entry", ai = "hall", di = "door", pl = "mqtt" } } };
    public object FullEntityRegistry { get; set; } = new[] { new { entity_id = "binary_sensor.fixture_entry", device_id = "door", area_id = "hall", platform = "mqtt" } };
    public object DeviceRegistry { get; set; } = new[] { new { id = "door", name = "Contacto real simulado", area_id = "living" } };
    public object AreaRegistry { get; set; } = new[] { new { area_id = "hall", name = "Entrada" }, new { area_id = "living", name = "Salón" } };
    public Func<string, Task>? OnCommand { get; set; }
    public Uri Address { get; private set; } = null!;
    private FakeHomeAssistant(WebApplication app)
    {
        this.app = app;
        lights["light.desk"] = new("light.desk", "Escritorio", LightPowerState.Off, 40, true, DateTimeOffset.UtcNow);
        lights["light.sofa"] = new("light.sofa", "Sofá", LightPowerState.On, null, false, DateTimeOffset.UtcNow);
        var now = DateTimeOffset.UtcNow;
        observations["binary_sensor.fixture_entry"] = PassiveState("binary_sensor.fixture_entry", "off", "Entrada sintética", "door", now, now);
        observations["alarm_control_panel.fixture_panel"] = PassiveState("alarm_control_panel.fixture_panel", "disarmed", "Panel sintético", null, now, now);
    }
    public static async Task<FakeHomeAssistant> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var fixture = new FakeHomeAssistant(builder.Build());
        fixture.app.UseWebSockets();
        fixture.app.Map("/api/websocket", fixture.SocketAsync);
        // As a real HA holding one unserializable state: the REST snapshot fails as a whole.
        fixture.app.MapGet("/api/states", () => { Interlocked.Increment(ref fixture.restSnapshots); return Results.StatusCode(500); });
        fixture.app.MapGet("/trap", () => { Interlocked.Increment(ref fixture.trapHits); return Results.Json(Array.Empty<object>()); });
        fixture.app.MapPost("/api/services/light/{service}", fixture.ServiceAsync);
        await fixture.app.StartAsync();
        fixture.Address = new Uri(fixture.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/");
        return fixture;
    }
    private bool Authorized(HttpContext context) => context.Request.Headers.Authorization == "Bearer " + Token;
    private async Task SocketAsync(HttpContext context)
    {
        if (RedirectSocket) { context.Response.Redirect("/trap"); return; }
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var id = Interlocked.Increment(ref next); Interlocked.Increment(ref connections); var peer = new Peer(socket); peers[id] = peer;
        maxActive = Math.Max(maxActive, peers.Count);
        try
        {
            await peer.SendAsync(new { type = "auth_required", ha_version = "fixture" });
            using var auth = await ReceiveAsync(socket, context.RequestAborted);
            if (RejectAuth || auth.RootElement.GetProperty("access_token").GetString() != Token)
            {
                await peer.SendAsync(new { type = "auth_invalid", message = "Rejected" });
                // Give the client a chance to receive the rejection before tearing down TCP.
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
                return;
            }
            await peer.SendAsync(new { type = "auth_ok", ha_version = "fixture" });
            using var subscription = await ReceiveAsync(socket, context.RequestAborted);
            if (subscription.RootElement.GetProperty("event_type").GetString() != "state_changed") throw new InvalidOperationException("Wrong subscription");
            await peer.SendAsync(new { id = 1, type = "result", success = !RejectSubscription, result = (object?)null });
            while (socket.State == WebSocketState.Open)
            {
                using var request = await ReceiveAsync(socket, context.RequestAborted);
                var type = request.RootElement.GetProperty("type").GetString()!;
                var commandId = request.RootElement.GetProperty("id").GetInt32();
                Commands.Enqueue(type);
                if (OnCommand != null) await OnCommand(type);
                var success = !RejectRegistries && !(LegacyRegistry && type == "config/entity_registry/list_for_display");
                object? result = type switch
                {
                    "config/entity_registry/list_for_display" => EntityRegistry,
                    "config/entity_registry/list" => FullEntityRegistry,
                    "config/device_registry/list" => DeviceRegistry, "config/area_registry/list" => AreaRegistry,
                    "subscribe_events" => null,
                    "get_states" => States(),
                    _ => throw new InvalidOperationException("Unexpected command: " + type)
                };
                if (type == "subscribe_events") success = true;
                if (type == "get_states") success = !RejectStates;
                await peer.SendAsync(new { id = commandId, type = "result", success, result = MalformedRegistries && type is not ("subscribe_events" or "get_states") ? "malformed" : result });
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or JsonException or IOException) { }
        finally { peers.TryRemove(id, out _); socket.Abort(); }
    }
    private object[] States() => lights.Values.Select(StateObject)
        .Append(new { entity_id = "sensor.fake", state = "25", attributes = new { friendly_name = "Not a light" } })
        .Append(Volatile.Read(ref doorState)).Concat(observations.Values).ToArray();
    private async Task ServiceAsync(HttpContext context)
    {
        if (!Authorized(context)) { context.Response.StatusCode = 401; return; }
        Interlocked.Increment(ref services);
        if (ServiceMode == "redirect") { context.Response.Redirect("/trap"); return; }
        using var body = await JsonDocument.ParseAsync(context.Request.Body);
        var id = body.RootElement.GetProperty("entity_id").GetString()!;
        var service = (string)context.Request.RouteValues["service"]!;
        if (service is not ("turn_on" or "turn_off") || !lights.TryGetValue(id, out var previous)) { context.Response.StatusCode = 400; return; }
        if (ServiceMode == "reject") { context.Response.StatusCode = 500; await context.Response.WriteAsync("fixture failure"); return; }
        if (ServiceMode == "silent") { await context.Response.WriteAsJsonAsync(Array.Empty<object>()); return; }
        var on = service == "turn_on";
        var percent = body.RootElement.TryGetProperty("brightness_pct", out var b) ? b.GetInt32() : previous.BrightnessPercent;
        var light = previous with { Power = on ? LightPowerState.On : LightPowerState.Off, BrightnessPercent = percent, UpdatedAt = DateTimeOffset.UtcNow };
        lights[id] = light;
        if (ServiceMode != "rest_only") await SendLightAsync(light);
        if (ServiceMode == "event_then_reject") { context.Response.StatusCode = 500; return; }
        await context.Response.WriteAsJsonAsync(ServiceMode == "event_only" ? Array.Empty<object>() : new[] { StateObject(light) });
    }
    public async Task ChangeAsync(string id, LightPowerState power, string? name = null, DateTimeOffset? time = null)
    {
        var previous = lights[id]; var light = previous with { Power = power, Name = name ?? previous.Name, UpdatedAt = time ?? DateTimeOffset.UtcNow };
        lights[id] = light; await SendLightAsync(light);
    }
    public async Task RemoveAsync(string id)
    {
        lights.TryRemove(id, out _); observations.TryRemove(id, out _);
        await BroadcastAsync(new { id = 1, type = "event", @event = new { event_type = "state_changed", time_fired = DateTimeOffset.UtcNow, data = new { entity_id = id, old_state = (object?)null, new_state = (object?)null } } });
    }
    public Task RegistryChangedAsync() => BroadcastAsync(new { id = 2, type = "event", @event = new { event_type = "area_registry_updated", data = new { action = "update" } } });
    public Task SetPassiveAsync(string id, string value, string name, string? deviceClass, DateTimeOffset changed, DateTimeOffset updated,
        Dictionary<string, object?>? attributes = null)
    {
        var state = PassiveState(id, value, name, deviceClass, changed, updated, attributes);
        observations[id] = state;
        return BroadcastAsync(new { id = 1, type = "event", @event = new { event_type = "state_changed", time_fired = updated, data = new { entity_id = id, new_state = state } } });
    }
    private static object PassiveState(string id, string value, string name, string? deviceClass, DateTimeOffset changed, DateTimeOffset updated,
        Dictionary<string, object?>? attributes = null)
    {
        var metadata = attributes == null ? new Dictionary<string, object?>() : new(attributes);
        metadata["friendly_name"] = name;
        metadata["device_class"] = deviceClass;
        return new { entity_id = id, state = value, last_changed = changed, last_updated = updated, attributes = metadata };
    }
    public async Task SetDoorEventAsync(DateTimeOffset occurrence, string kind, bool broadcast = true)
    {
        var state = DoorState(occurrence, kind);
        Volatile.Write(ref doorState, state);
        if (broadcast) await BroadcastAsync(new
        {
            id = 1, type = "event",
            @event = new { event_type = "state_changed", time_fired = DateTimeOffset.UtcNow, data = new { entity_id = "event.door", new_state = state } }
        });
    }
    private static object DoorState(DateTimeOffset? occurrence, string? kind) => new
    {
        entity_id = "event.door", state = occurrence?.ToString("O") ?? "unknown",
        last_changed = occurrence, last_updated = DateTimeOffset.UtcNow,
        attributes = new { friendly_name = "Telefonillo sintético", device_class = "doorbell", event_type = kind, event_types = new[] { "press", "hold" } }
    };
    private Task SendLightAsync(HomeAssistantLight light) => BroadcastAsync(new { id = 1, type = "event", @event = new { event_type = "state_changed", time_fired = light.UpdatedAt, data = new { entity_id = light.EntityId, old_state = (object?)null, new_state = StateObject(light) } } });
    private async Task BroadcastAsync(object value) { foreach (var peer in peers.Values) { try { await peer.SendAsync(value); } catch (WebSocketException) { } } }
    public async Task SendRawAsync(string value) { foreach (var peer in peers.Values) await peer.SendRawAsync(value); }
    public void Disconnect() { foreach (var peer in peers.Values) peer.Socket.Abort(); }
    private static object StateObject(HomeAssistantLight light) => new { entity_id = light.EntityId, state = light.Power switch { LightPowerState.On => "on", LightPowerState.Off => "off", LightPowerState.Unavailable => "unavailable", _ => "unknown" }, last_updated = light.UpdatedAt, attributes = new { friendly_name = light.Name, brightness = light.BrightnessPercent is { } b ? (int?)Math.Round(b * 255d / 100) : null, supported_color_modes = light.SupportsBrightness ? new[] { "brightness" } : new[] { "onoff" } } };
    private static async Task<JsonDocument> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        using var output = new MemoryStream(); var buffer = new byte[4096];
        while (true) { var result = await socket.ReceiveAsync(buffer, ct); if (result.MessageType == WebSocketMessageType.Close) throw new IOException("closed"); output.Write(buffer, 0, result.Count); if (result.EndOfMessage) return JsonDocument.Parse(output.ToArray()); }
    }
    public async ValueTask DisposeAsync() { Disconnect(); await app.StopAsync(); await app.DisposeAsync(); }
    private sealed class Peer(WebSocket socket)
    {
        private readonly SemaphoreSlim send = new(1, 1);
        public WebSocket Socket => socket;
        public Task SendAsync(object value) => SendRawAsync(JsonSerializer.Serialize(value));
        public async Task SendRawAsync(string value)
        {
            await send.WaitAsync(); try { await socket.SendAsync(Encoding.UTF8.GetBytes(value), WebSocketMessageType.Text, true, CancellationToken.None); } finally { send.Release(); }
        }
    }
}
