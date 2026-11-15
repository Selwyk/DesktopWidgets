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
    private readonly ConcurrentDictionary<int, Peer> peers = new();
    private int next, connections, services, maxActive, trapHits;
    public int Connections => Volatile.Read(ref connections);
    public int Services => Volatile.Read(ref services);
    public int MaxActive => Volatile.Read(ref maxActive);
    public int TrapHits => Volatile.Read(ref trapHits);
    public bool RejectAuth, RejectSubscription, RestUnauthorized, RedirectSnapshot, RedirectSocket;
    public string ServiceMode = "normal";
    public Uri Address { get; private set; } = null!;
    private FakeHomeAssistant(WebApplication app)
    {
        this.app = app;
        lights["light.desk"] = new("light.desk", "Escritorio", LightPowerState.Off, 40, true, DateTimeOffset.UtcNow);
        lights["light.sofa"] = new("light.sofa", "Sofá", LightPowerState.On, null, false, DateTimeOffset.UtcNow);
    }
    public static async Task<FakeHomeAssistant> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var fixture = new FakeHomeAssistant(builder.Build());
        fixture.app.UseWebSockets();
        fixture.app.Map("/api/websocket", fixture.SocketAsync);
        fixture.app.MapGet("/api/states", async (HttpContext context) =>
        {
            if (!fixture.Authorized(context) || fixture.RestUnauthorized) { context.Response.StatusCode = 401; return; }
            if (fixture.RedirectSnapshot) { context.Response.Redirect("/trap"); return; }
            var objects = fixture.lights.Values.Select(StateObject).Append(new { entity_id = "sensor.fake", state = "25", attributes = new { friendly_name = "Not a light" } });
            await context.Response.WriteAsJsonAsync(objects);
        });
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
            if (RejectAuth || auth.RootElement.GetProperty("access_token").GetString() != Token) { await peer.SendAsync(new { type = "auth_invalid", message = "Rejected" }); return; }
            await peer.SendAsync(new { type = "auth_ok", ha_version = "fixture" });
            using var subscription = await ReceiveAsync(socket, context.RequestAborted);
            if (subscription.RootElement.GetProperty("event_type").GetString() != "state_changed") throw new InvalidOperationException("Wrong subscription");
            await peer.SendAsync(new { id = 1, type = "result", success = !RejectSubscription, result = (object?)null });
            while (socket.State == WebSocketState.Open) { using var ignored = await ReceiveAsync(socket, context.RequestAborted); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or JsonException or IOException) { }
        finally { peers.TryRemove(id, out _); socket.Abort(); }
    }
    private async Task ServiceAsync(HttpContext context)
    {
        if (!Authorized(context)) { context.Response.StatusCode = 401; return; }
        Interlocked.Increment(ref services);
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
        lights.TryRemove(id, out _); await BroadcastAsync(new { id = 1, type = "event", @event = new { event_type = "state_changed", time_fired = DateTimeOffset.UtcNow, data = new { entity_id = id, old_state = (object?)null, new_state = (object?)null } } });
    }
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
