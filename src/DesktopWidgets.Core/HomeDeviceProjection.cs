namespace DesktopWidgets.Core;

public sealed record HomeDeviceReading(EntityObservation Observation, bool IsWasher, bool? Power = null,
    DateTimeOffset? PowerChangedAt = null, bool PowerFromLink = false, string? Course = null, string? Error = null,
    DeviceTime Remaining = default, DateTimeOffset? RemainingReadAt = null, TimeSpan? Total = null,
    DateTimeOffset? ExpectedEnd = null, DateTimeOffset? ExpectedEndReadAt = null, DateTimeOffset? CompletionAt = null,
    int FreshMinutes = HomeDeviceProfile.DefaultFreshMinutes, SystemReading? System = null);

// Runs alongside the event engine on the same serialized feed. Only projections emit device occurrences.
public sealed class HomeDeviceProjection(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public const string PowerOn = "power_on", PowerOff = "power_off", CycleCompleted = "cycle_completed", DeviceError = "device_error";
    private readonly Dictionary<string, EntityObservation> raw = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeviceTrack> devices = new(StringComparer.Ordinal);
    private Dictionary<string, HomeDeviceProfile> profiles = new(StringComparer.Ordinal);
    private ILookup<string, string> dependents = Array.Empty<string>().ToLookup(id => id);
    private bool ready;

    public HomeDeviceReading? Read(string id) => devices.GetValueOrDefault(id)?.Reading;

    public EntityBaseline? ReplaceProfiles(IEnumerable<HomeDeviceProfile> settings)
    {
        var next = settings.ToDictionary(p => p.EntityId, StringComparer.Ordinal);
        var changed = profiles.Keys.Union(next.Keys, StringComparer.Ordinal)
            .Where(id => !Equivalent(profiles.GetValueOrDefault(id), next.GetValueOrDefault(id))).ToArray();
        profiles = next;
        dependents = profiles.Values.SelectMany(p => p.Links.Values.Select(id => (id, p.EntityId)))
            .ToLookup(pair => pair.id, pair => pair.EntityId, StringComparer.Ordinal);
        if (!ready || changed.Length == 0) return null;
        foreach (var id in changed)
        {
            devices.Remove(id);
            if (raw.TryGetValue(id, out var primary)) Recompute(primary, primary, baseline: true);
        }
        return Baseline();
    }

    private static bool Equivalent(HomeDeviceProfile? before, HomeDeviceProfile? after) =>
        before == after || (before != null && after != null && before.Kind == after.Kind
            && before.FreshMinutes == after.FreshMinutes && before.CompletionEventType == after.CompletionEventType
            && before.ExpectedState == after.ExpectedState && before.ConfirmationSeconds == after.ConfirmationSeconds
            && before.Members.SequenceEqual(after.Members) && before.FractionMetrics.SequenceEqual(after.FractionMetrics)
            && before.Links.Count == after.Links.Count && before.Links.All(pair => after.Links.GetValueOrDefault(pair.Key) == pair.Value));

    public IReadOnlyList<EntityFeed> Apply(EntityFeed feed)
    {
        if (feed is EntityFeedDisconnected)
        {
            ready = false; raw.Clear(); devices.Clear();
            return [feed];
        }
        if (feed is EntityBaseline snapshot)
        {
            raw.Clear(); devices.Clear();
            foreach (var observation in snapshot.Entities) raw[observation.EntityId] = observation;
            foreach (var observation in raw.Values) Recompute(observation, observation, baseline: true);
            ready = true;
            return [Baseline()];
        }
        if (!ready || feed is not EntityUpdate update) return [feed];
        var current = update.Observation;
        if (raw.TryGetValue(current.EntityId, out var previous) && current.UpdatedAt <= previous.UpdatedAt) return [];
        raw[current.EntityId] = current;
        var result = new List<EntityFeed> { new EntityUpdate(Recompute(current, current)) };
        foreach (var id in dependents[current.EntityId])
            if (raw.TryGetValue(id, out var primary)) result.Add(new EntityUpdate(Recompute(primary, current)));
        return result;
    }

    private EntityBaseline Baseline() => new(raw.Values.Select(observation =>
        devices.GetValueOrDefault(observation.EntityId)?.Reading.Observation ?? observation).ToArray());

    public static bool UsesWasher(HomeDeviceProfile? profile, EntityObservation? observation) => !HomeDeviceProfile.IsSystem(profile?.Kind ?? HomeDeviceKind.Automatic) && profile?.Kind != HomeDeviceKind.Sensor
        && (profile?.Kind == HomeDeviceKind.Washer || profile?.Links.Count > 0 || Get(observation, "icon") == "mdi:washing-machine");

    public static string? Get(EntityObservation? observation, string key) => observation?.Details?.Attributes?.GetValueOrDefault(key);
    private static string? ActiveAttribute(EntityObservation? observation, string key) =>
        observation?.Available == true ? Get(observation, key) : null;

    private EntityObservation Recompute(EntityObservation main, EntityObservation update, bool baseline = false)
    {
        var id = main.EntityId;
        var profile = profiles.GetValueOrDefault(id);
        var previous = devices.GetValueOrDefault(id);
        var domain = HomeEntityCatalog.Domain(id);
        var washer = domain == EntityDomain.Sensor && (UsesWasher(profile, main) || previous?.Reading.IsWasher == true);
        var system = profile != null && HomeDeviceProfile.IsSystem(profile.Kind);
        if (!system && domain != EntityDomain.MediaPlayer && !washer) return main;

        var revision = update.UpdatedAt;
        if (previous != null && revision <= previous.Reading.Observation.UpdatedAt)
            revision = previous.Reading.Observation.UpdatedAt.AddTicks(1);
        var observation = main with { UpdatedAt = revision, Occurrence = null };
        var track = system ? ProjectSystem(profile!, observation, previous, baseline)
            : washer ? ProjectWasher(profile, main, update, observation, previous, baseline)
            : ProjectMedia(profile, main, update, observation, previous, baseline);
        devices[id] = track;
        return track.Reading.Observation;
    }

    // Local confirmation only: no network polling or history. Disconnect/baseline discards pending incidents.
    public IReadOnlyList<EntityFeed> Tick()
    {
        if (!ready) return [];
        var feeds = new List<EntityFeed>();
        foreach (var profile in profiles.Values.Where(profile => HomeDeviceProfile.IsSystem(profile.Kind)))
        {
            if (devices.GetValueOrDefault(profile.EntityId)?.PendingSince is not { } since
                || clock.GetElapsedTime(since).TotalSeconds < profile.ConfirmationSeconds
                || !raw.TryGetValue(profile.EntityId, out var main)) continue;
            var observation = Recompute(main, main with { UpdatedAt = clock.GetUtcNow() });
            if (observation.Occurrence != null) feeds.Add(new EntityUpdate(observation));
        }
        return feeds;
    }

    private DeviceTrack ProjectSystem(HomeDeviceProfile profile, EntityObservation projected, DeviceTrack? previous, bool baseline)
    {
        var reading = ProxmoxSystems.Read(profile, raw, clock.GetUtcNow());
        var signal = ProxmoxSystems.Incident(profile, reading.State);
        var pending = previous?.PendingSignal;
        var since = previous?.PendingSince;
        var confirmed = previous?.Confirmed == true;
        var suppressed = previous?.Suppressed == true;
        if (baseline || previous == null) { suppressed = signal != null; pending = null; since = null; confirmed = false; }
        else if (reading.State == SystemRunState.Unknown) { pending = null; since = null; }
        else if (signal == null)
        {
            if (confirmed) projected = Signal(projected, ProxmoxSystems.Recovered);
            pending = null; since = null; confirmed = suppressed = false;
        }
        else if (!suppressed && !confirmed)
        {
            if (pending != signal) { pending = signal; since = clock.GetTimestamp(); }
            if (since is { } start && clock.GetElapsedTime(start).TotalSeconds >= profile.ConfirmationSeconds)
            {
                projected = Signal(projected, signal); confirmed = true; pending = null; since = null;
            }
        }
        return new(new(projected, IsWasher: false, System: reading), PendingSignal: pending, PendingSince: since, Confirmed: confirmed, Suppressed: suppressed);
    }

    private EntityObservation? Linked(HomeDeviceProfile? profile, DeviceRole role) =>
        profile?.Links.GetValueOrDefault(role) is { } id ? raw.GetValueOrDefault(id) : null;

    private DeviceTrack ProjectMedia(HomeDeviceProfile? profile, EntityObservation main, EntityObservation update,
        EntityObservation projected, DeviceTrack? previous, bool baseline)
    {
        var link = Linked(profile, DeviceRole.Power);
        var linked = Flag(link);
        var power = linked ?? (main.Available ? main.Value switch
        {
            "off" => false, "on" or "playing" or "paused" or "idle" or "buffering" => true, _ => (bool?)null
        } : null);
        var old = previous?.Reading;
        var changed = old?.Power is { } was && power is { } now && was != now
            && (update.EntityId == main.EntityId || linked != null && previous?.BoundPower != null);
        var at = linked != null ? link?.Details?.ChangedAt : power == old?.Power ? old?.PowerChangedAt : null;
        if (at == null && power != null && changed)
            at = update.Details?.ChangedAt ?? (update.UpdatedAt != default ? update.UpdatedAt : null);
        // An already-active player may have entered its playback state long after power-on.
        if (at == null && power == false && main.Value == "off" && main.Available) at = main.Details?.ChangedAt;
        var state = linked == false ? "off" : main.Available && (linked != true || main.Value != "off")
            ? main.Value : linked == true ? "on" : main.Value;
        projected = projected with { Value = state };
        if (!baseline && changed) projected = Signal(projected, power == true ? PowerOn : PowerOff);
        return new(new(projected, IsWasher: false, Power: power, PowerChangedAt: at, PowerFromLink: linked != null), BoundPower: linked);
    }

    private DeviceTrack ProjectWasher(HomeDeviceProfile? profile, EntityObservation main, EntityObservation update,
        EntityObservation projected, DeviceTrack? previous, bool baseline)
    {
        var runLink = Linked(profile, DeviceRole.RunState);
        var run = (runLink?.Available == true ? WasherState(runLink.Value) : null)
            ?? WasherState(ActiveAttribute(main, "run_state")) ?? WasherState(ActiveAttribute(main, "process_state"))
            ?? WasherState(main.Available ? main.Value : null);
        var finishLink = Linked(profile, DeviceRole.Completion);
        var errorLink = Linked(profile, DeviceRole.Error);
        var boundFinish = Flag(finishLink);
        var attrFinish = Flag(ActiveAttribute(main, "run_completed"));
        var running = run is "washing" or "paused";
        var newRun = running && previous?.Run is not (null or "washing" or "paused");
        var eventStamp = finishLink?.Available == true && finishLink.Occurrence is { } point
            && (profile?.CompletionEventType == null || point.Type == profile.CompletionEventType) ? point.Timestamp : (DateTimeOffset?)null;
        var eventEdge = eventStamp != null && update.EntityId == finishLink?.EntityId
            && previous?.EventAvailable == true && (previous.LastCompletionEvent == null || eventStamp > previous.LastCompletionEvent);
        var explicitEdge = (boundFinish == true && previous?.BoundFinish == false)
            || (attrFinish == true && (previous?.AttrFinish == false || (previous?.Running == true && previous.MainAvailable && previous.AttrFinish == null)));
        // A terminal run-state transition must come from a known active cycle.
        var terminalEdge = run == "completed" && previous?.Running == true;
        var hasObservedRun = running || previous?.HasObservedRun == true;
        var resetReported = !hasObservedRun && run != "completed" && boundFinish != true && attrFinish != true
            && (previous?.BoundFinish == true && boundFinish == false || previous?.AttrFinish == true && attrFinish == false);
        var eventWithoutRunState = eventEdge && !hasObservedRun && attrFinish == null && boundFinish == null;
        var complete = previous?.Latched == true && !newRun && !resetReported && !eventWithoutRunState;
        var finishedNow = !baseline && previous != null && !complete && (eventEdge || explicitEdge || terminalEdge);
        // A resumed source can describe an already-completed cycle without establishing a new edge.
        if (!running && (run == "completed" || boundFinish == true && previous?.BoundFinish == null
            || attrFinish == true && previous?.MainAvailable != true)) complete = true;
        complete |= finishedNow;
        var completionAt = finishedNow ? eventEdge ? eventStamp : update.UpdatedAt
            : complete ? previous?.Reading.CompletionAt : null;
        var errorText = Clean(ActiveAttribute(main, "error_message") ?? ActiveAttribute(main, "error_msg"));
        var error = Flag(errorLink) ?? Flag(ActiveAttribute(main, "error_state")) ?? (run == "error" || errorText != null);
        var available = main.Available || runLink?.Available == true || boundFinish != null || Flag(errorLink) != null
            || complete && finishLink?.Available == true || finishedNow;
        var state = available ? error ? "error" : complete ? "completed" : run == "completed" ? null : run : "unavailable";
        projected = projected with { Value = state, Available = available };
        var errorNow = !baseline && previous != null && error && !previous.Error && previous.Reading.Observation.Available;
        if (finishedNow) projected = Signal(projected, CycleCompleted, errorNow ? DeviceError : null);
        else if (errorNow) projected = Signal(projected, DeviceError);

        var remainLink = Linked(profile, DeviceRole.Remaining);
        var cycleStart = newRun ? update.UpdatedAt : previous?.CycleStart;
        var primaryTime = DeviceTime.Parse(ActiveAttribute(main, "remain_time"));
        var auxiliaryTime = remainLink?.Available == true && (cycleStart == null || remainLink.UpdatedAt >= cycleStart)
            ? DeviceTime.Parse(remainLink.Value, Get(remainLink, "unit_of_measurement"), remainLink.Details?.DeviceClass == "timestamp")
            : default;
        var useAux = auxiliaryTime.Kind is DeviceTimeKind.Duration or DeviceTimeKind.Timestamp
            || (primaryTime.Kind == DeviceTimeKind.Unknown && auxiliaryTime.Kind == DeviceTimeKind.Invalid);
        var remaining = useAux ? auxiliaryTime : primaryTime;
        var remainingSource = useAux ? remainLink! : main;
        var old = previous?.Reading;
        var readAt = old?.Remaining == remaining && previous?.RemainingSource == remainingSource.EntityId && !newRun
            ? old.RemainingReadAt : remainingSource.UpdatedAt == default ? null : remainingSource.UpdatedAt;
        var initial = DeviceTime.Parse(ActiveAttribute(main, "initial_time"));
        var eta = remaining.Kind == DeviceTimeKind.Timestamp ? remaining.Timestamp : DeviceTime.ReadTimestamp(ActiveAttribute(main, "end_time"));
        var etaAt = eta == null ? null : old?.ExpectedEnd == eta && !newRun ? old.ExpectedEndReadAt
            : remaining.Kind == DeviceTimeKind.Timestamp ? readAt : main.UpdatedAt;
        var reading = new HomeDeviceReading(projected, IsWasher: true, Course: Clean(ActiveAttribute(main, "current_course")), Error: error ? errorText : null,
            Remaining: remaining, RemainingReadAt: readAt, Total: initial.Kind == DeviceTimeKind.Duration ? initial.Duration : null,
            ExpectedEnd: eta, ExpectedEndReadAt: etaAt, CompletionAt: completionAt, FreshMinutes: profile?.FreshMinutes ?? HomeDeviceProfile.DefaultFreshMinutes);
        return new(reading, run ?? previous?.Run, running, main.Available, boundFinish, attrFinish, finishLink?.Available == true,
            eventStamp ?? previous?.LastCompletionEvent, complete, error, remainingSource.EntityId,
            HasObservedRun: hasObservedRun, CycleStart: cycleStart);
    }

    private static EntityObservation Signal(EntityObservation observation, string type, string? additional = null) =>
        observation with { Occurrence = new(observation.UpdatedAt, type, ConfirmedDeviceSignal: true, AdditionalDeviceSignal: additional) };
    private static bool? Flag(EntityObservation? value) => value?.Available == true ? Flag(value.Value) : null;
    private static bool? Flag(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "1" => true, "off" or "false" or "0" => false, _ => null
    };
    private static string? Clean(string? value) => value?.Trim().ToLowerInvariant() is null or "" or "-" or "--" or "none" or "unknown" or "unavailable"
        or "no error" or "no_error" or "error_noerror" or "error_noerror_title" or "off" or "false" or "0" ? null : value;

    private static string? WasherState(string? value) => value?.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_') switch
    {
        "off" or "power_off" or "state_power_off" => "off",
        "on" => "powered",
        "idle" or "ready" or "initial" or "state_initial" or "standby" => "idle",
        "run" or "running" or "state_run" or "state_running" or "washing" or "wash" or "state_wash" or "rinsing" or "rinse" or "state_rinse"
            or "spinning" or "spin" or "state_spin" or "drying" or "state_dry" => "washing",
        "pause" or "paused" or "state_pause" => "paused",
        "complete" or "completed" or "finished" or "end" or "state_end" or "state_complete" => "completed",
        "error" or "fault" or "state_error" => "error",
        _ => null
    };

    private sealed record DeviceTrack(HomeDeviceReading Reading, string? Run = null, bool Running = false,
        bool MainAvailable = false, bool? BoundFinish = null, bool? AttrFinish = null, bool EventAvailable = false,
        DateTimeOffset? LastCompletionEvent = null, bool Latched = false, bool Error = false, string? RemainingSource = null,
        bool? BoundPower = null, bool HasObservedRun = false, DateTimeOffset? CycleStart = null,
        string? PendingSignal = null, long? PendingSince = null, bool Confirmed = false, bool Suppressed = false);
}
