using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Text.Json;

namespace DesktopWidgets.Core;

public sealed class HomeAssistantConnectionSettings
{
    public string ServerUrl { get; set; } = "";
    public bool Enabled { get; set; }
}
public enum HomeAssistantConnectionState { Unconfigured, Connecting, Connected, Reconnecting, Disconnected, AuthenticationFailed }
public enum LightPowerState { Unknown, Unavailable, Off, On }
public sealed record HomeAssistantLight(string EntityId, string Name, LightPowerState Power, int? BrightnessPercent, bool SupportsBrightness, DateTimeOffset UpdatedAt);
public sealed record LightOperation(bool Pending, string? Error = null);
public sealed record HomeAssistantViewState(HomeAssistantConnectionState Connection, IReadOnlyDictionary<string, HomeAssistantLight> Lights, IReadOnlyDictionary<string, LightOperation> Operations, string? Error = null)
{
    public IReadOnlyDictionary<string, EntityObservation> Entities { get; init; } = ImmutableDictionary<string, EntityObservation>.Empty;
    public EntityRegistryCatalog Registry { get; init; } = EntityRegistryCatalog.Empty;
    public static HomeAssistantViewState Empty { get; } = new(HomeAssistantConnectionState.Unconfigured, new ReadOnlyDictionary<string, HomeAssistantLight>(new Dictionary<string, HomeAssistantLight>()), new ReadOnlyDictionary<string, LightOperation>(new Dictionary<string, LightOperation>()));
}
public sealed record LightActionResult(bool Success, string? Error = null);
public interface IHomeAssistantProvider : IWidgetProvider
{
    HomeAssistantViewState State { get; }
    Task ConfigureAsync(HomeAssistantConnectionSettings settings, string? token, CancellationToken cancellationToken = default);
    Task<LightActionResult> ToggleAsync(string entityId, CancellationToken cancellationToken = default);
    Task<LightActionResult> SetPowerAsync(string entityId, bool on, CancellationToken cancellationToken = default);
    Task<LightActionResult> SetBrightnessAsync(string entityId, int percent, CancellationToken cancellationToken = default);
}
public interface IHomeAssistantCredentialStore
{
    bool HasToken(Uri server);
    string? ReadToken(Uri server);
    void SaveToken(Uri server, string token);
    void DeleteToken(Uri server);
}
public static class HomeAssistantAddress
{
    public static Uri Parse(string text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Usa una dirección http:// o https:// sin usuario, token, parámetros ni fragmentos.");
        var builder = new UriBuilder(uri) { Path = uri.AbsolutePath.TrimEnd('/') + "/" };
        return builder.Uri;
    }
    public static Uri WebSocket(Uri server)
    {
        var uri = new UriBuilder(new Uri(server, "api/websocket")) { Scheme = server.Scheme == "https" ? "wss" : "ws" };
        return uri.Uri;
    }
}
public static class HomeAssistantContract
{
    public static bool IsLight(string? id) => id is { Length: > 6 and <= 255 } && id.StartsWith("light.", StringComparison.Ordinal) && id.AsSpan(6).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789_".AsSpan()) < 0;
    public static bool IsEntity(string? id)
    {
        if (id is not { Length: >= 3 and <= 255 }) return false;
        var separator = id.IndexOf('.');
        const string characters = "abcdefghijklmnopqrstuvwxyz0123456789_";
        return separator > 0 && separator < id.Length - 1
            && id.AsSpan(0, separator).IndexOfAnyExcept(characters) < 0
            && id.AsSpan(separator + 1).IndexOfAnyExcept(characters) < 0;
    }
}
public static class HomeAssistantWidgetSettings
{
    public const string EntityId = "entity_id", EntityIds = "entity_ids", ClickAction = "click_action";
    public static string? GetLightId(WidgetInstance widget) => widget.Settings.TryGetValue(EntityId, out var id) && HomeAssistantContract.IsLight(id) ? id : null;
    public static string? GetIndicatorId(WidgetInstance widget) => widget.Type switch
    {
        WidgetCatalog.Proxmox when widget.Settings.TryGetValue(EntityId, out var systemId)
            && HomeEntityCatalog.Domain(systemId) is EntityDomain.Sensor or EntityDomain.BinarySensor => systemId,
        WidgetCatalog.Light => GetLightId(widget),
        WidgetCatalog.HomeEntity when widget.Settings.TryGetValue(EntityId, out var id)
            && HomeEntityCatalog.Domain(id) is not (null or EntityDomain.Light) => id,
        _ => null
    };
    public static bool CanToggleOnClick(WidgetInstance widget) => widget.Settings.GetValueOrDefault(ClickAction) == "toggle";
    public static IReadOnlyList<string> GetLightIds(WidgetInstance widget)
    {
        if (!widget.Settings.TryGetValue(EntityIds, out var json)) return [];
        try { return (JsonSerializer.Deserialize<string[]>(json) ?? []).Where(HomeAssistantContract.IsLight).Distinct(StringComparer.Ordinal).Take(1000).ToArray(); }
        catch (JsonException) { return []; }
    }
    public static void SetLightIds(WidgetInstance widget, IEnumerable<string> ids)
    {
        var values = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (values.Length > 1000 || values.Any(id => !HomeAssistantContract.IsLight(id))) throw new ArgumentException("Selecciona solo entidades light.*.");
        widget.Settings[EntityIds] = JsonSerializer.Serialize(values);
    }
}
public sealed record LightWidgetView(string? EntityId, string Name, LightPowerState Power, int? BrightnessPercent, bool SupportsBrightness, bool CanControl, bool Pending, string? Error);
public static class HomeAssistantPresentation
{
    public static string ConnectionText(HomeAssistantConnectionState state) => state switch
    {
        HomeAssistantConnectionState.Connected => "Conectado", HomeAssistantConnectionState.Connecting => "Conectando…", HomeAssistantConnectionState.Reconnecting => "Reconectando…", HomeAssistantConnectionState.AuthenticationFailed => "Token rechazado", HomeAssistantConnectionState.Unconfigured => "Sin configurar", _ => "Sin conexión"
    };
    public static string PowerText(LightPowerState state) => state switch { LightPowerState.On => "Encendida", LightPowerState.Off => "Apagada", LightPowerState.Unavailable => "No disponible", _ => "Desconocido" };
    public static LightWidgetView Light(HomeAssistantViewState state, WidgetInstance widget)
    {
        var id = HomeAssistantWidgetSettings.GetLightId(widget);
        var light = id != null ? state.Lights.GetValueOrDefault(id) : null;
        var operation = id != null ? state.Operations.GetValueOrDefault(id) : null;
        var connected = state.Connection == HomeAssistantConnectionState.Connected;
        var power = connected ? light?.Power ?? LightPowerState.Unknown : LightPowerState.Unknown;
        var name = widget.Alias.Length > 0 ? widget.Alias : light?.Name ?? id ?? "Selecciona una luz";
        return new(id, name, power, connected ? light?.BrightnessPercent : null, light?.SupportsBrightness ?? false, connected && (power is LightPowerState.On or LightPowerState.Off) && operation?.Pending != true, operation?.Pending == true, operation?.Error ?? (!connected ? state.Error : null));
    }
    public static string LightTooltip(HomeAssistantViewState state, WidgetInstance widget)
    {
        var view = Light(state, widget);
        var actual = view.EntityId != null ? state.Lights.GetValueOrDefault(view.EntityId) : null;
        return view.Name + (actual != null && actual.Name != view.Name ? "\n" + actual.Name : "") + (view.EntityId == null ? "" : "\n" + view.EntityId) + "\n" + PowerText(view.Power) + (view.BrightnessPercent is { } b ? $" · {b}%" : "") + "\nHA: " + ConnectionText(state.Connection) + (view.Pending ? "\nEsperando confirmación…" : "") + (view.Error == null ? "" : "\n" + view.Error) + (HomeAssistantWidgetSettings.CanToggleOnClick(widget) ? "\nClic: alternar" : "\nClic: solo información");
    }
    public static string CountText(HomeAssistantViewState state, WidgetInstance widget)
    {
        var ids = HomeAssistantWidgetSettings.GetLightIds(widget);
        if (ids.Count == 0) return "0/0";
        if (state.Connection != HomeAssistantConnectionState.Connected) return "?/" + ids.Count;
        var known = ids.Select(id => state.Lights.GetValueOrDefault(id)?.Power ?? LightPowerState.Unknown).ToArray();
        return known.Count(s => s == LightPowerState.On) + "/" + ids.Count + (known.Any(s => s is LightPowerState.Unknown or LightPowerState.Unavailable) ? " ?" : "");
    }
}
