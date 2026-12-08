using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopWidgets.Core;

public enum BarOrientation { Horizontal, Vertical }
public enum UiScale { Small, Normal, Large }
public enum WidgetPresentation { Auto, IconOnly, IconAndValue, ValueOnly }
public sealed class WidgetInstance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = WidgetCatalog.Volume;
    public string Alias { get; set; } = "";
    public WidgetPresentation Presentation { get; set; }
    public Dictionary<string, string> Settings { get; set; } = [];
}
public sealed class BarConfiguration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Audio";
    public BarOrientation Orientation { get; set; }
    public UiScale Scale { get; set; }
    public bool Expanded { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool IsOpen { get; set; } = true;
    // Native desktop coordinates, not WPF DIP; null means choose a safe initial position.
    public double? X { get; set; }
    public double? Y { get; set; }
    public string Monitor { get; set; } = "";
    public MonitorPlacement? PlacementAnchor { get; set; }
    public List<WidgetInstance> Compact { get; set; } = [];
    public List<WidgetInstance> ExpandedWidgets { get; set; } = [];
    public BarConfiguration Clone() => JsonSerializer.Deserialize<BarConfiguration>(JsonSerializer.Serialize(this, ConfigurationJson.Options), ConfigurationJson.Options)!;
}
public sealed class AppConfiguration
{
    public const int CurrentVersion = 6;
    public int Version { get; set; } = CurrentVersion;
    public List<BarConfiguration> Bars { get; set; } = [];
    public HomeAssistantConnectionSettings HomeAssistant { get; set; } = new();
    public bool NotificationsEnabled { get; set; } = true;
    public List<NotificationRule> NotificationRules { get; set; } = [];
    public List<HomeDeviceProfile> HomeDevices { get; set; } = [];
    public static AppConfiguration Default() => new() { Bars = [BarTemplates.Create("Audio")] };

    public void Normalize()
    {
        Bars ??= [];
        HomeAssistant ??= new();
        HomeAssistant.ServerUrl = Clean(HomeAssistant.ServerUrl, "", 2048);
        NotificationRules = (NotificationRules ?? []).OfType<NotificationRule>().Select(rule => rule.Normalize())
            .Where(rule => rule.EntityId.Length > 0).DistinctBy(rule => rule.Condition)
            .Take(NotificationRule.MaxRules).ToList();
        HomeDevices = (HomeDevices ?? []).OfType<HomeDeviceProfile>().Select(profile => profile.Normalize())
            .Where(profile => profile != null).OfType<HomeDeviceProfile>().DistinctBy(profile => profile.EntityId, StringComparer.Ordinal)
            .Take(HomeDeviceProfile.MaxProfiles).ToList();
        if (Bars.Count > 100) throw new InvalidDataException("Demasiadas barras (máximo 100).");
        var ids = new HashSet<Guid>();
        foreach (var bar in Bars)
        {
            if (bar is null) throw new InvalidDataException("Barra inválida.");
            if (bar.Id == Guid.Empty || !ids.Add(bar.Id)) { bar.Id = Guid.NewGuid(); ids.Add(bar.Id); }
            bar.Name = Clean(bar.Name, "Barra", 80);
            bar.Monitor = Clean(bar.Monitor, "", 256);
            if (!Enum.IsDefined(bar.Orientation)) bar.Orientation = BarOrientation.Horizontal;
            if (!Enum.IsDefined(bar.Scale)) bar.Scale = UiScale.Small;
            if (bar.X is { } x && (!double.IsFinite(x) || Math.Abs(x) > 1_000_000)) bar.X = null;
            if (bar.Y is { } y && (!double.IsFinite(y) || Math.Abs(y) > 1_000_000)) bar.Y = null;
            if (bar.PlacementAnchor is { } anchor && !anchor.IsValid) bar.PlacementAnchor = null;
            bar.Compact = NormalizeWidgets(bar.Compact);
            bar.ExpandedWidgets = NormalizeWidgets(bar.ExpandedWidgets);
        }
    }
    private static List<WidgetInstance> NormalizeWidgets(List<WidgetInstance>? widgets)
    {
        var result = new List<WidgetInstance>();
        var ids = new HashSet<Guid>();
        foreach (var item in (widgets ?? []).Take(20))
        {
            if (item is null) continue;
            if (item.Id == Guid.Empty || !ids.Add(item.Id)) { item.Id = Guid.NewGuid(); ids.Add(item.Id); }
            item.Type = Clean(item.Type, "unknown", 120); // Preserve future/unknown types; UI reports unavailable.
            item.Alias = Clean(item.Alias, "", 80);
            if (!Enum.IsDefined(item.Presentation)) item.Presentation = WidgetPresentation.Auto;
            item.Settings ??= [];
            if (item.Settings.Count > 32) throw new InvalidDataException("Configuración de módulo demasiado grande.");
            result.Add(item);
        }
        return result;
    }
    private static string Clean(string? value, string fallback, int max)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return text[..Math.Min(text.Length, max)];
    }
}
public static class ConfigurationJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
}
public sealed record WidgetDefinition(string Type, string Name, string ProviderId, string Description);
public static class WidgetCatalog
{
    public const string Proxmox = "HomeAssistant.Proxmox";
    public const string Volume = "audio.output.volume", Device = "audio.output.device", Microphone = "audio.input.mute";
    public const string Light = "HomeAssistant.Light", LightCount = "HomeAssistant.LightCount", ConnectionStatus = "HomeAssistant.ConnectionStatus";
    public const string HomeEntity = "HomeAssistant.Entity";
    public static readonly IReadOnlyList<WidgetDefinition> All = [
        new(Volume, "Volumen de salida", "audio", "Volumen maestro y mute del endpoint predeterminado"),
        new(Device, "Dispositivo de salida", "audio", "Nombre del dispositivo multimedia predeterminado"),
        new(Microphone, "Micrófono (endpoint)", "audio", "Mute del endpoint; no representa Teams/Discord ni actividad"),
        new(Light, "Luz individual", "homeassistant", "Entidad light.* de Home Assistant"),
        new(LightCount, "Contador de luces", "homeassistant", "Encendidas respecto al conjunto elegido"),
        new(ConnectionStatus, "Conexión Home Assistant", "homeassistant", "Estado de la conexión compartida"),
        new(HomeEntity, "Entidad de solo lectura", "homeassistant", "Sensor, alarma, evento o reproductor de Home Assistant"),
        new(Proxmox, "Monitorización · Proxmox", "homeassistant", "Nodo, VM o LXC de solo lectura mediante Home Assistant")];
    public static WidgetDefinition? Find(string type) => All.FirstOrDefault(x => x.Type == type);
    public static bool IsHomeAssistant(string type) => Find(type)?.ProviderId == "homeassistant";
    public static WidgetPresentation ResolvePresentation(WidgetInstance widget) => widget.Presentation != WidgetPresentation.Auto ? widget.Presentation : widget.Type is Light or HomeEntity ? WidgetPresentation.IconOnly : WidgetPresentation.IconAndValue;
}
public static class BarTemplates
{
    public static readonly string[] Names = ["Audio", "Luces", "Mi escritorio"];
    public static BarConfiguration Create(string template) => template switch
    {
        "Luces" => new() { Name = template },
        "Mi escritorio" => new() { Name = template, Compact = [new() { Type = WidgetCatalog.Volume }], ExpandedWidgets = [new() { Type = WidgetCatalog.Device }, new() { Type = WidgetCatalog.Volume }, new() { Type = WidgetCatalog.Microphone }] },
        _ => new() { Name = "Audio", Compact = [new() { Type = WidgetCatalog.Volume }, new() { Type = WidgetCatalog.Microphone }], ExpandedWidgets = [new() { Type = WidgetCatalog.Volume }, new() { Type = WidgetCatalog.Microphone }] }
    };
}
