using System.Windows.Threading;

namespace DesktopWidgets.App;

public sealed class NotificationEffects : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly IEntityEventSource? source;
    private readonly Action<string> log;
    private readonly SoundPlayback sound;
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer confirmationTimer;
    private readonly EntityEventEngine engine = new();
    private readonly HomeDeviceProjection devices = new();
    private readonly object gate = new();
    private readonly Dictionary<string, PendingEffects> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pulse> pulses = new(StringComparer.Ordinal);
    private bool queued, resetPending, disposed;

    public event Action? BlinkChanged;

    public NotificationEffects(Dispatcher dispatcher, IEntityEventSource? source, Action<string> log)
    {
        this.dispatcher = dispatcher;
        this.source = source;
        this.log = log;
        sound = new(dispatcher);
        timer = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += OnTick;
        confirmationTimer = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        confirmationTimer.Tick += OnConfirmationTick;
        if (source != null) source.EntityFeedChanged += OnFeed;
    }

    public void ReplaceRules(AppConfiguration configuration)
    {
        dispatcher.VerifyAccess();
        lock (gate)
        {
            if (devices.ReplaceProfiles(configuration.HomeDevices) is { } baseline) engine.Process(baseline);
            engine.ReplaceRules(configuration.NotificationRules, configuration.NotificationsEnabled);
            pending.Clear();
        }
        ResetEffects();
        confirmationTimer.IsEnabled = configuration.HomeDevices.Any(profile => HomeDeviceProfile.IsSystem(profile.Kind));
    }

    private void OnFeed(EntityFeed feed)
    {
        lock (gate)
        {
            if (disposed) return;
            var responses = devices.Apply(feed).SelectMany(engine.Process).ToArray();
            if (feed is EntityFeedDisconnected)
            {
                pending.Clear();
                resetPending = true;
            }
            else if (responses.Length == 0) return;
            else
            {
                QueueRules(responses);
            }

            if (queued || dispatcher.HasShutdownStarted) return;
            queued = true;
            dispatcher.BeginInvoke(Drain, DispatcherPriority.Background);
        }
    }

    private void QueueRules(IEnumerable<NotificationRule> rules)
    {
        foreach (var rule in rules)
        {
            var effects = pending.GetValueOrDefault(rule.EntityId);
            if (rule.Sound is { Source: not NotificationSound.Off, Volume: > 0 }
                && (effects.Sound == null || rule.Priority >= effects.Sound.Priority)) effects.Sound = rule;
            if (rule.Blink is { Enabled: true } && (effects.Blink == null || rule.Priority >= effects.Blink.Priority)) effects.Blink = rule;
            pending[rule.EntityId] = effects;
        }
    }

    private void OnConfirmationTick(object? sender, EventArgs args)
    {
        lock (gate)
        {
            if (disposed) return;
            QueueRules(devices.Tick().SelectMany(engine.Process));
        }
        Drain();
    }

    public HomeDeviceReading? ReadDevice(string id)
    {
        lock (gate) return devices.Read(id);
    }

    private void Drain()
    {
        PendingEffects[] responses;
        bool reset;
        lock (gate)
        {
            queued = false;
            if (disposed) return;
            reset = resetPending;
            resetPending = false;
            responses = pending.Values.ToArray();
            pending.Clear();
        }
        if (reset) ResetEffects();
        var changed = false;
        foreach (var rule in responses.Select(x => x.Blink).OfType<NotificationRule>())
        {
            if (rule.Blink is { Enabled: true } blink)
            {
                StartBlink(rule.EntityId, blink);
                changed = true;
            }
        }
        var soundRule = responses.Select(x => x.Sound).OfType<NotificationRule>().MaxBy(rule => rule.Priority);
        if (soundRule != null) _ = PlayAutomaticAsync(soundRule);
        if (changed) BlinkChanged?.Invoke();
    }

    private async Task PlayAutomaticAsync(NotificationRule rule)
    {
        if (await sound.PlayAsync(rule.Sound, priority: rule.Priority) is { } error)
            _ = Task.Run(() => log($"Aviso sonoro ({rule.Sound.Source}): {error}"));
    }

    public Task<string?> PreviewSoundAsync(SoundCue cue) => sound.PlayAsync(cue, preview: true);
    public void StopSoundPreview() => sound.StopPreview();

    public void PreviewBlink(string entityId, BlinkEffect effect)
    {
        StartBlink(entityId, effect);
        BlinkChanged?.Invoke();
    }

    public Brush? AccentFor(string entityId) =>
        pulses.TryGetValue(entityId, out var pulse) && pulse.Visible ? pulse.Brush : null;

    private void StartBlink(string entityId, BlinkEffect effect)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(effect.Color));
        brush.Freeze();
        pulses[entityId] = new(effect, brush, TimeProvider.System.GetTimestamp());
        timer.Start();
    }

    private void OnTick(object? sender, EventArgs args)
    {
        var now = TimeProvider.System.GetTimestamp();
        var changed = false;
        foreach (var (entityId, pulse) in pulses)
        {
            var elapsed = TimeProvider.System.GetElapsedTime(pulse.Started, now).TotalMilliseconds;
            if (elapsed >= pulse.Effect.DurationMs)
            {
                pulses.Remove(entityId);
                changed |= pulse.Visible;
                continue;
            }
            var visible = elapsed % pulse.Effect.PeriodMs < pulse.Effect.PeriodMs / 2d;
            changed |= visible != pulse.Visible;
            pulse.Visible = visible;
        }
        if (pulses.Count == 0) timer.Stop();
        if (changed) BlinkChanged?.Invoke();
    }

    private void ResetEffects()
    {
        sound.Stop();
        timer.Stop();
        if (pulses.Count == 0) return;
        pulses.Clear();
        BlinkChanged?.Invoke();
    }

    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (source != null) source.EntityFeedChanged -= OnFeed;
        lock (gate)
        {
            disposed = true;
            pending.Clear();
        }
        ResetEffects();
        timer.Tick -= OnTick;
        confirmationTimer.Stop(); confirmationTimer.Tick -= OnConfirmationTick;
        sound.Dispose();
        BlinkChanged = null;
    }

    private sealed record Pulse(BlinkEffect Effect, Brush Brush, long Started)
    {
        public bool Visible { get; set; } = true;
    }

    private record struct PendingEffects(NotificationRule? Sound, NotificationRule? Blink);
}
