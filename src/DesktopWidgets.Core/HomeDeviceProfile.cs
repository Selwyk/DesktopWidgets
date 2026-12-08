namespace DesktopWidgets.Core;

public enum HomeDeviceKind { Automatic, Sensor, Washer, ProxmoxNode, ProxmoxVm, ProxmoxLxc }
public enum DeviceRole { Power, RunState, Completion, Error, Remaining, Cpu, Memory, Disk, Uptime, LastBackup, BackupDuration, BackupStatus }
public enum ExpectedSystemState { InformOnly, Running, Stopped }

public sealed record HomeDeviceProfile(string EntityId)
{
    public const int MaxProfiles = 1000, DefaultFreshMinutes = 15;
    public HomeDeviceKind Kind { get; init; }
    public Dictionary<DeviceRole, string> Links { get; init; } = [];
    public string? CompletionEventType { get; init; }
    public int FreshMinutes { get; init; } = DefaultFreshMinutes;
    public ExpectedSystemState ExpectedState { get; init; }
    public int ConfirmationSeconds { get; init; } = 30;
    public List<string> Members { get; init; } = [];
    public List<DeviceRole> FractionMetrics { get; init; } = [];
    public static bool IsSystem(HomeDeviceKind kind) => kind is HomeDeviceKind.ProxmoxNode or HomeDeviceKind.ProxmoxVm or HomeDeviceKind.ProxmoxLxc;

    public HomeDeviceProfile? Normalize()
    {
        var domain = HomeEntityCatalog.Domain(EntityId);
        if (domain is not (EntityDomain.MediaPlayer or EntityDomain.Sensor) && !(domain == EntityDomain.BinarySensor && IsSystem(Kind))) return null;
        var kind = Enum.IsDefined(Kind) && (domain == EntityDomain.Sensor || IsSystem(Kind) && domain == EntityDomain.BinarySensor) ? Kind : HomeDeviceKind.Automatic;
        var roles = Roles(domain, kind);
        var links = (Links ?? []).Where(pair => pair.Value != EntityId && roles.Contains(pair.Key)
            && HomeEntityCatalog.Domain(pair.Value) is { } linkedDomain && LinkDomains(pair.Key).Contains(linkedDomain)).DistinctBy(pair => pair.Value, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return this with
        {
            Kind = kind, Links = links, FreshMinutes = Math.Clamp(FreshMinutes, 1, 120),
            ExpectedState = Enum.IsDefined(ExpectedState) ? ExpectedState : ExpectedSystemState.InformOnly,
            ConfirmationSeconds = Math.Clamp(ConfirmationSeconds, 1, 3600),
            Members = IsSystem(kind) ? (Members ?? []).Where(id => id != EntityId && HomeEntityCatalog.Domain(id) is EntityDomain.Sensor or EntityDomain.BinarySensor)
                .Distinct(StringComparer.Ordinal).Take(1000).ToList() : [],
            FractionMetrics = IsSystem(kind) ? (FractionMetrics ?? []).Where(role => role is DeviceRole.Cpu or DeviceRole.Memory or DeviceRole.Disk).Distinct().ToList() : [],
            CompletionEventType = links.TryGetValue(DeviceRole.Completion, out var id) && HomeEntityCatalog.Domain(id) == EntityDomain.Event
                && CompletionEventType?.Trim() is { Length: > 0 and <= 255 } type ? type : null
        };
    }

    public static DeviceRole[] Roles(EntityDomain? domain, HomeDeviceKind kind) => IsSystem(kind)
        ? [DeviceRole.Cpu, DeviceRole.Memory, DeviceRole.Disk, DeviceRole.Uptime, DeviceRole.LastBackup, DeviceRole.BackupDuration, DeviceRole.BackupStatus] : domain switch
    {
        EntityDomain.MediaPlayer => [DeviceRole.Power],
        EntityDomain.Sensor when kind != HomeDeviceKind.Sensor => [DeviceRole.RunState, DeviceRole.Completion, DeviceRole.Error, DeviceRole.Remaining],
        _ => []
    };

    public static EntityDomain[] LinkDomains(DeviceRole role) => role switch
    {
        DeviceRole.Power or DeviceRole.Error => [EntityDomain.BinarySensor],
        DeviceRole.Completion => [EntityDomain.BinarySensor, EntityDomain.Event],
        DeviceRole.BackupStatus => [EntityDomain.BinarySensor, EntityDomain.Sensor],
        _ => [EntityDomain.Sensor]
    };
}
