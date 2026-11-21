namespace DesktopWidgets.Core;

// One ordered selection per picker. Categories and the selected section are projections of it.
public sealed class EntitySelection
{
    public static readonly EntityDomain[] DomainOrder = [EntityDomain.Light, EntityDomain.BinarySensor, EntityDomain.Sensor,
        EntityDomain.Alarm, EntityDomain.MediaPlayer, EntityDomain.Event];
    private readonly List<string> selected;
    private readonly HashSet<EntityDomain> expanded = [];
    public IReadOnlyList<string> SelectedIds => selected.ToArray();
    public EntitySelection(IEnumerable<string> ids) => selected = ids.Where(id => HomeEntityCatalog.Domain(id) != null).Distinct(StringComparer.Ordinal).ToList();
    public void Select(string id, bool value, bool single = false)
    {
        if (HomeEntityCatalog.Domain(id) == null) return;
        if (!value) { selected.Remove(id); return; }
        if (single) selected.Clear();
        if (!selected.Contains(id, StringComparer.Ordinal)) selected.Add(id);
    }
    public void SetExpanded(EntityDomain domain, bool value, bool searching)
    {
        if (searching) return;
        if (value) expanded.Add(domain); else expanded.Remove(domain);
    }
    public bool IsExpanded(EntityDomain domain, bool searching) => searching || expanded.Contains(domain);

    // Apply the user's delta to each view. With "both", existing view differences stay intact.
    public static List<WidgetInstance> Apply(IReadOnlyList<WidgetInstance> widgets, IEnumerable<string> original, IEnumerable<string> chosen)
    {
        var before = original.ToHashSet(StringComparer.Ordinal);
        var after = chosen.Distinct(StringComparer.Ordinal).ToArray();
        var afterSet = after.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = widgets.Where(widget => HomeAssistantWidgetSettings.GetIndicatorId(widget) is not { } id
            || ((!before.Contains(id) || afterSet.Contains(id)) && seen.Add(id))).ToList();
        foreach (var id in after.Where(id => !before.Contains(id) && HomeEntityCatalog.Domain(id) != null && seen.Add(id)))
            result.Add(new() { Type = HomeAssistantContract.IsLight(id) ? WidgetCatalog.Light : WidgetCatalog.HomeEntity,
                Settings = new() { [HomeAssistantWidgetSettings.EntityId] = id } });
        return result;
    }
}
