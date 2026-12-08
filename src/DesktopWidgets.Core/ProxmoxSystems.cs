using System.Globalization;

namespace DesktopWidgets.Core;

public sealed record ProxmoxCandidate(RegistryDevice Device, HomeDeviceKind? Kind, IReadOnlyList<RegistryEntity> Entities)
{
    public string Label => (Device.Name ?? Device.Id) + " · " + (Kind is { } kind ? ProxmoxSystems.KindLabel(kind) : "Tipo por confirmar");
}
public enum SystemRunState { Unknown, Unavailable, Running, Stopped, Paused, Suspended, HomeAssistantLost }
public sealed record SystemMetric(string Text, double? Percent = null);
public sealed record SystemReading(SystemRunState State, bool Unexpected, IReadOnlyDictionary<DeviceRole, SystemMetric> Metrics);

public static class ProxmoxSystems
{
    public const string UnexpectedStop = "system_unexpected_stop", UnexpectedStart = "system_unexpected_start",
        Unavailable = "system_unavailable", NodeUnresponsive = "system_node_unresponsive", Recovered = "system_recovered";
    public static readonly string[] Signals = [UnexpectedStop, UnexpectedStart, Unavailable, NodeUnresponsive, Recovered];
    public static string SignalLabel(string signal) => signal switch
    {
        UnexpectedStop => "Parada inesperada confirmada", UnexpectedStart => "Inicio inesperado confirmado",
        Unavailable => "Pérdida de disponibilidad confirmada", NodeUnresponsive => "Nodo sin respuesta confirmada",
        Recovered => "Recuperación tras incidencia confirmada", _ => signal
    };
    public static string KindLabel(HomeDeviceKind kind) => kind switch { HomeDeviceKind.ProxmoxNode => "Nodo Proxmox", HomeDeviceKind.ProxmoxLxc => "Contenedor LXC", _ => "Máquina virtual QEMU" };
    public static string RoleLabel(DeviceRole role) => role switch
    {
        DeviceRole.Cpu => "CPU", DeviceRole.Memory => "Memoria", DeviceRole.Disk => "Disco", DeviceRole.Uptime => "Uptime",
        DeviceRole.LastBackup => "Última copia", DeviceRole.BackupDuration => "Duración de copia", DeviceRole.BackupStatus => "Estado de copia", _ => role.ToString()
    };
    // The custom integration renamed its domain to proxmoxve_custom in 6.0; the official one keeps proxmoxve.
    public static bool IsIntegration(string? integration) => integration is "proxmoxve" or "proxmoxve_custom";
    public static IReadOnlyList<ProxmoxCandidate> Discover(EntityRegistryCatalog registry) => registry.Entities.Values
        .Where(entity => IsIntegration(entity.Integration) && entity.DeviceId != null)
        .GroupBy(entity => entity.DeviceId!, StringComparer.Ordinal)
        .Where(group => registry.Devices.ContainsKey(group.Key))
        .Select(group =>
        {
            var device = registry.Devices[group.Key];
            HomeDeviceKind? kind = device.Model switch { "Node" => HomeDeviceKind.ProxmoxNode, "VM" or "QEMU" => HomeDeviceKind.ProxmoxVm, "Container" or "LXC" => HomeDeviceKind.ProxmoxLxc,
                _ => group.Any(entity => Key(entity) == "node_status") ? HomeDeviceKind.ProxmoxNode : null };
            return new ProxmoxCandidate(device, kind, group.ToArray());
        }).Where(candidate => candidate.Kind != null || candidate.Entities.Any(entity => Key(entity) is "status" or "node_status" or "status_raw"))
        .OrderBy(candidate => candidate.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();

    // These are official integration description keys, never entity_id/name patterns.
    private static string? Key(RegistryEntity entity)
    {
        if (!IsIntegration(entity.Integration)) return null;
        var keys = new[] { "status", "node_status", "status_raw", "cpu_used", "memory_used_perc", "memory_used", "disk_used_perc", "uptime", "last_backup", "backup_duration", "backup_status", "backup_running",
            "node_cpu", "vm_cpu", "container_cpu", "node_memory_percentage", "vm_memory_percentage", "container_memory_percentage",
            "node_memory", "vm_memory", "container_memory", "node_disk", "vm_disk", "container_disk", "node_uptime", "vm_uptime", "container_uptime",
            "node_backup_last_backup", "node_backup_duration", "node_backup_status" };
        return entity.TranslationKey != null ? keys.FirstOrDefault(key => entity.TranslationKey == key)
            : keys.OrderByDescending(key => key.Length).FirstOrDefault(key => entity.UniqueId?.EndsWith("_" + key, StringComparison.Ordinal) == true);
    }
    public static IReadOnlyList<RegistryEntity> StateCandidates(ProxmoxCandidate candidate, HomeAssistantViewState state) => candidate.Entities
        .Where(entity => Key(entity) is "status" or "node_status" or "status_raw"
            || entity.TranslationKey == null && Key(entity) == null && state.Entities.GetValueOrDefault(entity.Id)?.Details?.DeviceClass == "running").ToArray();
    public static IReadOnlyList<RegistryEntity> MetricCandidates(ProxmoxCandidate candidate, DeviceRole role) => candidate.Entities.Where(entity =>
    {
        var key = Key(entity);
        return role switch
        {
            DeviceRole.Cpu => key is "cpu_used" or "node_cpu" or "vm_cpu" or "container_cpu",
            DeviceRole.Memory => key is "memory_used_perc" or "memory_used" or "node_memory_percentage" or "vm_memory_percentage" or "container_memory_percentage" or "node_memory" or "vm_memory" or "container_memory",
            DeviceRole.Disk => key is "disk_used_perc" or "node_disk" or "vm_disk" or "container_disk",
            DeviceRole.Uptime => key is "uptime" or "node_uptime" or "vm_uptime" or "container_uptime",
            DeviceRole.LastBackup => key is "last_backup" or "node_backup_last_backup", DeviceRole.BackupDuration => key is "backup_duration" or "node_backup_duration",
            DeviceRole.BackupStatus => key is "backup_status" or "node_backup_status" or "backup_running", _ => false
        };
    }).ToArray();
    public static SystemRunState RunState(EntityObservation? entity, HomeDeviceKind kind)
    {
        if (entity == null || entity.Value == "unknown") return SystemRunState.Unknown;
        if (!entity.Available || entity.Value == "unavailable") return SystemRunState.Unavailable;
        return entity.Value?.ToLowerInvariant() switch
        {
            "on" or "running" or "online" => SystemRunState.Running,
            "off" or "stopped" or "offline" => SystemRunState.Stopped,
            "paused" when kind != HomeDeviceKind.ProxmoxNode => SystemRunState.Paused,
            "suspended" when kind != HomeDeviceKind.ProxmoxNode => SystemRunState.Suspended,
            _ => SystemRunState.Unknown
        };
    }
    public static string StateLabel(SystemRunState state, HomeDeviceKind kind) => state switch
    {
        SystemRunState.Running => kind == HomeDeviceKind.ProxmoxNode ? "Disponible" : "Ejecutándose",
        SystemRunState.Stopped => kind == HomeDeviceKind.ProxmoxNode ? "No responde (fuente explícita)" : "Detenida",
        SystemRunState.Paused => "Pausada", SystemRunState.Suspended => "Suspendida", SystemRunState.Unavailable => "No disponible",
        SystemRunState.HomeAssistantLost => "Conexión Home Assistant perdida", _ => "Estado desconocido"
    };
    public static string? Incident(HomeDeviceProfile profile, SystemRunState state) => state switch
    {
        SystemRunState.Unavailable => Unavailable,
        SystemRunState.Stopped when profile.Kind == HomeDeviceKind.ProxmoxNode => NodeUnresponsive,
        SystemRunState.Stopped when profile.ExpectedState == ExpectedSystemState.Running => UnexpectedStop,
        SystemRunState.Running when profile.ExpectedState == ExpectedSystemState.Stopped => UnexpectedStart,
        _ => null
    };
    public static SystemMetric? Metric(EntityObservation? entity, DeviceRole role, bool fraction, DateTimeOffset now)
    {
        if (entity?.Available != true || entity.Value is not { } value) return null;
        var unit = HomeDeviceProjection.Get(entity, "unit_of_measurement")?.Trim();
        if (role == DeviceRole.LastBackup && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var backup)
            && backup <= now && backup > DateTimeOffset.UnixEpoch) return new(backup.LocalDateTime.ToString("g"));
        if (role == DeviceRole.Uptime && entity.Details?.DeviceClass is "timestamp" or "uptime"
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since) && since <= now && since > DateTimeOffset.UnixEpoch)
            return new(DeviceTime.FormatDuration(now - since));
        if (role == DeviceRole.BackupStatus)
            return value is "on" or "off" && entity.Details?.DeviceClass == "problem" ? new(value == "on" ? "Error de copia" : "Sin error de copia")
                : value is "on" or "off" && entity.Details?.DeviceClass == "running" ? new(value == "on" ? "Copia en curso" : "Sin copia en curso") : new(value);
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || number < 0) return null;
        if (role is DeviceRole.Uptime or DeviceRole.BackupDuration)
        {
            var seconds = unit switch { "s" => number, "min" => number * 60, "h" => number * 3600, "d" => number * 86400, _ => double.NaN };
            return double.IsFinite(seconds) && seconds < TimeSpan.MaxValue.TotalSeconds ? new(DeviceTime.FormatDuration(TimeSpan.FromSeconds(seconds))) : null;
        }
        if (role is not (DeviceRole.Cpu or DeviceRole.Memory or DeviceRole.Disk)) return null;
        if (unit == "%" || fraction)
        {
            if (fraction) { if (number > 1 || unit is not (null or "" or "ratio")) return null; number *= 100; }
            return number <= 100 ? new(number.ToString("0.#", CultureInfo.CurrentCulture) + " %", number) : null;
        }
        return unit is "B" or "kB" or "MB" or "GB" or "TB" or "KiB" or "MiB" or "GiB" or "TiB"
            ? new(number.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit) : null;
    }
    public static SystemReading Read(HomeDeviceProfile profile, IReadOnlyDictionary<string, EntityObservation> raw, DateTimeOffset now, bool connected = true)
    {
        var state = connected ? RunState(raw.GetValueOrDefault(profile.EntityId), profile.Kind) : SystemRunState.HomeAssistantLost;
        var metrics = new Dictionary<DeviceRole, SystemMetric>();
        if (connected)
            foreach (var (role, id) in profile.Links)
                if (Metric(raw.GetValueOrDefault(id), role, profile.FractionMetrics.Contains(role), now) is { } metric) metrics[role] = metric;
        return new(state, state != SystemRunState.Unavailable && Incident(profile, state) != null, metrics);
    }
}
