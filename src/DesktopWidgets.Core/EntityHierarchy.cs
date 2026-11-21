namespace DesktopWidgets.Core;

public enum EntityGrouping { TypeAreaDevice, AreaTypeDevice, IntegrationTypeAreaDevice }
public sealed record EntityHierarchyNode(string Key, string Label, string Tooltip, EntityChoice? Entity,
    IReadOnlyList<EntityHierarchyNode> Children, IReadOnlyList<string> EntityIds, string SearchText)
{
    public bool IsEntity => Entity != null;
    public int Total => EntityIds.Count;
    public int SelectedCount(IReadOnlySet<string> selected) => EntityIds.Count(selected.Contains);
}

public static class EntityHierarchy
{
    public static string DomainLabel(EntityDomain domain) => domain switch
    {
        EntityDomain.Light => "Luces", EntityDomain.BinarySensor => "Sensores binarios", EntityDomain.Sensor => "Sensores",
        EntityDomain.Alarm => "Alarmas", EntityDomain.MediaPlayer => "Reproductores multimedia", _ => "Eventos"
    };
    private sealed record Entry(EntityChoice Choice, string AreaKey, string Area, string DeviceKey, string Device, string Integration);
    public static IReadOnlyList<EntityHierarchyNode> Build(HomeAssistantViewState state, IEnumerable<string> saved,
        IEnumerable<EntityDomain> domains, EntityGrouping grouping)
    {
        var catalog = state.Registry;
        var entries = HomeEntityCatalog.Search(state, saved, domains, "").Select(choice =>
        {
            var entity = catalog.Entities.GetValueOrDefault(choice.Id);
            var device = entity?.DeviceId is { } deviceId ? catalog.Devices.GetValueOrDefault(deviceId) : null;
            var areaId = catalog.AreaFor(entity);
            var area = areaId == null ? null : catalog.Areas.GetValueOrDefault(areaId);
            return new Entry(choice, area?.Id ?? "", area?.Name ?? "Sin área", device?.Id ?? "",
                device?.Name ?? (device == null ? "Sin dispositivo" : "Dispositivo sin nombre · " + device.Id), entity?.Integration ?? "");
        }).ToArray();
        string[] levels = grouping switch
        {
            EntityGrouping.AreaTypeDevice => ["area", "type", "device"],
            EntityGrouping.IntegrationTypeAreaDevice => ["integration", "type", "area", "device"],
            _ => ["type", "area", "device"]
        };
        (string Key, string Label) Group(Entry e, string level) => level switch
        {
            "type" => (e.Choice.Domain.ToString(), DomainLabel(e.Choice.Domain)),
            "area" => (e.AreaKey, e.Area), "device" => (e.DeviceKey, e.Device),
            _ => (e.Integration, e.Integration.Length == 0 ? "Sin integración" : e.Integration)
        };
        IReadOnlyList<EntityHierarchyNode> Nodes(Entry[] items, int depth, string path)
        {
            if (depth == levels.Length)
                return items.Select(e =>
                {
                    var context = e.Choice.Label + "\n" + DomainLabel(e.Choice.Domain) + " · " + e.Area + " · " + e.Device
                        + "\nIntegración: " + (e.Integration.Length == 0 ? "Sin integración" : e.Integration);
                    return new EntityHierarchyNode(path + "/entity:" + Uri.EscapeDataString(e.Choice.Id), e.Choice.Name, context, e.Choice,
                        [], [e.Choice.Id], context);
                }).ToArray();
            var level = levels[depth];
            var groups = items.GroupBy(e => Group(e, level));
            groups = level == "type" ? groups.OrderBy(g => Array.IndexOf(EntitySelection.DomainOrder, g.First().Choice.Domain))
                : groups.OrderBy(g => g.Key.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Key.Key, StringComparer.Ordinal);
            return groups.Select(group =>
            {
                var key = path + "/" + level + ":" + Uri.EscapeDataString(group.Key.Key);
                var children = Nodes(group.ToArray(), depth + 1, key);
                var node = new EntityHierarchyNode(key, group.Key.Label, group.Key.Label + (group.Key.Key.Length == 0 ? "" : "\n" + group.Key.Key),
                    null, children, group.Select(e => e.Choice.Id).ToArray(), group.Key.Label);
                // Keep the top grouping visible; omit intermediate expanders that add no choice.
                if (depth > 0 && children.Count == 1)
                {
                    var child = children[0];
                    if (child.IsEntity) return child;
                    return child with { Key = key, Label = node.Label + " · " + child.Label, Tooltip = node.Tooltip + "\n" + child.Tooltip,
                        SearchText = node.Label + " " + child.SearchText };
                }
                return node;
            }).ToArray();
        }
        var result = Nodes(entries, 0, grouping.ToString());
        if (grouping != EntityGrouping.TypeAreaDevice) return result;
        // Preserve the six familiar root categories even when there are no entities yet.
        return EntitySelection.DomainOrder.Where(domains.Contains).Select(domain => result.FirstOrDefault(n => n.Key == grouping + "/type:" + domain)
            ?? new(grouping + "/type:" + domain, DomainLabel(domain), DomainLabel(domain), null, [], [], DomainLabel(domain))).ToArray();
    }
    public static IReadOnlyList<EntityHierarchyNode> Search(IReadOnlyList<EntityHierarchyNode> roots, string query)
    {
        var term = query.Trim();
        if (term.Length == 0) return roots;
        EntityHierarchyNode? Match(EntityHierarchyNode node)
        {
            if (node.SearchText.Contains(term, StringComparison.CurrentCultureIgnoreCase)) return node;
            var children = node.Children.Select(Match).OfType<EntityHierarchyNode>().ToArray();
            return children.Length == 0 ? null : node with { Children = children };
        }
        return roots.Select(Match).OfType<EntityHierarchyNode>().ToArray();
    }
}
