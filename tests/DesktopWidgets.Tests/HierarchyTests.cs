using System.Collections.Immutable;
using System.Diagnostics;
using DesktopWidgets.Core;

internal static class HierarchyTests
{
    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Hierarchy assertion failed"); }
    private static IEnumerable<EntityHierarchyNode> Walk(IEnumerable<EntityHierarchyNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Walk(n.Children)));
    private static HomeAssistantViewState Fixture(int count = 8)
    {
        var state = HomeAssistantViewState.Empty with { Connection = HomeAssistantConnectionState.Connected };
        var entities = Enumerable.Range(0, count).ToImmutableDictionary(i => "sensor.test_" + i, i =>
            new EntityObservation("sensor.test_" + i, DateTimeOffset.UtcNow, true, "10", Details: new("Temperatura " + i.ToString("D5"), null, null, [])));
        return state with { Entities = entities, Registry = new()
        {
            EntitiesAvailable = true, DevicesAvailable = true, AreasAvailable = true,
            Entities = entities.Keys.ToImmutableDictionary(id => id, id => new RegistryEntity(id, id.EndsWith("_0", StringComparison.Ordinal) ? "override" : null,
                int.Parse(id.Split('_')[1]) % 2 == 0 ? "one" : "two", "mqtt", null)),
            Devices = new Dictionary<string, RegistryDevice> { ["one"] = new("one", "main", "Termómetro A"), ["two"] = new("two", "main", "Termómetro B") }.ToImmutableDictionary(),
            Areas = new Dictionary<string, RegistryArea> { ["override"] = new("override", "Despacho"), ["main"] = new("main", "Salón") }.ToImmutableDictionary()
        } };
    }
    public static void Register(Action<string, Action> test)
    {
        test("hierarchy uses direct entity area before device area and supports three groupings", () =>
        {
            var snapshot = Fixture();
            Require(snapshot.Registry.AreaFor(snapshot.Registry.Entities["sensor.test_0"]) == "override");
            Require(snapshot.Registry.AreaFor(snapshot.Registry.Entities["sensor.test_1"]) == "main");
            foreach (var grouping in Enum.GetValues<EntityGrouping>())
            {
                var roots = EntityHierarchy.Build(snapshot, [], EntitySelection.DomainOrder, grouping);
                Require(Walk(roots).Where(n => n.IsEntity).Select(n => n.Entity!.Id).Distinct().Count() == 8);
                Require(roots.Sum(n => n.Total) == 8);
                var zero = Walk(roots).Single(n => n.Entity?.Id == "sensor.test_0");
                Require(zero.Tooltip.Contains("Despacho") && !zero.Tooltip.Contains("Salón"));
            }
        });
        test("hierarchy never guesses rooms or devices from similar entity names", () =>
        {
            var snapshot = Fixture() with { Registry = EntityRegistryCatalog.Empty };
            var roots = EntityHierarchy.Build(snapshot, ["sensor.salon_missing"], EntitySelection.DomainOrder, EntityGrouping.TypeAreaDevice);
            var groups = Walk(roots).Where(n => !n.IsEntity).ToArray();
            Require(groups.Any(n => n.Label.Contains("Sin área") && n.Label.Contains("Sin dispositivo")));
            Require(!groups.Any(n => n.Label == "Salón")); Require(roots.Sum(n => n.Total) == 9);
        });
        test("missing referenced area does not inherit device area and parent-device cycles terminate", () =>
        {
            var snapshot = Fixture();
            var catalog = snapshot.Registry with { Entities = new Dictionary<string, RegistryEntity> { ["sensor.test_0"] = new("sensor.test_0", "missing", "one", "mqtt", null) } };
            Require(catalog.AreaFor(catalog.Entities["sensor.test_0"]) == "missing");
            var tree = EntityHierarchy.Build(snapshot with { Registry = catalog }, [], [EntityDomain.Sensor], EntityGrouping.TypeAreaDevice);
            Require(Walk(tree).Single(n => n.Entity?.Id == "sensor.test_0").Tooltip.Contains("Sin área"));
            var cyclic = catalog with { Devices = new Dictionary<string, RegistryDevice> { ["one"] = new("one", null, "Uno", "two"), ["two"] = new("two", null, "Dos", "one") } };
            Require(cyclic.AreaFor(new("sensor.x", null, "one", null, null)) == null);
            Require(cyclic.AreaFor(new("sensor.x", "override", "one", null, null)) == "override");
        });
        test("search locates type, area, device, integration, descriptive name and entity ID", () =>
        {
            var roots = EntityHierarchy.Build(Fixture(), [], EntitySelection.DomainOrder, EntityGrouping.TypeAreaDevice);
            foreach (var query in new[] { "Sensores", "Despacho", "Termómetro B", "mqtt", "Temperatura 00001", "sensor.test_2" })
                Require(Walk(EntityHierarchy.Search(roots, query)).Any(n => n.IsEntity));
            Require(Walk(EntityHierarchy.Search(roots, "Despacho")).Count(n => n.IsEntity) == 1);
            Require(Walk(EntityHierarchy.Search(roots, "Termómetro B")).Count(n => n.IsEntity) == 4);
            Require(EntityHierarchy.Search(roots, "does-not-exist").Count == 0);
            Require(ReferenceEquals(roots, EntityHierarchy.Search(roots, "  ")));
        });
        test("node counters count selected IDs once and remain totals during filtered search", () =>
        {
            var roots = EntityHierarchy.Build(Fixture(), [], [EntityDomain.Sensor], EntityGrouping.TypeAreaDevice);
            var chosen = new HashSet<string> { "sensor.test_0", "sensor.test_1" };
            Require(roots[0].Total == 8 && roots[0].SelectedCount(chosen) == 2);
            var filtered = EntityHierarchy.Search(roots, "sensor.test_0");
            Require(filtered[0].Total == 8 && filtered[0].SelectedCount(chosen) == 2);
            Require(Walk(filtered).Count(n => n.IsEntity) == 1);
        });
        test("single-entity intermediate levels are omitted while complete names and IDs stay searchable", () =>
        {
            var roots = EntityHierarchy.Build(Fixture(1), [], [EntityDomain.Sensor], EntityGrouping.TypeAreaDevice);
            Require(roots.Count == 1 && roots[0].Children.Count == 1 && roots[0].Children[0].IsEntity);
            var leaf = roots[0].Children[0]; Require(leaf.Tooltip.Contains("Termómetro A") && leaf.Tooltip.Contains("sensor.test_0"));
            Require(Walk(EntityHierarchy.Search(roots, "Despacho")).Single(n => n.IsEntity).Entity!.Id == "sensor.test_0");
        });
        test("equal device names remain distinct and entities stay sorted by friendly name", () =>
        {
            var state = Fixture(); state = state with { Registry = state.Registry with
            { Devices = state.Registry.Devices.ToImmutableDictionary(p => p.Key, p => p.Value with { Name = "Mismo nombre" }) } };
            var roots = EntityHierarchy.Build(state, [], [EntityDomain.Sensor], EntityGrouping.TypeAreaDevice);
            var groups = Walk(roots).Where(n => !n.IsEntity && n.Label.Contains("Mismo nombre")).ToArray();
            Require(groups.Length >= 2 && groups.Select(n => n.Key).Distinct().Count() == groups.Length);
            foreach (var group in groups)
            {
                var names = group.Children.Where(n => n.IsEntity).Select(n => n.Label).ToArray();
                Require(names.SequenceEqual(names.Order(StringComparer.CurrentCultureIgnoreCase)));
            }
        });
        test("five thousand registry entities build and search without duplicate leaves within a basic time budget", () =>
        {
            var state = Fixture(5000); var watch = Stopwatch.StartNew();
            var tree = EntityHierarchy.Build(state, [], [EntityDomain.Sensor], EntityGrouping.IntegrationTypeAreaDevice);
            for (var i = 0; i < 20; i++) Require(Walk(EntityHierarchy.Search(tree, "sensor.test_4999")).Count(n => n.IsEntity) == 1);
            watch.Stop(); Require(Walk(tree).Count(n => n.IsEntity) == 5000 && watch.Elapsed < TimeSpan.FromSeconds(5));
            Console.WriteLine($"HIERARCHY PERF entities=5000 buildAnd20SearchMs={watch.ElapsedMilliseconds}");
        });
    }
}
