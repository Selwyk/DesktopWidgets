using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net.WebSockets;
using System.Text.Json;
using DesktopWidgets.Core;

namespace DesktopWidgets.HomeAssistant;

public sealed class HomeAssistantProvider : IHomeAssistantProvider
{
    private readonly object gate = new();
    private readonly SemaphoreSlim configurationGate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> actionGates = new(StringComparer.Ordinal);
    private readonly IHomeAssistantSessionFactory factory;
    private readonly Func<int, TimeSpan> retryDelay;
    private readonly TimeSpan confirmationTimeout;
    private readonly Dictionary<string, HomeAssistantLight> lights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LightOperation> operations = new(StringComparer.Ordinal);
    private HomeAssistantViewState state = HomeAssistantViewState.Empty;
    private CancellationTokenSource? connectionCancellation;
    private Task? connectionTask;
    private IHomeAssistantSession? activeSession;
    private bool disposed;
    private long generation;
    public HomeAssistantProvider(IHomeAssistantSessionFactory? factory = null, TimeSpan? confirmationTimeout = null, Func<int, TimeSpan>? retryDelay = null)
    {
        this.factory = factory ?? new HomeAssistantSessionFactory();
        this.confirmationTimeout = confirmationTimeout ?? TimeSpan.FromSeconds(12);
        this.retryDelay = retryDelay ?? (n => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(n, 5)))));
    }
    public string Id => "homeassistant";
    public HomeAssistantViewState State => Volatile.Read(ref state);
    public event Action? Changed;
    public void Start() => ObjectDisposedException.ThrowIf(disposed, this);
    public async Task ConfigureAsync(HomeAssistantConnectionSettings settings, string? token, CancellationToken cancellationToken = default)
    {
        await configurationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Task? previous;
            lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); connectionCancellation?.Cancel(); previous = connectionTask; }
            if (previous != null) await previous.ConfigureAwait(false);
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                connectionCancellation?.Dispose(); connectionCancellation = null; connectionTask = null;
                lights.Clear(); versions.Clear(); operations.Clear(); generation++;
            }
            if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.ServerUrl)) { Publish(HomeAssistantConnectionState.Unconfigured); return; }
            Uri server;
            try { server = HomeAssistantAddress.Parse(settings.ServerUrl); }
            catch (ArgumentException) { Publish(HomeAssistantConnectionState.Disconnected, "Dirección de Home Assistant no válida."); return; }
            if (string.IsNullOrWhiteSpace(token)) { Publish(HomeAssistantConnectionState.Unconfigured, "Falta configurar el token de Home Assistant."); return; }
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                connectionCancellation = new CancellationTokenSource(); var ct = connectionCancellation.Token;
                connectionTask = Task.Run(() => ConnectLoopAsync(server, token, ct), CancellationToken.None);
            }
        }
        finally { configurationGate.Release(); }
    }
    private async Task ConnectLoopAsync(Uri server, string token, CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            Publish(attempt == 0 ? HomeAssistantConnectionState.Connecting : HomeAssistantConnectionState.Reconnecting, attempt == 0 ? null : "Sin conexión. Reintentando…");
            try
            {
                await using var session = factory.Create(server, token);
                lock (gate) { if (disposed) return; activeSession = session; }
                var snapshot = await session.InitializeAsync(ct).ConfigureAwait(false);
                lock (gate)
                {
                    lights.Clear(); versions.Clear();
                    foreach (var light in snapshot.Where(l => HomeAssistantContract.IsLight(l.EntityId))) { lights[light.EntityId] = light; versions[light.EntityId] = light.UpdatedAt; }
                }
                Publish(HomeAssistantConnectionState.Connected);
                attempt = 0;
                await foreach (var change in session.ObserveAsync(ct).ConfigureAwait(false)) Apply(change);
                if (!ct.IsCancellationRequested) throw new HomeAssistantException(HomeAssistantFailure.Connection, "Conexión interrumpida.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (HomeAssistantException ex) when (ex.Kind == HomeAssistantFailure.Authentication)
            { Publish(HomeAssistantConnectionState.AuthenticationFailed, ex.Message); return; }
            catch (Exception ex) when (ex is HomeAssistantException or HttpRequestException or WebSocketException or IOException or JsonException or OperationCanceledException or ArgumentException)
            {
                Publish(HomeAssistantConnectionState.Reconnecting, ex is HomeAssistantException known ? known.Message : "No se pudo conectar con Home Assistant.");
            }
            finally { lock (gate) activeSession = null; }
            try { await Task.Delay(retryDelay(attempt++), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }
    private void Apply(HomeAssistantChange change, long? expectedGeneration = null)
    {
        lock (gate)
        {
            if (disposed || (expectedGeneration != null && expectedGeneration != generation) || !HomeAssistantContract.IsLight(change.EntityId)) return;
            if (versions.TryGetValue(change.EntityId, out var version) && change.OccurredAt < version) return;
            versions[change.EntityId] = change.OccurredAt;
            if (change.Light == null) lights.Remove(change.EntityId); else lights[change.EntityId] = change.Light;
            SetSnapshotLocked(state.Connection, state.Error);
        }
        Changed?.Invoke();
    }
    private void Publish(HomeAssistantConnectionState connection, string? error = null)
    {
        lock (gate) { if (disposed) return; SetSnapshotLocked(connection, error); }
        Changed?.Invoke();
    }
    private void SetSnapshotLocked(HomeAssistantConnectionState connection, string? error) => Volatile.Write(ref state,
        new(connection, new ReadOnlyDictionary<string, HomeAssistantLight>(new Dictionary<string, HomeAssistantLight>(lights, StringComparer.Ordinal)), new ReadOnlyDictionary<string, LightOperation>(new Dictionary<string, LightOperation>(operations, StringComparer.Ordinal)), error));
    private void SetOperation(string id, bool pending, string? error = null, long? expectedGeneration = null)
    {
        lock (gate) { if (disposed || (expectedGeneration != null && expectedGeneration != generation)) return; operations[id] = new(pending, error); SetSnapshotLocked(state.Connection, state.Error); }
        Changed?.Invoke();
    }
    public Task<LightActionResult> ToggleAsync(string id, CancellationToken ct = default) => ExecuteAsync(id, null, null, ct);
    public Task<LightActionResult> SetPowerAsync(string id, bool on, CancellationToken ct = default) => ExecuteAsync(id, on, null, ct);
    public Task<LightActionResult> SetBrightnessAsync(string id, int percent, CancellationToken ct = default) => ExecuteAsync(id, percent > 0, Math.Clamp(percent, 0, 100), ct);
    private async Task<LightActionResult> ExecuteAsync(string id, bool? desiredPower, int? brightness, CancellationToken caller)
    {
        if (!HomeAssistantContract.IsLight(id)) return new(false, "Selecciona una entidad light.* válida.");
        var actionGate = actionGates.GetOrAdd(id, _ => new(1, 1));
        if (!await actionGate.WaitAsync(0, caller).ConfigureAwait(false)) return new(false, "Ya hay una acción pendiente para esta luz.");
        Action? observe = null;
        long actionGeneration = -1;
        LightActionResult FailAction(string error) => Fail(id, error, actionGeneration);
        try
        {
            IHomeAssistantSession? session; CancellationToken connectionToken;
            lock (gate)
            {
                if (disposed) return new(false, "Proveedor cerrado.");
                session = activeSession; connectionToken = connectionCancellation?.Token ?? new CancellationToken(true); actionGeneration = generation;
            }
            var current = State.Lights.GetValueOrDefault(id);
            if (session == null || State.Connection != HomeAssistantConnectionState.Connected || current == null || current.Power is not (LightPowerState.On or LightPowerState.Off)) return FailAction("La luz no está disponible para control.");
            if (brightness != null && !current.SupportsBrightness) return FailAction("Esta luz no permite regular intensidad.");
            var target = desiredPower ?? current.Power != LightPowerState.On;
            bool Matches(HomeAssistantLight light) => light.Power == (target ? LightPowerState.On : LightPowerState.Off) && (!target || brightness == null || (light.BrightnessPercent is { } b && Math.Abs(b - brightness.Value) <= 1));
            if (desiredPower != null && Matches(current)) { SetOperation(id, false, expectedGeneration: actionGeneration); return new(true); }
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller, connectionToken);
            cancellation.CancelAfter(confirmationTimeout);
            var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            observe = () =>
            {
                var snapshot = State;
                if (snapshot.Connection != HomeAssistantConnectionState.Connected) confirmed.TrySetException(new HomeAssistantException(HomeAssistantFailure.Connection, "Conexión perdida durante la acción."));
                else if (snapshot.Lights.TryGetValue(id, out var actual) && Matches(actual)) confirmed.TrySetResult();
            };
            Changed += observe; SetOperation(id, true, expectedGeneration: actionGeneration);
            var returned = await session.CallServiceAsync(new(id, target, target ? brightness : null), cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            foreach (var light in returned.Where(l => l.EntityId == id)) Apply(new(light.EntityId, light, light.UpdatedAt), actionGeneration);
            observe();
            await confirmed.Task.WaitAsync(cancellation.Token).ConfigureAwait(false);
            SetOperation(id, false, expectedGeneration: actionGeneration); return new(true);
        }
        catch (OperationCanceledException) { return FailAction(caller.IsCancellationRequested ? "Acción cancelada." : "No se recibió confirmación. Se mantiene el estado confirmado."); }
        catch (Exception ex) when (ex is HomeAssistantException or HttpRequestException or IOException or JsonException or ObjectDisposedException)
        {
            var message = ex is HomeAssistantException known ? known.Message : "No se pudo enviar la acción a Home Assistant.";
            if (ex is HomeAssistantException { Kind: HomeAssistantFailure.Authentication })
            {
                lock (gate)
                {
                    if (generation == actionGeneration)
                    {
                        SetSnapshotLocked(HomeAssistantConnectionState.AuthenticationFailed, message);
                        connectionCancellation?.Cancel();
                    }
                }
                Changed?.Invoke();
            }
            return FailAction(message);
        }
        finally { if (observe != null) Changed -= observe; actionGate.Release(); }
    }
    private LightActionResult Fail(string id, string error, long? expectedGeneration = null) { SetOperation(id, false, error, expectedGeneration); return new(false, error); }
    public void Dispose()
    {
        Task? running;
        lock (gate) { if (disposed) return; disposed = true; connectionCancellation?.Cancel(); running = connectionTask; }
        running?.GetAwaiter().GetResult(); connectionCancellation?.Dispose(); Changed = null;
    }
}
