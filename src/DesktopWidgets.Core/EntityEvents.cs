namespace DesktopWidgets.Core;

public sealed record EntityOccurrence(DateTimeOffset Timestamp, string? Type, bool ConfirmedDeviceSignal = false, string? AdditionalDeviceSignal = null);
public sealed record EntityObservation(string EntityId, DateTimeOffset UpdatedAt, bool Available,
    string? Value = null, EntityOccurrence? Occurrence = null, EntityDetails? Details = null);

public abstract record EntityFeed;
public sealed record EntityBaseline(IReadOnlyList<EntityObservation> Entities) : EntityFeed;
public sealed record EntityUpdate(EntityObservation Observation) : EntityFeed;
public sealed record EntityFeedDisconnected : EntityFeed;

public interface IEntityEventSource
{
    event Action<EntityFeed>? EntityFeedChanged;
}

// The caller serializes feed messages and configuration updates.
public sealed class EntityEventEngine(TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Tracked> entities = new(StringComparer.Ordinal);
    private readonly Dictionary<NotificationRule, long> lastNotice = new();
    private ILookup<string, NotificationRule> rules = Array.Empty<NotificationRule>().ToLookup(rule => rule.EntityId, StringComparer.Ordinal);
    private bool ready;

    public void ReplaceRules(IEnumerable<NotificationRule> rules, bool enabled)
    {
        this.rules = (enabled
            ? rules.Where(rule => rule.Enabled && (rule.Blink is { Enabled: true } || rule.Sound is { Source: not NotificationSound.Off, Volume: > 0 }))
                .DistinctBy(rule => rule.Condition)
            : []).ToLookup(rule => rule.EntityId, StringComparer.Ordinal);
        foreach (var key in lastNotice.Keys.Where(key => !this.rules[key.EntityId].Contains(key)).ToArray()) lastNotice.Remove(key);
    }

    public IReadOnlyList<NotificationRule> Process(EntityFeed feed)
    {
        switch (feed)
        {
            case EntityFeedDisconnected:
                ready = false;
                entities.Clear();
                return [];
            case EntityBaseline baseline:
                entities.Clear();
                foreach (var entity in baseline.Entities) Track(entity, null);
                ready = true;
                return [];
            case EntityUpdate update when ready:
                return ProcessUpdate(update.Observation);
            default:
                return [];
        }
    }

    private IReadOnlyList<NotificationRule> ProcessUpdate(EntityObservation current)
    {
        var previous = entities.GetValueOrDefault(current.EntityId);
        if (previous != null && current.UpdatedAt <= previous.Observation.UpdatedAt) return [];
        Track(current, previous);
        if (previous == null || !rules.Contains(current.EntityId)) return [];
        var now = clock.GetTimestamp();
        List<NotificationRule>? matched = null;
        foreach (var rule in rules[current.EntityId])
        {
            if (!Matches(rule, previous, current)) continue;
            var cooldown = TimeSpan.FromSeconds(Math.Max(1, rule.CooldownSeconds));
            if (lastNotice.TryGetValue(rule, out var last) && clock.GetElapsedTime(last, now) < cooldown) continue;
            lastNotice[rule] = now;
            (matched ??= []).Add(rule);
        }
        return matched ?? [];
    }

    private void Track(EntityObservation current, Tracked? previous)
    {
        var last = previous?.LastOccurrence;
        if (current.Occurrence is { } occurrence && (last == null || occurrence.Timestamp > last))
            last = occurrence.Timestamp;
        entities[current.EntityId] = new(current, last);
    }

    private static bool Matches(NotificationRule rule, Tracked previous, EntityObservation current)
    {
        var before = previous.Observation;
        var wasAvailable = IsAvailable(before);
        var isAvailable = IsAvailable(current);
        var changed = wasAvailable && isAvailable && before.Value != null && current.Value != null && before.Value != current.Value;
        return rule.Trigger switch
        {
            EntityTrigger.Transition => changed && (rule.From == null || before.Value == rule.From) && (rule.To == null || current.Value == rule.To),
            EntityTrigger.Enter => changed && rule.To != null && current.Value == rule.To,
            EntityTrigger.Leave => changed && rule.From != null && before.Value == rule.From,
            EntityTrigger.AvailabilityLost => wasAvailable && !isAvailable,
            EntityTrigger.AvailabilityRestored => !wasAvailable && isAvailable,
            EntityTrigger.Occurrence => current.Occurrence is { } occurrence && (occurrence.ConfirmedDeviceSignal || wasAvailable && isAvailable)
                && (previous.LastOccurrence == null || occurrence.Timestamp > previous.LastOccurrence)
                && (rule.OccurrenceType == null || occurrence.Type == rule.OccurrenceType || occurrence.AdditionalDeviceSignal == rule.OccurrenceType),
            _ => false
        };
    }

    private static bool IsAvailable(EntityObservation observation) => observation.Available && observation.Value is not ("unknown" or "unavailable");
    private sealed record Tracked(EntityObservation Observation, DateTimeOffset? LastOccurrence);
}
