using System.Text.Json;
using DesktopWidgets.Core;

internal static class UxFixTests
{
    private static void Require(bool value) { if (!value) throw new InvalidOperationException("UX/placement assertion failed"); }
    private static WidgetInstance Entity(string id) => new() { Type = HomeAssistantContract.IsLight(id) ? WidgetCatalog.Light : WidgetCatalog.HomeEntity,
        Settings = new() { [HomeAssistantWidgetSettings.EntityId] = id }, Alias = id };
    public static void Register(Action<string, Action> test, Func<string> path)
    {
        test("ordered selection deduplicates, removes, appends and supports single replacement", () =>
        {
            var model = new EntitySelection(["sensor.z", "light.a", "sensor.z", "invalid"]);
            Require(model.SelectedIds.SequenceEqual(["sensor.z", "light.a"]));
            model.Select("light.a", true); model.Select("sensor.z", false); model.Select("sensor.z", true);
            Require(model.SelectedIds.SequenceEqual(["light.a", "sensor.z"]));
            model.Select("event.one", true, single: true); Require(model.SelectedIds.SequenceEqual(["event.one"]));
        });
        test("categories start collapsed and concurrent expansion survives search", () =>
        {
            var model = new EntitySelection([]);
            Require(EntitySelection.DomainOrder.All(d => !model.IsExpanded(d, false)));
            model.SetExpanded(EntityDomain.Light, true, false); model.SetExpanded(EntityDomain.Sensor, true, false);
            Require(model.IsExpanded(EntityDomain.Light, false) && model.IsExpanded(EntityDomain.Sensor, false));
            Require(model.IsExpanded(EntityDomain.Event, true)); model.SetExpanded(EntityDomain.Light, false, true);
            Require(model.IsExpanded(EntityDomain.Light, false) && !model.IsExpanded(EntityDomain.Event, false));
        });
        test("selection delta preserves instances, aliases, order and distinct view membership", () =>
        {
            var one = Entity("sensor.z"); var two = Entity("light.a");
            var audio = new WidgetInstance { Type = WidgetCatalog.Volume };
            var original = new[] { "sensor.z", "light.a" }; var chosen = new[] { "sensor.z", "light.a", "event.new", "event.new" };
            var compact = EntitySelection.Apply([one, audio], original, chosen);
            var expanded = EntitySelection.Apply([two], original, chosen);
            Require(compact.SequenceEqual(new[] { one, audio }.Concat(compact.Skip(2))) && compact.Count == 3);
            Require(HomeAssistantWidgetSettings.GetIndicatorId(compact[2]) == "event.new");
            Require(expanded.Count == 2 && ReferenceEquals(two, expanded[0]) && compact[2].Id != expanded[1].Id);
            Require(!compact.Any(w => HomeAssistantWidgetSettings.GetIndicatorId(w) == "light.a"));
            var removed = EntitySelection.Apply(compact, chosen, ["event.new"]);
            Require(removed.Count == 2 && ReferenceEquals(audio, removed[0]));
        });
        test("selection roundtrip retains configured order, removes duplicates and ignores counters", () =>
        {
            var counter = new WidgetInstance { Type = WidgetCatalog.LightCount }; HomeAssistantWidgetSettings.SetLightIds(counter, ["light.a"]);
            var widgets = EntitySelection.Apply([Entity("sensor.z"), counter, Entity("sensor.z")], ["sensor.z"], ["sensor.z", "light.a"]);
            var config = new AppConfiguration { Bars = [new() { Compact = widgets }] };
            var store = new ConfigurationStore(path()); store.Save(config);
            var saved = store.Load().Configuration.Bars[0].Compact;
            Require(saved.Count == 3 && saved[1].Type == WidgetCatalog.LightCount);
            Require(saved.Select(HomeAssistantWidgetSettings.GetIndicatorId).OfType<string>().SequenceEqual(["sensor.z", "light.a"]));
        });
        var left = new MonitorArea("left", new(-2560, -200, 2560, 1400), 1.5, "panel-left");
        var main = new MonitorArea("main", new(0, 0, 1920, 1040), 1, "panel-main");
        BarConfiguration Saved() => new() { X = -2200, Y = 250, Monitor = "left", PlacementAnchor = new(left.StableId, left.WorkArea, left.DpiScale) };
        test("negative coordinates restore physical size from target DPI without mutation", () =>
        {
            var bar = Saved(); var before = JsonSerializer.Serialize(bar);
            var r = Placement.Restore(bar, 200, 80, [main, left]);
            Require(r == new DesktopRect(-2200, 250, 300, 120)); Require(JsonSerializer.Serialize(bar) == before);
        });
        test("stable monitor wins after enumeration and display-name changes", () =>
        {
            var bar = Saved(); var renamed = left with { Id = "main" }; var swapped = main with { Id = "left" };
            Require(Placement.Target(bar, [swapped, renamed]) == renamed);
            Require(Placement.Restore(bar, 100, 50, [renamed, swapped]).X == -2200);
        });
        test("monitor relocation and DPI change restore relative DIP offsets", () =>
        {
            var bar = Saved(); var moved = left with { WorkArea = new(1920, 100, 3840, 2000), DpiScale = 2 };
            var r = Placement.Restore(bar, 200, 80, [main, moved]);
            Require(r == new DesktopRect(2400, 700, 400, 160));
        });
        test("missing monitor recovers relative position to nearest visible work area", () =>
        {
            var bar = Saved(); var r = Placement.Restore(bar, 200, 80, [main]);
            Require(r == new DesktopRect(240, 300, 200, 80)); Require(bar.X == -2200 && bar.Monitor == "left");
        });
        test("resolution work-area change clamps size and bounds but preserves preferred position", () =>
        {
            var bar = Saved(); bar.X = -300; bar.Y = 1100;
            var small = left with { WorkArea = new(-2560, -200, 1200, 700) };
            var r = Placement.Restore(bar, 4000, 4000, [small]);
            Require(r == small.WorkArea && bar.X == -300 && bar.Y == 1100);
            Require(Placement.Restore(bar, 100, 50, [left]).X == -300);
        });
        test("legacy geometry restores exactly without anchor and handles missing coordinates", () =>
        {
            var bar = new BarConfiguration { X = -2200, Y = 250, Monitor = "left" };
            Require(Placement.Restore(bar, 200, 80, [main, left]) == new DesktopRect(-2200, 250, 300, 120));
            bar.Monitor = "old-name"; Require(Placement.Restore(bar, 200, 80, [left, main]).X == -2200);
            bar.X = null; bar.Y = null; Require(Placement.Restore(bar, 200, 80, [main]).X == 24);
        });
        test("invalid placement metadata normalizes safely and empty monitor list is rejected", () =>
        {
            var bar = Saved(); bar.PlacementAnchor = new("x", new(0, 0, -1, 100), 1);
            new AppConfiguration { Bars = [bar] }.Normalize(); Require(bar.PlacementAnchor == null);
            try { Placement.Restore(bar, 200, 50, []); } catch (ArgumentException) { return; }
            throw new InvalidOperationException("Expected missing monitor error");
        });
        test("legacy missing monitor recovers centrally without defaulting to a corner", () =>
        {
            var bar = new BarConfiguration { X = -2200, Y = -600, Monitor = "removed" };
            Require(Placement.Restore(bar, 200, 80, [main]) == new DesktopRect(860, 480, 200, 80));
            Require(bar.X == -2200 && bar.Y == -600);
        });
        test("V5 migration backs up original and roundtrips anchor plus independent UI options", () =>
        {
            var file = path(); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var old = new AppConfiguration { Version = 5, Bars = [Saved(), new() { X = 140, Y = 80, Expanded = true, AlwaysOnTop = false,
                Orientation = BarOrientation.Vertical, Scale = UiScale.Large }] };
            var original = JsonSerializer.Serialize(old, ConfigurationJson.Options); File.WriteAllText(file, original);
            var store = new ConfigurationStore(file); var loaded = store.Load().Configuration; store.Save(loaded);
            Require(File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.v5-*.bak").Single()) == original);
            loaded = store.Load().Configuration;
            Require(loaded.Version == 6 && loaded.Bars[0].PlacementAnchor == old.Bars[0].PlacementAnchor);
            Require(loaded.Bars[1].Expanded && !loaded.Bars[1].AlwaysOnTop && loaded.Bars[1].Orientation == BarOrientation.Vertical && loaded.Bars[1].Scale == UiScale.Large);
            Require(loaded.Bars[0].X == -2200 && loaded.Bars[1].X == 140);
        });
    }
}
