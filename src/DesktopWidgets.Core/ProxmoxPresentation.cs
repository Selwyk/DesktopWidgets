namespace DesktopWidgets.Core;

public sealed record SystemDisplay(string Name, string Status, string Color, string Compact, string Tooltip,
    IReadOnlyDictionary<DeviceRole, SystemMetric> Metrics, IReadOnlyList<string> Members);
public static class ProxmoxPresentation
{
    public static SystemDisplay Describe(HomeAssistantViewState state, WidgetInstance widget, IReadOnlyList<HomeDeviceProfile> profiles, DateTimeOffset now)
    {
        var id = HomeAssistantWidgetSettings.GetIndicatorId(widget);
        var profile = profiles.FirstOrDefault(profile => profile.EntityId == id);
        var name = widget.Alias.Length > 0 ? widget.Alias : id == null ? "Proxmox" : HomeEntityCatalog.Name(state, id);
        if (profile == null || !HomeDeviceProfile.IsSystem(profile.Kind)) return new(name, "Configura el sistema", "#94A3B8", name + " · ?", name + "\nSin perfil de monitorización", new Dictionary<DeviceRole, SystemMetric>(), []);
        var connected = state.Connection == HomeAssistantConnectionState.Connected;
        var reading = ProxmoxSystems.Read(profile, state.Entities, now, connected);
        var status = ProxmoxSystems.StateLabel(reading.State, profile.Kind);
        var color = reading.Unexpected || reading.State == SystemRunState.Unavailable ? "#D6AA72"
            : reading.State == SystemRunState.Running ? widget.Settings.GetValueOrDefault(EntityPresentation.ActiveColorSetting) ?? "#84BAA0"
            : reading.State == SystemRunState.Stopped ? widget.Settings.GetValueOrDefault(EntityPresentation.InactiveColorSetting) ?? "#94A3B8" : "#94A3B8";
        if (!EntityPresentation.IsColor(color)) color = "#94A3B8";
        var expectation = profile.ExpectedState switch { ExpectedSystemState.Running => "Debe estar encendida", ExpectedSystemState.Stopped => "Debe estar apagada", _ => "Solo informar" };
        var lines = new List<string> { name, id!, ProxmoxSystems.KindLabel(profile.Kind), "Estado: " + status, "Expectativa: " + expectation };
        lines.AddRange(reading.Metrics.Select(pair => ProxmoxSystems.RoleLabel(pair.Key) + ": " + pair.Value.Text));
        var memberLines = new List<string>(); var active = 0; var unknown = 0;
        var byId = profiles.ToLookup(p => p.EntityId, StringComparer.Ordinal);
        foreach (var member in profile.Members)
        {
            var memberProfile = byId[member].FirstOrDefault() ?? new(member) { Kind = HomeDeviceKind.ProxmoxVm };
            var value = ProxmoxSystems.Read(memberProfile, state.Entities, now, connected);
            if (value.State == SystemRunState.Running) active++;
            else if (value.State is SystemRunState.Unknown or SystemRunState.Unavailable or SystemRunState.HomeAssistantLost) unknown++;
            memberLines.Add(HomeEntityCatalog.Name(state, member) + " · " + ProxmoxSystems.StateLabel(value.State, memberProfile.Kind)
                + string.Concat(value.Metrics.Where(pair => pair.Key is DeviceRole.Cpu or DeviceRole.Memory).Select(pair => " · " + ProxmoxSystems.RoleLabel(pair.Key) + " " + pair.Value.Text)));
        }
        var compact = name;
        if (profile.Kind == HomeDeviceKind.ProxmoxNode && widget.Settings.GetValueOrDefault("system_counter") != "false")
        {
            compact += " · " + (connected ? active.ToString() : "?") + "/" + profile.Members.Count + (connected && unknown > 0 ? " ?" : "");
            lines.Add("Sistemas seleccionados: " + active + " activos / " + profile.Members.Count + (unknown > 0 ? " · " + unknown + " sin estado confirmado" : ""));
        }
        else compact += " · " + status;
        if (Enum.TryParse<DeviceRole>(widget.Settings.GetValueOrDefault("system_compact_metric"), out var metricRole)
            && metricRole is DeviceRole.Cpu or DeviceRole.Memory && reading.Metrics.TryGetValue(metricRole, out var metric)) compact += " · " + metric.Text;
        lines.Add("Confirmación de avisos: " + profile.ConfirmationSeconds + " s · solo mientras Desktop Widgets está abierto");
        lines.Add("HA: " + HomeAssistantPresentation.ConnectionText(state.Connection)); lines.AddRange(memberLines);
        return new(name, status, color, compact, string.Join('\n', lines), reading.Metrics, memberLines);
    }
}
