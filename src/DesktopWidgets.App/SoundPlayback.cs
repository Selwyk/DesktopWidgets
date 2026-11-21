using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DesktopWidgets.App;

public sealed class SoundPlayback(Dispatcher dispatcher) : IDisposable
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PlaybackLimit = TimeSpan.FromSeconds(30);
    private Playback? active;
    private (long Time, NotificationPriority Priority)? lastAutomatic;
    private bool disposed;

    public async Task<string?> PlayAsync(SoundCue cue, bool preview = false, NotificationPriority priority = NotificationPriority.Informational)
    {
        dispatcher.VerifyAccess();
        if (disposed || cue.Source == NotificationSound.Off || cue.Volume <= 0) return null;
        var now = TimeProvider.System.GetTimestamp();
        if (preview && active is { IsPreview: false, Priority: > NotificationPriority.Informational })
            return "Hay un aviso prioritario en reproducción.";
        if (!preview && (active != null && priority <= active.Priority
            || active == null && lastAutomatic is { } last && priority <= last.Priority
                && TimeProvider.System.GetElapsedTime(last.Time, now) < TimeSpan.FromMilliseconds(750)))
            return null;
        Stop();
        using var playback = new Playback(preview, preview ? NotificationPriority.Informational : priority);
        active = playback;
        if (!preview) lastAutomatic = (now, priority);
        var token = playback.Cancellation.Token;
        var player = playback.Player;
        var opened = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Fail(string message)
        {
            opened.TrySetResult(message);
            finished.TrySetResult(message);
        }
        void OnOpened(object? sender, EventArgs args)
        {
            if (token.IsCancellationRequested) return;
            if (!player.HasAudio || player.HasVideo)
            {
                Fail("El archivo debe contener solo audio WAV o MP3.");
                return;
            }
            try
            {
                player.Play();
                opened.TrySetResult(null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                Fail("Windows no pudo reproducir el sonido.");
            }
        }
        void OnFinished(object? sender, EventArgs args) => finished.TrySetResult(null);
        void OnFailed(object? sender, ExceptionEventArgs args) => Fail("Windows no pudo abrir o reproducir el archivo de sonido.");
        player.MediaOpened += OnOpened;
        player.MediaEnded += OnFinished;
        player.MediaFailed += OnFailed;
        try
        {
            var (uri, error) = await Task.Run(() => Resolve(cue), token).WaitAsync(OpenTimeout, token);
            if (uri == null) return error;
            token.ThrowIfCancellationRequested();
            player.Volume = Math.Clamp(cue.Volume, 0, 100) / 100d;
            player.Open(uri);
            var openError = await opened.Task.WaitAsync(OpenTimeout, token);
            if (openError != null) return openError;
            try { return await finished.Task.WaitAsync(PlaybackLimit, token); }
            catch (TimeoutException) { return null; } // Bound long clips without looping or queuing them.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (TimeoutException) { return "Windows tardó demasiado en abrir el archivo de sonido."; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException or COMException)
        {
            return "No se pudo acceder al archivo de sonido o reproducirlo.";
        }
        finally
        {
            player.MediaOpened -= OnOpened;
            player.MediaEnded -= OnFinished;
            player.MediaFailed -= OnFailed;
            if (ReferenceEquals(active, playback)) active = null;
        }
    }

    private static (Uri? Uri, string? Error) Resolve(SoundCue cue)
    {
        var fileName = cue.Source switch
        {
            NotificationSound.Soft => "soft.wav",
            NotificationSound.StateChange => "state-change.wav",
            NotificationSound.Notice => "notice.wav",
            NotificationSound.Alert => "alert.wav",
            _ => null
        };
        var path = cue.Source == NotificationSound.Custom ? cue.FilePath
            : fileName == null ? null : Path.Combine(AppContext.BaseDirectory, "Sounds", fileName);
        if (path is not { Length: >= 3 } || path[1] != ':' || !Path.IsPathFullyQualified(path))
            return (null, "Elige un archivo WAV o MP3 de una unidad local.");
        var fullPath = Path.GetFullPath(path);
        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            return (null, "Elige un archivo WAV o MP3.");
        if (new DriveInfo(Path.GetPathRoot(fullPath)!).DriveType == DriveType.Network)
            return (null, "Elige un archivo WAV o MP3 de una unidad local.");
        if (!File.Exists(fullPath)) return (null, "No se encontró el archivo de sonido. Comprueba su ubicación.");
        return (new Uri(fullPath, UriKind.Absolute), null);
    }

    public void Stop()
    {
        dispatcher.VerifyAccess();
        if (active is not { } playback) return;
        active = null;
        playback.Cancellation.Cancel();
        playback.Close();
    }

    public void StopPreview()
    {
        dispatcher.VerifyAccess();
        if (active is { IsPreview: true }) Stop();
    }

    public void Dispose()
    {
        Stop();
        disposed = true;
    }

    private sealed class Playback(bool isPreview, NotificationPriority priority) : IDisposable
    {
        public bool IsPreview { get; } = isPreview;
        public NotificationPriority Priority { get; } = priority;
        public CancellationTokenSource Cancellation { get; } = new();
        public MediaPlayer Player { get; } = new();
        private bool closed;
        public void Close()
        {
            if (closed) return;
            closed = true;
            Player.Close();
        }
        public void Dispose()
        {
            Close();
            Cancellation.Dispose();
        }
    }
}
