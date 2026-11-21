namespace DesktopWidgets.Core;

public enum EntityDomain { Light, BinarySensor, Alarm, Event, MediaPlayer, Sensor }
public sealed record EntityDetails(string Name, string? DeviceClass, DateTimeOffset? ChangedAt, IReadOnlyList<string> EventTypes)
{
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }
}
public sealed record EntityChoice(string Id, string Name, EntityDomain Domain)
{
    public string Label => Name == Id ? Id : Name + " · " + Id;
}

public static class HomeEntityCatalog
{
    public static EntityDomain? Domain(string? id)
    {
        if (id == null || !HomeAssistantContract.IsEntity(id)) return null;
        return id[..id.IndexOf('.')] switch
        {
            "light" => EntityDomain.Light,
            "binary_sensor" => EntityDomain.BinarySensor,
            "alarm_control_panel" => EntityDomain.Alarm,
            "event" => EntityDomain.Event,
            "media_player" => EntityDomain.MediaPlayer,
            "sensor" => EntityDomain.Sensor,
            _ => null
        };
    }

    public static string Name(HomeAssistantViewState state, string id)
    {
        var name = state.Entities.GetValueOrDefault(id)?.Details?.Name ?? state.Lights.GetValueOrDefault(id)?.Name;
        return string.IsNullOrWhiteSpace(name) || name == id ? state.Registry.Entities.GetValueOrDefault(id)?.Name ?? id : name;
    }

    public static IReadOnlyList<EntityChoice> Search(HomeAssistantViewState state, IEnumerable<string> saved,
        IEnumerable<EntityDomain> domains, string query)
    {
        var allowed = domains.ToHashSet();
        var term = query.Trim();
        return state.Entities.Keys.Concat(state.Lights.Keys).Concat(state.Registry.Entities.Keys).Concat(saved).Distinct(StringComparer.Ordinal)
            .Select(id => Domain(id) is { } domain && allowed.Contains(domain) ? new EntityChoice(id, Name(state, id), domain) : null)
            .OfType<EntityChoice>()
            .Where(choice => choice.Id.Contains(term, StringComparison.OrdinalIgnoreCase)
                || choice.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(choice => choice.Id, StringComparer.Ordinal)
            .ToArray();
    }
}
