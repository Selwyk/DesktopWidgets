namespace DesktopWidgets.Core;

public enum NotificationScope { CurrentBar, AllBars, OtherEntities }
public readonly record struct NotificationSummary(int Active, int Total)
{
    public string Label => Total == 0 ? "Sin reglas" : Active == 0 ? $"Desactivadas · {Total} reglas" : $"{Active} activas · {Total} reglas";
}
public sealed record NotificationEntityChoice(EntityChoice Entity, NotificationSummary Summary, string Availability)
{
    public string Id => Entity.Id;
    public string Name => Entity.Name;
    public EntityDomain Domain => Entity.Domain;
    public string Label => Entity.Label + " · " + Summary.Label + (Availability.Length == 0 ? "" : " · " + Availability);
}
public static class NotificationNavigation
{
    public static IReadOnlyList<string> EntityIds(WidgetInstance widget) => HomeAssistantWidgetSettings.GetIndicatorId(widget) is { } id ? [id]
        : widget.Type == WidgetCatalog.LightCount ? HomeAssistantWidgetSettings.GetLightIds(widget) : [];
    public static IReadOnlyList<string> EntityIds(BarConfiguration bar) => bar.Compact.Concat(bar.ExpandedWidgets).SelectMany(EntityIds).Distinct(StringComparer.Ordinal).ToArray();
    public static IReadOnlyList<string> MonitoredEntityIds(BarConfiguration bar, IEnumerable<HomeDeviceProfile> profiles)
    {
        var byId = profiles.ToLookup(profile => profile.EntityId, StringComparer.Ordinal);
        return bar.Compact.Concat(bar.ExpandedWidgets).SelectMany(widget => EntityIds(widget).Concat(widget.Type == WidgetCatalog.Proxmox
            && HomeAssistantWidgetSettings.GetIndicatorId(widget) is { } id ? byId[id].Where(profile => profile.Kind == HomeDeviceKind.ProxmoxNode).SelectMany(profile => profile.Members) : []))
            .Distinct(StringComparer.Ordinal).ToArray();
    }
    public static NotificationSummary Summary(IEnumerable<NotificationRule> rules, IEnumerable<string> ids, bool globallyEnabled)
    {
        var allowed = ids.ToHashSet(StringComparer.Ordinal);
        var selected = rules.Where(rule => allowed.Contains(rule.EntityId)).ToArray();
        return new(globallyEnabled ? selected.Count(rule => rule.Enabled) : 0, selected.Length);
    }
    public static IReadOnlyList<NotificationEntityChoice> Choices(HomeAssistantViewState state, IEnumerable<BarConfiguration> bars,
        Guid? barId, NotificationScope scope, IEnumerable<NotificationRule> rules, bool globallyEnabled, bool configuredOnly,
        IEnumerable<string> extraIds, string query, IEnumerable<string>? directIds = null, IEnumerable<HomeDeviceProfile>? profiles = null)
    {
        var configured = rules.ToLookup(rule => rule.EntityId, StringComparer.Ordinal);
        var barList = bars.ToArray();
        var profileList = (profiles ?? []).ToArray();
        var used = barList.SelectMany(bar => MonitoredEntityIds(bar, profileList)).ToHashSet(StringComparer.Ordinal);
        var ids = directIds ?? (configuredOnly ? configured.Select(group => group.Key) : scope switch
        {
            NotificationScope.CurrentBar => barList.Where(bar => bar.Id == barId).SelectMany(bar => MonitoredEntityIds(bar, profileList)),
            NotificationScope.AllBars => used,
            _ => configured.Select(group => group.Key).Where(id => !used.Contains(id)).Concat(extraIds)
        });
        var term = query.Trim();
        return ids.Distinct(StringComparer.Ordinal).Where(id => HomeEntityCatalog.Domain(id) != null).Select(id =>
        {
            var name = HomeEntityCatalog.Name(state, id);
            var known = state.Entities.ContainsKey(id) || state.Lights.ContainsKey(id) || state.Registry.Entities.ContainsKey(id);
            var available = state.Connection == HomeAssistantConnectionState.Connected &&
                (state.Entities.GetValueOrDefault(id)?.Available == true || state.Lights.GetValueOrDefault(id)?.Power is LightPowerState.On or LightPowerState.Off);
            var availability = available ? "" : state.Connection == HomeAssistantConnectionState.Connected && !known ? "No encontrada" : "Entidad no disponible";
            return new NotificationEntityChoice(new(id, name, HomeEntityCatalog.Domain(id)!.Value),
                new(globallyEnabled ? configured[id].Count(rule => rule.Enabled) : 0, configured[id].Count()), availability);
        }).Where(choice => choice.Id.Contains(term, StringComparison.OrdinalIgnoreCase) || choice.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(choice => choice.Id, StringComparer.Ordinal).ToArray();
    }
}
