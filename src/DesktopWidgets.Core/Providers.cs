namespace DesktopWidgets.Core;

public enum Availability { Available, Unavailable, Unknown, Unsupported, Reconnecting }
public sealed record EndpointState(Availability Availability, string Name, int? Volume = null, bool? Muted = null, string? Error = null, bool MuteControlSupported = true)
{
    public static EndpointState Missing { get; } = new(Availability.Unavailable, "No disponible");
    public bool CanToggleMute => Availability == Availability.Available && Muted.HasValue && MuteControlSupported;
}
public sealed record AudioState(EndpointState Output, EndpointState Input);
public interface IWidgetProvider : IDisposable
{
    string Id { get; }
    event Action? Changed;
    void Start();
}
public interface IAudioBackend : IDisposable
{
    event Action<AudioState>? Changed;
    void Start();
    void SetOutputVolume(int value);
    void SetOutputMute(bool mute);
    void ToggleInputMute();
}
public interface IAudioProvider : IWidgetProvider
{
    AudioState State { get; }
    void SetVolume(int value);
    void ToggleMute();
    void ToggleMicrophoneMute();
}
public sealed class AudioProvider : IAudioProvider
{
    private readonly IAudioBackend backend;
    private bool started, disposed;
    private AudioState state = new(new(Availability.Reconnecting, "Conectando…"), new(Availability.Reconnecting, "Conectando…"));
    public AudioProvider(IAudioBackend backend) { this.backend = backend; backend.Changed += OnChanged; }
    public string Id => "audio";
    public AudioState State => Volatile.Read(ref state);
    public event Action? Changed;
    public void Start() { ObjectDisposedException.ThrowIf(disposed, this); if (started) return; started = true; backend.Start(); }
    private void OnChanged(AudioState value) { if (disposed) return; Volatile.Write(ref state, value); Changed?.Invoke(); }
    public void SetVolume(int value) { ObjectDisposedException.ThrowIf(disposed, this); if (State.Output.Availability == Availability.Available) backend.SetOutputVolume(Math.Clamp(value, 0, 100)); }
    public void ToggleMute() { ObjectDisposedException.ThrowIf(disposed, this); if (State.Output.Availability == Availability.Available && State.Output.Muted is { } mute) backend.SetOutputMute(!mute); }
    public void ToggleMicrophoneMute()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (State.Input.CanToggleMute) backend.ToggleInputMute();
    }
    public void Dispose() { if (disposed) return; disposed = true; backend.Changed -= OnChanged; backend.Dispose(); Changed = null; }
}
