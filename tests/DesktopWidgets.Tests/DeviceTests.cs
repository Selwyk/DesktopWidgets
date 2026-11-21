using DesktopWidgets.Core;

internal static class DeviceTests
{
    private const string Tv = "media_player.sample_display", Washer = "sensor.sample_washer", Power = "binary_sensor.sample_power",
        Done = "binary_sensor.sample_done", Error = "binary_sensor.sample_error", Timer = "sensor.sample_timer", Event = "event.sample_complete";
    private static readonly DateTimeOffset Origin = new(2026, 5, 12, 15, 0, 0, TimeSpan.Zero);
    private static EntityObservation Observation(string id, string value, int minute, params (string Key, string Value)[] attrs) =>
        new(id, Origin.AddMinutes(minute), value is not ("unknown" or "unavailable"), value,
            Details: new EntityDetails(id, null, Origin.AddMinutes(minute), []) { Attributes = attrs.ToDictionary(p => p.Key, p => p.Value) });
    private static HomeDeviceReading Read(HomeDeviceProjection p, string id) => p.Read(id)!;
    private static void Require(bool value)
    {
        if (!value) throw new InvalidOperationException("Device assertion failed.");
    }
    private static void Push(HomeDeviceProjection p, EntityObservation o) => p.Apply(new EntityUpdate(o));

    public static void Register(Action<string, Action> test, Func<string> testPath)
    {
        test("device time distinguishes HH:MM[:SS], unit durations, timestamps and invalid values", () =>
        {
            Require(DeviceTime.Parse("1:05").Duration == TimeSpan.FromMinutes(65));
            Require(DeviceTime.Parse("0:32:12").Duration == TimeSpan.FromSeconds(1932));
            Require(DeviceTime.Parse("1.5", "h").Duration == TimeSpan.FromMinutes(90));
            Require(DeviceTime.Parse("90", "s").Duration == TimeSpan.FromSeconds(90));
            foreach (var invalid in new[] { "0:60", "1:00:60", "-0:05", "NaN", "32", "1:0", "1:99:00", "2026-05-12" })
                Require(DeviceTime.Parse(invalid).Kind == DeviceTimeKind.Invalid);
            Require(DeviceTime.Parse("0:00").Kind == DeviceTimeKind.Duration);
            Require(DeviceTime.Parse("unavailable").Kind == DeviceTimeKind.Unknown);
            Require(DeviceTime.Parse("2026-05-12T17:45:00+02:00", timestamp: true).Timestamp == Origin.AddMinutes(45));
            Require(DeviceTime.Parse("2026-05-12T17:45:00", timestamp: true).Kind == DeviceTimeKind.Invalid);
        });
        test("media power and music states stay distinct and source changes keep the same elapsed reference", () =>
        {
            var projector = new HomeDeviceProjection();
            projector.Apply(new EntityBaseline([Observation(Tv, "playing", 0)]));
            Require(Read(projector, Tv).Power == true && Read(projector, Tv).PowerChangedAt == null);
            Push(projector, Observation(Tv, "unavailable", 1));
            Require(Read(projector, Tv).Power == null && !Read(projector, Tv).Observation.Available);
            Push(projector, Observation(Tv, "standby", 2));
            Require(Read(projector, Tv).Power == null && Read(projector, Tv).Observation.Available);
            Push(projector, Observation(Tv, "off", 3));
            Push(projector, Observation(Tv, "idle", 4, ("source", "HDMI 1")));
            Require(Read(projector, Tv).Observation.Occurrence?.Type == HomeDeviceProjection.PowerOn);
            foreach (var (status, minute) in new[] { ("on", 5), ("playing", 6), ("paused", 7), ("buffering", 8) })
            {
                Push(projector, Observation(Tv, status, minute, ("source", "HDMI 2"), ("app_name", "App sintética")));
                Require(Read(projector, Tv).PowerChangedAt == Origin.AddMinutes(4) && Read(projector, Tv).Observation.Occurrence == null);
            }
            var display = DevicePresentation.Details(Read(projector, Tv), Origin.AddMinutes(12));
            Require(display.Compact == "8 min" && display.Text.Contains("HDMI 2") && display.Text.Contains("App sintética"));
        });
        test("media confirms power through linked binary readings while raw availability remains actionable", () =>
        {
            var p = new HomeDeviceProjection();
            p.ReplaceProfiles([new(Tv) { Links = new() { [DeviceRole.Power] = Power } }]);
            var engine = new EntityEventEngine();
            engine.ReplaceRules([
                new() { EntityId = Tv, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.PowerOn, Blink = new() },
                new() { EntityId = Tv, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.PowerOff, Blink = new() }
            ], true);
            IReadOnlyList<NotificationRule> Apply(EntityFeed feed) => p.Apply(feed).SelectMany(engine.Process).ToArray();
            Require(Apply(new EntityBaseline([Observation(Tv, "unavailable", 0), Observation(Power, "off", 0)])).Count == 0);
            Require(Read(p, Tv).Observation.Value == "off" && !Read(p, Tv).Observation.Available);
            Require(Apply(new EntityUpdate(Observation(Power, "on", 1))).Single().OccurrenceType == HomeDeviceProjection.PowerOn);
            Require(Apply(new EntityUpdate(Observation(Tv, "playing", 2))).Count == 0);
            Require(Apply(new EntityUpdate(Observation(Power, "off", 3))).Single().OccurrenceType == HomeDeviceProjection.PowerOff);
            Require(Read(p, Tv).Observation.Value == "off");
            Require(Apply(new EntityUpdate(Observation(Power, "unavailable", 4))).Count == 0);
        });
        test("washer pauses, estimates from reliable inputs, and rejects stale, negative or impossible progress", () =>
        {
            var p = new HomeDeviceProjection();
            p.ReplaceProfiles([new(Washer) { Kind = HomeDeviceKind.Washer, FreshMinutes = 5, Links = new() { [DeviceRole.Remaining] = Timer } }]);
            p.Apply(new EntityBaseline([Observation(Washer, "on", 0, ("run_state", "STATE_WASH"), ("initial_time", "1:00"), ("current_course", "Cotton")),
                Observation(Timer, "0:30:00", 0)]));
            var reading = Read(p, Washer);
            Require(reading.Observation.Value == "washing" && reading.Course == "Cotton");
            var current = DevicePresentation.Details(reading, Origin.AddMinutes(1));
            Require(current.Progress == 50 && current.Text.Contains("Finalización estimada") && current.Compact == "30 min");
            Push(p, Observation(Washer, "on", 2, ("run_state", "STATE_PAUSE"), ("initial_time", "1:00"), ("remain_time", "0:00")));
            Require(Read(p, Washer).RemainingReadAt == Origin);
            Require(Read(p, Washer).Observation.Value == "paused");
            Require(!DevicePresentation.Details(Read(p, Washer), Origin.AddMinutes(3)).Text.Contains("Finalización estimada"));
            Require(DevicePresentation.Details(Read(p, Washer), Origin.AddMinutes(6)).Progress == null);
            Push(p, Observation(Timer, "1:12", 7));
            Require(DevicePresentation.Details(Read(p, Washer), Origin.AddMinutes(8)).Progress == null);
            Push(p, Observation(Timer, "bad", 8));
            Require(Read(p, Washer).Remaining.Duration == TimeSpan.Zero && Read(p, Washer).Observation.Value == "paused");
            Require(DevicePresentation.Details(Read(p, Washer), Origin.AddMinutes(8)).Progress == null);
            Push(p, Observation(Washer, "on", 9, ("run_state", "state_not_documented")));
            Require(Read(p, Washer).Observation.Value == "powered");
        });
        test("washer merges completion signals, emits separate cycles, includes errors and keeps baseline silent", () =>
        {
            var p = new HomeDeviceProjection();
            p.ReplaceProfiles([new(Washer) { Kind = HomeDeviceKind.Washer, Links = new() { [DeviceRole.Completion] = Done, [DeviceRole.Error] = Error } }]);
            var engine = new EntityEventEngine(new TestClock());
            engine.ReplaceRules([
                new() { EntityId = Washer, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.CycleCompleted, Blink = new(), CooldownSeconds = 1 },
                new() { EntityId = Washer, Trigger = EntityTrigger.Occurrence, OccurrenceType = HomeDeviceProjection.DeviceError, Blink = new(), Priority = NotificationPriority.Critical }
            ], true);
            IReadOnlyList<NotificationRule> Apply(EntityFeed feed) => p.Apply(feed).SelectMany(engine.Process).ToArray();
            EntityObservation State(int minute, string value, string run, string finished = "off", string error = "-") =>
                Observation(Washer, value, minute, ("run_state", run), ("run_completed", finished), ("error_msg", error));
            IReadOnlyList<NotificationRule> Send(EntityObservation o) => Apply(new EntityUpdate(o));
            Require(Apply(new EntityBaseline([State(0, "on", "STATE_WASH"), Observation(Done, "off", 0), Observation(Error, "off", 0)])).Count == 0);
            Require(Send(Observation(Done, "on", 1)).Single().OccurrenceType == HomeDeviceProjection.CycleCompleted);
            Require(Send(State(2, "on", "STATE_END", "on")).Count == 0);
            Require(Read(p, Washer).Observation.Value == "completed");
            Require(Send(State(3, "off", "none", "on")).Count == 0);
            Require(Send(Observation(Done, "off", 4)).Count == 0);
            Require(Send(State(5, "on", "STATE_RINSE")).Count == 0);
            Require(Send(State(6, "off", "none")).Count == 0);
            Require(Read(p, Washer).Observation.Value == "off");
            Require(Send(State(7, "on", "STATE_WASH")).Count == 0);
            Require(Send(State(8, "on", "STATE_COMPLETE")).Single().OccurrenceType == HomeDeviceProjection.CycleCompleted);
            Require(Send(State(9, "on", "STATE_COMPLETE", "on", "OE")).Count == 0);
            Require(Send(Observation(Error, "on", 10)).Single().Priority == NotificationPriority.Critical);
            Require(Read(p, Washer).Error == "OE");
            Apply(new EntityFeedDisconnected());
            Require(Apply(new EntityBaseline([State(11, "off", "none", "on"), Observation(Done, "on", 11)])).Count == 0);
            Require(Send(Observation(Done, "on", 12)).Count == 0);
        });
        test("linked washer events filter type and remember identity through attribute changes or staleness", () =>
        {
            var p = new HomeDeviceProjection();
            p.ReplaceProfiles([new(Washer) { Kind = HomeDeviceKind.Washer, CompletionEventType = "finished", Links = new() { [DeviceRole.Completion] = Event } }]);
            EntityObservation Point(int revision, int happened, string type) =>
                Observation(Event, "event", revision) with { Occurrence = new(Origin.AddMinutes(happened), type) };
            p.Apply(new EntityBaseline([Observation(Washer, "on", 0), Point(0, 0, "finished")]));
            Push(p, Point(1, 1, "other"));
            Require(Read(p, Washer).Observation.Occurrence == null);
            Push(p, Point(2, 2, "finished"));
            Require(Read(p, Washer).CompletionAt == Origin.AddMinutes(2));
            Push(p, Point(3, 2, "finished"));
            Require(Read(p, Washer).Observation.Occurrence == null);
            Push(p, Point(4, 4, "finished"));
            Require(Read(p, Washer).CompletionAt == Origin.AddMinutes(4));
        });
        test("a simultaneous confirmed fault and completion can match both existing rules", () =>
        {
            var p = new HomeDeviceProjection();
            var engine = new EntityEventEngine();
            engine.ReplaceRules(new[] { HomeDeviceProjection.CycleCompleted, HomeDeviceProjection.DeviceError }.Select(type =>
                new NotificationRule { EntityId = Washer, Trigger = EntityTrigger.Occurrence, OccurrenceType = type, Blink = new() }), true);
            var before = Observation(Washer, "on", 0, ("icon", "mdi:washing-machine"), ("run_state", "STATE_WASH"),
                ("run_completed", "off"), ("error_state", "off"));
            foreach (var feed in p.Apply(new EntityBaseline([before]))) engine.Process(feed);
            var after = Observation(Washer, "on", 1, ("run_state", "STATE_END"),
                ("run_completed", "on"), ("error_state", "on"), ("error_msg", "OE"));
            Require(p.Apply(new EntityUpdate(after)).SelectMany(engine.Process).Count() == 2);
            Require(Read(p, Washer).Observation.Value == "error" && Read(p, Washer).CompletionAt == Origin.AddMinutes(1));
        });
        test("washer restores a published finished state silently when a source becomes available", () =>
        {
            var p = new HomeDeviceProjection();
            p.ReplaceProfiles([new(Washer) { Kind = HomeDeviceKind.Washer }]);
            p.Apply(new EntityBaseline([Observation(Washer, "unavailable", 0)]));
            Push(p, Observation(Washer, "off", 1, ("run_completed", "on")));
            Require(Read(p, Washer).Observation.Value == "completed" && Read(p, Washer).Observation.Occurrence == null);
            Push(p, Observation(Washer, "on", 2, ("run_state", "STATE_WASH"), ("run_completed", "off")));
            Push(p, Observation(Washer, "on", 3, ("run_state", "STATE_END"), ("run_completed", "on")));
            Require(Read(p, Washer).Observation.Occurrence?.Type == HomeDeviceProjection.CycleCompleted);
        });
        test("profile V4 upgrade retains old rules and settings and roundtrips V5 links and display", () =>
        {
            var path = testPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            const string previous = """
                {"Version":4,"NotificationsEnabled":false,"Bars":[{"Name":"Fixture","Compact":[{"Type":"HomeAssistant.Entity","Settings":{"entity_id":"binary_sensor.fixture"}}]}],
                "NotificationRules":[{"EntityId":"event.fixture","Trigger":"Occurrence","OccurrenceType":"ring","Priority":"Critical"}]}
                """;
            File.WriteAllText(path, previous);
            var store = new ConfigurationStore(path);
            var config = store.Load().Configuration;
            Require(config.Version == AppConfiguration.CurrentVersion && !config.NotificationsEnabled && config.NotificationRules.Single().Priority == NotificationPriority.Critical);
            config.HomeDevices.Add(new(Washer) { Kind = HomeDeviceKind.Washer, FreshMinutes = 42, Links = new() { [DeviceRole.Completion] = Event, [DeviceRole.Remaining] = Timer } });
            config.Bars.Single().Compact.Add(new() { Type = WidgetCatalog.HomeEntity, Settings = new() { ["entity_id"] = Washer, [DevicePresentation.ShowTimeSetting] = "true" } });
            store.Save(config);
            var loaded = store.Load().Configuration;
            Require(loaded.HomeDevices.Single().Links[DeviceRole.Completion] == Event && loaded.HomeDevices.Single().FreshMinutes == 42);
            Require(loaded.Bars.Single().Compact[1].Settings[DevicePresentation.ShowTimeSetting] == "true");
            Require(previous == File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.v4-*.bak").Single()));
        });
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks += TimeSpan.TicksPerSecond * 10;
    }
}
