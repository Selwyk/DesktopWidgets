namespace DesktopWidgets.Core;

public enum HomeDeviceKind { Automatic, Sensor, Washer }
public enum DeviceRole { Power, RunState, Completion, Error, Remaining }

public sealed record HomeDeviceProfile(string EntityId)
{
    public const int MaxProfiles = 1000, DefaultFreshMinutes = 15;
    public HomeDeviceKind Kind { get; init; }
    public Dictionary<DeviceRole, string> Links { get; init; } = [];
    public string? CompletionEventType { get; init; }
    public int FreshMinutes { get; init; } = DefaultFreshMinutes;

    public HomeDeviceProfile? Normalize()
    {
        var domain = HomeEntityCatalog.Domain(EntityId);
        if (domain is not (EntityDomain.MediaPlayer or EntityDomain.Sensor)) return null;
        var kind = domain == EntityDomain.Sensor && Enum.IsDefined(Kind) ? Kind : HomeDeviceKind.Automatic;
        var roles = Roles(domain, kind);
        var links = (Links ?? []).Where(pair => pair.Value != EntityId && roles.Contains(pair.Key)
            && HomeEntityCatalog.Domain(pair.Value) is { } linkedDomain && LinkDomains(pair.Key).Contains(linkedDomain)).DistinctBy(pair => pair.Value, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return this with
        {
            Kind = kind, Links = links, FreshMinutes = Math.Clamp(FreshMinutes, 1, 120),
            CompletionEventType = links.TryGetValue(DeviceRole.Completion, out var id) && HomeEntityCatalog.Domain(id) == EntityDomain.Event
                && CompletionEventType?.Trim() is { Length: > 0 and <= 255 } type ? type : null
        };
    }

    public static DeviceRole[] Roles(EntityDomain? domain, HomeDeviceKind kind) => domain switch
    {
        EntityDomain.MediaPlayer => [DeviceRole.Power],
        EntityDomain.Sensor when kind != HomeDeviceKind.Sensor => [DeviceRole.RunState, DeviceRole.Completion, DeviceRole.Error, DeviceRole.Remaining],
        _ => []
    };

    public static EntityDomain[] LinkDomains(DeviceRole role) => role switch
    {
        DeviceRole.Power or DeviceRole.Error => [EntityDomain.BinarySensor],
        DeviceRole.Completion => [EntityDomain.BinarySensor, EntityDomain.Event],
        _ => [EntityDomain.Sensor]
    };
}
