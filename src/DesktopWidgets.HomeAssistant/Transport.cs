using System.Net;
using System.Collections.Immutable;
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
public sealed record HomeAssistantChange(string EntityId, HomeAssistantLight? Light, DateTimeOffset OccurredAt, EntityObservation? Observation = null, bool Removed = false,
    EntityRegistryCatalog? Registry = null);
public sealed record HomeAssistantSnapshot(IReadOnlyList<HomeAssistantLight> Lights, IReadOnlyList<EntityObservation> Entities)
{
    public EntityRegistryCatalog Registry { get; init; } = EntityRegistryCatalog.Empty;
}
public sealed record LightServiceRequest(string EntityId, bool On, int? BrightnessPercent = null);
public interface IHomeAssistantSession : IAsyncDisposable
{
    Task<HomeAssistantSnapshot> InitializeAsync(CancellationToken cancellationToken);
    IAsyncEnumerable<HomeAssistantChange> ObserveAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<HomeAssistantLight>> CallServiceAsync(LightServiceRequest request, CancellationToken cancellationToken);
}
public interface IHomeAssistantSessionFactory { IHomeAssistantSession Create(Uri server, string token); }
public sealed class HomeAssistantSessionFactory : IHomeAssistantSessionFactory
{ public IHomeAssistantSession Create(Uri server, string token) => new HomeAssistantSession(server, token); }

public static class HomeAssistantJson
{
    private static readonly string[] DeviceAttributes = ["icon", "unit_of_measurement", "source", "app_name", "app_id",
        "media_channel", "media_title", "media_content_type", "run_state", "process_state", "current_course", "remain_time",
        "initial_time", "end_time", "run_completed", "error_state", "error_message", "error_msg"];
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
        if (!HomeAssistantContract.IsEntity(id) || !data.TryGetProperty("new_state", out var value)) return null;
        var time = Timestamp(String(e, "time_fired")) ?? DateTimeOffset.MinValue;
        if (value.ValueKind == JsonValueKind.Null)
            return new(id!, null, time, time == DateTimeOffset.MinValue ? null : new(id!, time, false), Removed: true);
        if (ParseObservation(value, time) is not { } observation || observation.EntityId != id) return null;
        var light = ParseLight(value);
        return new(id!, light, observation.UpdatedAt, observation.UpdatedAt == DateTimeOffset.MinValue ? null : observation);
    }
    public static EntityObservation? ParseObservation(JsonElement value, DateTimeOffset fallback = default)
    {
        var id = String(value, "entity_id");
        if (!HomeAssistantContract.IsEntity(id)) return null;
        var state = String(value, "state");
        var updatedAt = Timestamp(String(value, "last_updated")) ?? fallback;
        var attributes = value.TryGetProperty("attributes", out var properties) ? properties : default;
        var name = LimitedAttribute(attributes, "friendly_name") ?? id!;
        var deviceClass = LimitedAttribute(attributes, "device_class");
        var changedAt = Timestamp(String(value, "last_changed"));
        if (updatedAt != default && changedAt > updatedAt) changedAt = null;
        IReadOnlyList<string> eventTypes = [];
        if (id!.StartsWith("event.", StringComparison.Ordinal))
        {
            if (attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty("event_types", out var types) && types.ValueKind == JsonValueKind.Array)
                eventTypes = Array.AsReadOnly(types.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!).Where(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 255).Distinct(StringComparer.Ordinal).Take(128).ToArray());
            var details = new EntityDetails(name, deviceClass, changedAt, eventTypes);
            // An event entity starts at unknown. After a trigger, its state is the occurrence timestamp.
            if (state == "unknown") return new(id, updatedAt, true, Details: details);
            if (Timestamp(state) is not { } occurrenceAt || updatedAt != default && occurrenceAt > updatedAt)
                return new(id, updatedAt, false, state, Details: details);
            return new(id, updatedAt, true, Occurrence: new(occurrenceAt, LimitedAttribute(attributes, "event_type")), Details: details);
        }
        var metadata = new EntityDetails(name, deviceClass, changedAt, eventTypes);
        if (HomeEntityCatalog.Domain(id) is EntityDomain.MediaPlayer or EntityDomain.Sensor)
            metadata = metadata with { Attributes = ReadDeviceAttributes(attributes) };
        return new(id, updatedAt, state is { Length: > 0 and <= 255 } and not ("unknown" or "unavailable"),
            state is { Length: <= 255 } ? state : null, Details: metadata);
    }
    private static IReadOnlyDictionary<string, string>? ReadDeviceAttributes(JsonElement attributes)
    {
        if (attributes.ValueKind != JsonValueKind.Object) return null;
        var result = System.Collections.Immutable.ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var key in DeviceAttributes)
        {
            if (!attributes.TryGetProperty(key, out var property)) continue;
            var value = property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.GetRawText(),
                _ => null
            };
            if (value is { Length: > 0 and <= 255 } && !string.IsNullOrWhiteSpace(value)) result.Add(key, value.Trim());
        }
        return result.Count > 0 ? result.ToImmutable() : null;
    }
    private static string? LimitedAttribute(JsonElement attributes, string name) =>
        String(attributes, name) is { Length: > 0 and <= 255 } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static DateTimeOffset? Timestamp(string? value) => DeviceTime.ReadTimestamp(value);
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
    private int commandId = 1;
    private bool registryDirty;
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
    public async Task<HomeAssistantSnapshot> InitializeAsync(CancellationToken cancellationToken)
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
        // Subscribe first: state changes during the snapshot are buffered while it is awaited.
        // get_states, not GET /api/states: HA omits an unserializable state here, while REST fails as a whole.
        var states = await QueryAsync("get_states", handshake.Token).ConfigureAwait(false)
            ?? throw new HomeAssistantException(HomeAssistantFailure.Rejected, "Home Assistant no entregó la lista de estados.");
        if (states.ValueKind != JsonValueKind.Array) throw Protocol();
        foreach (var eventType in new[] { "entity_registry_updated", "device_registry_updated", "area_registry_updated" })
            await QueryAsync("subscribe_events", handshake.Token, eventType).ConfigureAwait(false);
        var registry = await ReadRegistryAsync(handshake.Token).ConfigureAwait(false);
        return new(
            states.EnumerateArray().Select(HomeAssistantJson.ParseLight).OfType<HomeAssistantLight>().ToArray(),
            states.EnumerateArray().Select(x => HomeAssistantJson.ParseObservation(x)).OfType<EntityObservation>().ToArray()) { Registry = registry };
    }
    private async Task<EntityRegistryCatalog> ReadRegistryAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        ct = deadline.Token;
        registryDirty = false;
        var entities = await QueryAsync("config/entity_registry/list_for_display", ct).ConfigureAwait(false);
        var displaySupported = entities != null;
        // Older HA versions may only implement the full list. Both commands are read-only.
        entities ??= await QueryAsync("config/entity_registry/list", ct).ConfigureAwait(false);
        // Proxmox discovery needs semantic registry keys; never derive metric roles from entity names.
        JsonElement? detailed = null;
        if (displaySupported && RegistryJson.Parse(entities, null, null).Entities.Values.Any(entity => ProxmoxSystems.IsIntegration(entity.Integration)))
        {
            detailed = await QueryAsync("config/entity_registry/list", ct).ConfigureAwait(false);
        }
        var devices = await QueryAsync("config/device_registry/list", ct).ConfigureAwait(false);
        var areas = await QueryAsync("config/area_registry/list", ct).ConfigureAwait(false);
        var catalog = RegistryJson.Parse(entities, devices, areas);
        if (detailed?.ValueKind == JsonValueKind.Array)
        {
            var enriched = catalog.Entities.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            foreach (var (id, entity) in RegistryJson.Parse(detailed, null, null).Entities)
                if (ProxmoxSystems.IsIntegration(entity.Integration)) enriched[id] = enriched.TryGetValue(id, out var display)
                    ? display with { TranslationKey = entity.TranslationKey, UniqueId = entity.UniqueId,
                        DeviceId = display.DeviceId ?? entity.DeviceId, Name = display.Name ?? entity.Name } : entity;
            catalog = catalog with { Entities = enriched.ToImmutableDictionary(StringComparer.Ordinal) };
        }
        return catalog;
    }
    private async Task<JsonElement?> QueryAsync(string type, CancellationToken ct, string? eventType = null)
    {
        var id = ++commandId;
        object request = eventType == null ? new { id, type } : new { id, type, event_type = eventType };
        await SendAsync(request, ct).ConfigureAwait(false);
        while (true)
        {
            using var message = await ReadAsync(ct).ConfigureAwait(false);
            var root = message.RootElement;
            if (root.TryGetProperty("id", out var responseId) && responseId.ValueKind == JsonValueKind.Number
                && responseId.TryGetInt32(out var number) && number == id && HomeAssistantJson.String(root, "type") == "result")
            {
                return root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True && root.TryGetProperty("result", out var result)
                    ? result.Clone() : null;
            }
            Buffer(root);
        }
    }
    private void Buffer(JsonElement root)
    {
        if (HomeAssistantJson.ParseEvent(root) is { } change)
        {
            if (earlyChanges.Count >= 4096) throw Protocol();
            earlyChanges.Add(change);
        }
        if (root.TryGetProperty("event", out var ev) && HomeAssistantJson.String(ev, "event_type") is
            "entity_registry_updated" or "device_registry_updated" or "area_registry_updated") registryDirty = true;
    }
    public async IAsyncEnumerable<HomeAssistantChange> ObserveAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            foreach (var early in earlyChanges) yield return early;
            earlyChanges.Clear();
            if (registryDirty)
            {
                var registry = await ReadRegistryAsync(cancellationToken).ConfigureAwait(false);
                yield return new("", null, default, Registry: registry);
                continue;
            }
            using var message = await ReadAsync(cancellationToken).ConfigureAwait(false);
            Buffer(message.RootElement);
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
