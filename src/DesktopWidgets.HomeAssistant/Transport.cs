using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DesktopWidgets.Core;

namespace DesktopWidgets.HomeAssistant;

public enum HomeAssistantFailure { Authentication, Connection, Protocol, Rejected }
public sealed class HomeAssistantException(HomeAssistantFailure kind, string safeMessage) : Exception(safeMessage)
{ public HomeAssistantFailure Kind { get; } = kind; }
public sealed record HomeAssistantChange(string EntityId, HomeAssistantLight? Light, DateTimeOffset OccurredAt);
public sealed record LightServiceRequest(string EntityId, bool On, int? BrightnessPercent = null);
public interface IHomeAssistantSession : IAsyncDisposable
{
    Task<IReadOnlyList<HomeAssistantLight>> InitializeAsync(CancellationToken cancellationToken);
    IAsyncEnumerable<HomeAssistantChange> ObserveAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<HomeAssistantLight>> CallServiceAsync(LightServiceRequest request, CancellationToken cancellationToken);
}
public interface IHomeAssistantSessionFactory { IHomeAssistantSession Create(Uri server, string token); }
public sealed class HomeAssistantSessionFactory : IHomeAssistantSessionFactory
{ public IHomeAssistantSession Create(Uri server, string token) => new HomeAssistantSession(server, token); }

public static class HomeAssistantJson
{
    public static HomeAssistantLight? ParseLight(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var id = String(value, "entity_id");
        if (!HomeAssistantContract.IsLight(id)) return null;
        var power = String(value, "state") switch { "on" => LightPowerState.On, "off" => LightPowerState.Off, "unavailable" => LightPowerState.Unavailable, _ => LightPowerState.Unknown };
        var attributes = value.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        var name = String(attributes, "friendly_name");
        if (string.IsNullOrWhiteSpace(name)) name = id!;
        if (name.Length > 256) name = name[..256];
        int? brightness = null;
        if (attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty("brightness", out var b) && b.TryGetInt32Safely(out var raw))
            brightness = (int)Math.Round(Math.Clamp(raw, 0, 255) * 100d / 255, MidpointRounding.AwayFromZero);
        var modes = attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty("supported_color_modes", out var modesElement) && modesElement.ValueKind == JsonValueKind.Array
            ? modesElement.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray() : [];
        var dimmable = modes.Any(m => m is "brightness" or "color_temp" or "hs" or "xy" or "rgb" or "rgbw" or "rgbww" or "white") || (modes.Length == 0 && brightness != null);
        var updated = DateTimeOffset.TryParse(String(value, "last_updated"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) ? date : DateTimeOffset.MinValue;
        return new(id!, name!, power, brightness, dimmable, updated);
    }
    public static HomeAssistantChange? ParseEvent(JsonElement root)
    {
        if (String(root, "type") != "event" || !root.TryGetProperty("event", out var e) || e.ValueKind != JsonValueKind.Object || String(e, "event_type") != "state_changed" || !e.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var id = String(data, "entity_id");
        if (!HomeAssistantContract.IsLight(id) || !data.TryGetProperty("new_state", out var value)) return null;
        var light = value.ValueKind == JsonValueKind.Null ? null : ParseLight(value);
        if (value.ValueKind != JsonValueKind.Null && (light == null || light.EntityId != id)) return null;
        var time = DateTimeOffset.TryParse(String(e, "time_fired"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) ? date : light?.UpdatedAt ?? DateTimeOffset.MinValue;
        return new(id!, light, light?.UpdatedAt ?? time);
    }
    internal static string? String(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool TryGetInt32Safely(this JsonElement value, out int result) { result = 0; return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out result); }
}

public sealed class HomeAssistantSession : IHomeAssistantSession
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private readonly Uri server;
    private readonly string token;
    private readonly SocketsHttpHandler handler = new() { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient http;
    private readonly HttpMessageInvoker invoker;
    private readonly ClientWebSocket socket = new();
    private readonly List<HomeAssistantChange> earlyChanges = [];
    public HomeAssistantSession(Uri server, string token)
    {
        this.server = server; this.token = token;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl)) throw new ArgumentException("El token no tiene un formato válido.");
        http = new(handler, false) { BaseAddress = server, Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxBytes };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        invoker = new(handler, false);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
    }
    public async Task<IReadOnlyList<HomeAssistantLight>> InitializeAsync(CancellationToken cancellationToken)
    {
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(TimeSpan.FromSeconds(20));
        await socket.ConnectAsync(HomeAssistantAddress.WebSocket(server), invoker, handshake.Token).ConfigureAwait(false);
        using (var required = await ReadAsync(handshake.Token).ConfigureAwait(false))
            if (HomeAssistantJson.String(required.RootElement, "type") != "auth_required") throw Protocol();
        await SendAsync(new { type = "auth", access_token = token }, handshake.Token).ConfigureAwait(false);
        using (var auth = await ReadAsync(handshake.Token).ConfigureAwait(false))
        {
            var type = HomeAssistantJson.String(auth.RootElement, "type");
            if (type == "auth_invalid") throw Auth();
            if (type != "auth_ok") throw Protocol();
        }
        await SendAsync(new { id = 1, type = "subscribe_events", event_type = "state_changed" }, handshake.Token).ConfigureAwait(false);
        while (true)
        {
            using var message = await ReadAsync(handshake.Token).ConfigureAwait(false);
            var root = message.RootElement;
            if (HomeAssistantJson.ParseEvent(root) is { } early)
            {
                if (earlyChanges.Count >= 4096) throw Protocol();
                earlyChanges.Add(early); continue;
            }
            if (HomeAssistantJson.String(root, "type") != "result" || !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var number) || number != 1) throw Protocol();
            if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                throw new HomeAssistantException(HomeAssistantFailure.Authentication, "Home Assistant no permite recibir estados con este token.");
            break;
        }
        // Subscribe first: state changes during the REST snapshot remain queued on the socket.
        using var response = await http.GetAsync("api/states", HttpCompletionOption.ResponseHeadersRead, handshake.Token).ConfigureAwait(false);
        CheckResponse(response);
        using var document = await ReadResponseAsync(response, handshake.Token).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw Protocol();
        return document.RootElement.EnumerateArray().Select(HomeAssistantJson.ParseLight).OfType<HomeAssistantLight>().ToArray();
    }
    public async IAsyncEnumerable<HomeAssistantChange> ObserveAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var early in earlyChanges) yield return early;
        earlyChanges.Clear();
        while (!cancellationToken.IsCancellationRequested)
        {
            using var message = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (HomeAssistantJson.ParseEvent(message.RootElement) is { } change) yield return change;
        }
    }
    public async Task<IReadOnlyList<HomeAssistantLight>> CallServiceAsync(LightServiceRequest request, CancellationToken cancellationToken)
    {
        if (!HomeAssistantContract.IsLight(request.EntityId)) throw new ArgumentException("Solo se controlan entidades light.*.");
        var body = new Dictionary<string, object> { ["entity_id"] = request.EntityId };
        if (request.On && request.BrightnessPercent is { } percent) body["brightness_pct"] = Math.Clamp(percent, 0, 100);
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/services/light/" + (request.On ? "turn_on" : "turn_off")) { Content = JsonContent.Create(body) };
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        CheckResponse(response);
        using var document = await ReadResponseAsync(response, cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw Protocol();
        return document.RootElement.EnumerateArray().Select(HomeAssistantJson.ParseLight).OfType<HomeAssistantLight>().Where(l => l.EntityId == request.EntityId).ToArray();
    }
    private static void CheckResponse(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw Auth();
        if ((int)response.StatusCode is >= 300 and < 400) throw new HomeAssistantException(HomeAssistantFailure.Protocol, "Redirección bloqueada. Revisa la dirección del servidor.");
        if (!response.IsSuccessStatusCode) throw new HomeAssistantException(HomeAssistantFailure.Rejected, "Home Assistant no aceptó la solicitud.");
    }
    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxBytes) throw Protocol();
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > MaxBytes) throw Protocol();
            output.Write(buffer, 0, count);
        }
        return JsonDocument.Parse(output.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
    }
    private async Task<JsonDocument> ReadAsync(CancellationToken ct)
    {
        using var stream = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) throw new HomeAssistantException(HomeAssistantFailure.Connection, "Home Assistant cerró la conexión.");
            if (result.MessageType != WebSocketMessageType.Text || stream.Length + result.Count > MaxBytes) throw Protocol();
            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                var document = JsonDocument.Parse(stream.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
                if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
                document.Dispose(); throw Protocol();
            }
        }
    }
    private Task SendAsync<T>(T value, CancellationToken ct) => socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(value).AsMemory(), WebSocketMessageType.Text, true, ct).AsTask();
    private static HomeAssistantException Auth() => new(HomeAssistantFailure.Authentication, "Token rechazado o sin permisos. Revisa la conexión.");
    private static HomeAssistantException Protocol() => new(HomeAssistantFailure.Protocol, "Respuesta de Home Assistant no compatible.");
    public ValueTask DisposeAsync()
    {
        socket.Abort(); socket.Dispose(); http.Dispose(); invoker.Dispose(); handler.Dispose(); return ValueTask.CompletedTask;
    }
}
