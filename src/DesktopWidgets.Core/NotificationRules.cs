namespace DesktopWidgets.Core;

public enum EntityTrigger { Transition, Enter, Leave, Occurrence, AvailabilityLost, AvailabilityRestored }
public enum NotificationSound { Off, Soft, StateChange, Notice, Alert, Custom }
public enum NotificationPriority { Informational, Important, Critical }

public sealed record SoundCue(NotificationSound Source = NotificationSound.Off, int Volume = 40, string? FilePath = null);
public sealed record BlinkEffect(int DurationMs = 3000, int PeriodMs = 800, string Color = BlinkEffect.DefaultColor, bool Enabled = true)
{
    public const int MinimumDurationMs = 500, MaximumDurationMs = 15000;
    public const int MinimumPeriodMs = 400, MaximumPeriodMs = 2000;
    public const string DefaultColor = "#FFC857";
}

public sealed record NotificationRule
{
    public string EntityId { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public EntityTrigger Trigger { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? OccurrenceType { get; init; }
    public SoundCue Sound { get; init; } = new();
    public BlinkEffect? Blink { get; init; }
    public int CooldownSeconds { get; init; } = 5;
    public NotificationPriority Priority { get; init; }

    internal (string EntityId, EntityTrigger Trigger, string? From, string? To, string? Type) Condition =>
        (EntityId, Trigger, Trigger is EntityTrigger.Transition or EntityTrigger.Leave ? From : null,
            Trigger is EntityTrigger.Transition or EntityTrigger.Enter ? To : null, Trigger == EntityTrigger.Occurrence ? OccurrenceType : null);

    public const int MaxRules = 4000;
    public const int MaxCooldownSeconds = 3600;

    public NotificationRule Normalize()
    {
        var color = Blink?.Color;
        if (!EntityPresentation.IsColor(color))
            color = BlinkEffect.DefaultColor;
        var source = Sound?.Source ?? NotificationSound.Off;
        var sound = new SoundCue(Enum.IsDefined(source) ? source : NotificationSound.Off,
            Math.Clamp(Sound?.Volume ?? 40, 0, 100), Clean(Sound?.FilePath, 32767));
        return this with
        {
            EntityId = Clean(EntityId, 255) ?? "",
            Enabled = Enabled && Enum.IsDefined(Trigger),
            Trigger = Enum.IsDefined(Trigger) ? Trigger : EntityTrigger.Transition,
            From = Clean(From, 255),
            To = Clean(To, 255),
            OccurrenceType = Clean(OccurrenceType, 255),
            Priority = Enum.IsDefined(Priority) ? Priority : NotificationPriority.Informational,
            Sound = sound,
            Blink = Blink == null ? null : new(
                Math.Clamp(Blink.DurationMs, BlinkEffect.MinimumDurationMs, BlinkEffect.MaximumDurationMs),
                Math.Clamp(Blink.PeriodMs, BlinkEffect.MinimumPeriodMs, BlinkEffect.MaximumPeriodMs), color!, Blink.Enabled),
            CooldownSeconds = Math.Clamp(CooldownSeconds, 1, MaxCooldownSeconds)
        };
    }

    private static string? Clean(string? text, int max) => string.IsNullOrWhiteSpace(text) || text.Length > max ? null : text.Trim();
}
