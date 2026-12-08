using System.Collections.Immutable;

namespace DesktopWidgets.Core;

public sealed record RegistryEntity(string Id, string? AreaId, string? DeviceId, string? Integration, string? Name,
    string? TranslationKey = null, string? UniqueId = null);
public sealed record RegistryDevice(string Id, string? AreaId, string? Name, string? ParentId = null, string? Model = null);
public sealed record RegistryArea(string Id, string Name);
public sealed record EntityRegistryCatalog
{
    public static EntityRegistryCatalog Empty { get; } = new();
    public IReadOnlyDictionary<string, RegistryEntity> Entities { get; init; } = ImmutableDictionary<string, RegistryEntity>.Empty;
    public IReadOnlyDictionary<string, RegistryDevice> Devices { get; init; } = ImmutableDictionary<string, RegistryDevice>.Empty;
    public IReadOnlyDictionary<string, RegistryArea> Areas { get; init; } = ImmutableDictionary<string, RegistryArea>.Empty;
    public bool EntitiesAvailable { get; init; }
    public bool DevicesAvailable { get; init; }
    public bool AreasAvailable { get; init; }
    public bool IsComplete => EntitiesAvailable && DevicesAvailable && AreasAvailable;

    public string? AreaFor(RegistryEntity? entity)
    {
        // An explicit entity area never falls back to the device, even if the area entry is missing.
        if (entity?.AreaId is { } assigned) return assigned;
        var id = entity?.DeviceId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (id != null && visited.Add(id) && Devices.TryGetValue(id, out var device))
        {
            if (device.AreaId != null) return device.AreaId;
            id = device.ParentId;
        }
        return null;
    }
}
