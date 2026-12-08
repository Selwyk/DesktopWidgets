using System.Collections.Immutable;
using DesktopWidgets.Core;

internal static class NotificationNavigationTests
{
    private static void Require(bool value) { if (!value) throw new InvalidOperationException("Notification navigation assertion failed"); }
    private static WidgetInstance Entity(string id) => new() { Type = HomeAssistantContract.IsLight(id) ? WidgetCatalog.Light : WidgetCatalog.HomeEntity, Settings = new() { ["entity_id"] = id } };
    public static void Register(Action<string, Action> test, Func<string> path)
    {
        var one = new BarConfiguration { Compact = [Entity("light.a")], ExpandedWidgets = [Entity("light.a"), Entity("light.b")] };
        var two = new BarConfiguration { Compact = [Entity("light.a"), Entity("event.bell")] };
        var rules = new NotificationRule[] { new() { EntityId = "light.a", Blink = new() }, new() { EntityId = "light.a", Trigger = EntityTrigger.AvailabilityLost, Enabled = false },
            new() { EntityId = "sensor.missing", Enabled = false, Trigger = EntityTrigger.AvailabilityLost } };
        var snapshot = HomeAssistantViewState.Empty with { Connection = HomeAssistantConnectionState.Connected,
            Registry = new() { Entities = Enumerable.Range(0, 5000).ToImmutableDictionary(i => "sensor.unused_" + i, i => new RegistryEntity("sensor.unused_" + i, null, null, "mqtt", "No visible " + i)) } };
        IReadOnlyList<NotificationEntityChoice> Browse(NotificationScope scope, bool configured = false, string query = "", string[]? extra = null) =>
            NotificationNavigation.Choices(snapshot, [one, two], one.Id, scope, rules, true, configured, extra ?? [], query);
        test("notification scopes limit this bar and all bars instead of loading the HA catalog", () =>
        {
            Require(Browse(NotificationScope.CurrentBar).Select(e => e.Id).ToHashSet().SetEquals(["light.a", "light.b"]));
            Require(Browse(NotificationScope.AllBars).Select(e => e.Id).ToHashSet().SetEquals(["light.a", "light.b", "event.bell"]));
            Require(Browse(NotificationScope.AllBars).Count == 3);
            Require(NotificationNavigation.Choices(snapshot, [one, two], null, NotificationScope.CurrentBar, rules, true, false, [], "").Count == 0);
        });
        test("configured notification filter is global and retains disabled and missing entities", () =>
        {
            var choices = Browse(NotificationScope.CurrentBar, configured: true);
            Require(choices.Count == 2 && choices.Single(e => e.Id == "light.a").Summary == new NotificationSummary(1, 2));
            var orphan = choices.Single(e => e.Id == "sensor.missing");
            Require(orphan.Summary == new NotificationSummary(0, 1) && orphan.Availability == "No encontrada");
            Require(Browse(NotificationScope.AllBars, query: "LIGHT.A").Single().Id == "light.a");
            Require(Browse(NotificationScope.AllBars, query: "unused").Count == 0);
        });
        test("other entities reuse selected IDs and orphan rules without constructing another full catalog", () =>
        {
            var other = Browse(NotificationScope.OtherEntities, extra: ["sensor.unused_1", "sensor.unused_1"]);
            Require(other.Count == 2 && other.Any(e => e.Id == "sensor.missing") && other.Any(e => e.Name == "No visible 1"));
            var direct = NotificationNavigation.Choices(snapshot, [one], one.Id, NotificationScope.CurrentBar, rules, true, false, [], "", ["sensor.unused_2"]);
            Require(direct.Single().Id == "sensor.unused_2");
        });
        test("notification badges distinguish absent, disabled, active and global pause without creating rules", () =>
        {
            Require(NotificationNavigation.Summary(rules, ["light.b"], true) == new NotificationSummary(0, 0));
            Require(NotificationNavigation.Summary(rules, ["sensor.missing"], true) == new NotificationSummary(0, 1));
            Require(NotificationNavigation.Summary(rules, ["light.a", "light.a"], true) == new NotificationSummary(1, 2));
            Require(NotificationNavigation.Summary(rules, ["light.a"], false) == new NotificationSummary(0, 2));
            Require(rules.Length == 3);
        });
        test("light counters expose actual members and connection status never invents an entity", () =>
        {
            var counter = new WidgetInstance { Type = WidgetCatalog.LightCount };
            HomeAssistantWidgetSettings.SetLightIds(counter, ["light.a", "light.b", "light.a"]);
            Require(NotificationNavigation.EntityIds(counter).SequenceEqual(["light.a", "light.b"]));
            Require(NotificationNavigation.EntityIds(new WidgetInstance { Type = WidgetCatalog.ConnectionStatus }).Count == 0);
        });
        test("removing indicators or whole bars preserves global rules and orphan rules survive configuration roundtrip", () =>
        {
            var config = new AppConfiguration { Bars = [one.Clone(), two.Clone()], NotificationRules = rules.ToList() };
            config.Bars[0].Compact.Clear(); config.Bars[0].ExpandedWidgets.Clear();
            var manager = new BarManager(config, bar => new FakeWindow(bar.Id));
            foreach (var bar in config.Bars.ToArray()) manager.Delete(bar.Id);
            Require(config.Bars.Count == 0 && config.NotificationRules.SequenceEqual(rules));
            var store = new ConfigurationStore(path()); store.Save(config); var restored = store.Load().Configuration;
            Require(restored.Version == 6 && restored.Bars.Count == 0 && restored.NotificationRules.SequenceEqual(rules.Select(r => r.Normalize())));
        });
        test("an entity without indicators still triggers once through the unchanged global engine", () =>
        {
            var rule = new NotificationRule { EntityId = "binary_sensor.hidden", Trigger = EntityTrigger.Enter, To = "on", Blink = new() };
            var config = new AppConfiguration { NotificationRules = [rule] };
            var engine = new EntityEventEngine(); engine.ReplaceRules(config.NotificationRules, true);
            var start = DateTimeOffset.UtcNow;
            Require(engine.Process(new EntityBaseline([new("binary_sensor.hidden", start, true, "off")])).Count == 0);
            var change = new EntityUpdate(new("binary_sensor.hidden", start.AddSeconds(1), true, "on"));
            Require(engine.Process(change).Single() == rule && engine.Process(change).Count == 0);
        });
        test("V3 orphan rules migrate without requiring bars or a present entity", () =>
        {
            var file = path(); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, """{"Version":3,"Bars":[],"NotificationRules":[{"EntityId":"light.removed","Enabled":false,"Sound":{"Source":"Soft","Volume":13}}]}""");
            var store = new ConfigurationStore(file); var config = store.Load().Configuration; store.Save(config);
            Require(config.Version == 6 && config.NotificationRules.Single().EntityId == "light.removed");
            Require(!config.NotificationRules[0].Enabled && config.NotificationRules[0].Sound.Volume == 13);
            Require(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.v3-*.bak").Length == 1);
        });
    }
}
