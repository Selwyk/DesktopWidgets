using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DesktopWidgets.Core;

namespace DesktopWidgets.Audio;

public sealed class CoreAudioBackend : IAudioBackend
{
    private readonly BlockingCollection<Action> work = new();
    private readonly Action<string>? log;
    private readonly Thread thread;
    private readonly DeviceCallback deviceCallback;
    private readonly EndpointCallback endpointCallback;
    private IMMDeviceEnumerator? enumerator;
    private Binding? output, input;
    private System.Threading.Timer? retry;
    private int started, disposed, refreshPending, bindPending;
    private bool registered;
    private volatile bool needsRetry;
    private Guid context = new("CB539BAC-0B62-4992-BCC1-5CD53DF147EF");
    public CoreAudioBackend(Action<string>? log = null)
    {
        this.log = log;
        deviceCallback = new(RequestBind);
        endpointCallback = new(RequestRefresh);
        thread = new Thread(Run) { IsBackground = true, Name = "DesktopWidgets Core Audio MTA" };
    }
    public event Action<AudioState>? Changed;
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        thread.Start();
        retry = new(_ => { if (needsRetry) RequestRetry(); }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        RequestBind();
    }
    private void Run()
    {
        var initialized = Native.CoInitializeEx(0, 0) >= 0; // COINIT_MULTITHREADED
        try
        {
            foreach (var action in work.GetConsumingEnumerable())
            {
                try { action(); }
                catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException)
                {
                    log?.Invoke($"Core Audio: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    needsRetry = true;
                    Changed?.Invoke(new(new(Availability.Unknown, "Desconocido", Error: "Error de Core Audio"), new(Availability.Unknown, "Desconocido", Error: "Error de Core Audio")));
                }
            }
        }
        finally { ClearBindings(); ClearEnumerator(); if (initialized) Native.CoUninitialize(); }
    }
    private void Enqueue(Action action)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try { work.Add(action); } catch (InvalidOperationException) { /* queue completed during shutdown */ }
    }
    private void RequestBind()
    {
        if (Interlocked.Exchange(ref bindPending, 1) != 0) return;
        Enqueue(() => { Interlocked.Exchange(ref bindPending, 0); Bind(); });
    }
    private void RequestRefresh()
    {
        if (Interlocked.Exchange(ref refreshPending, 1) != 0) return;
        Enqueue(() => { Interlocked.Exchange(ref refreshPending, 0); Publish(); });
    }
    private void RequestRetry()
    {
        if (Interlocked.Exchange(ref bindPending, 1) != 0) return;
        Enqueue(() =>
        {
            Interlocked.Exchange(ref bindPending, 0);
            if (enumerator == null || !registered) { Bind(); return; }
            // A missing microphone must not interrupt a healthy output (or vice versa).
            if (Read(output).Availability != Availability.Available) { ClearBinding(output); output = Open(0); }
            if (Read(input, capture: true).Availability != Availability.Available) { ClearBinding(input); input = Open(1); }
            Publish();
        });
    }
    private void Bind()
    {
        Changed?.Invoke(new(new(Availability.Reconnecting, "Reconectando…"), new(Availability.Reconnecting, "Reconectando…")));
        ClearBindings();
        try
        {
            if (enumerator == null)
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                Check(enumerator.RegisterEndpointNotificationCallback(deviceCallback)); registered = true;
            }
            output = Open(0); input = Open(1); Publish();
        }
        catch (COMException)
        {
            ClearEnumerator(); needsRetry = true;
            Changed?.Invoke(new(EndpointState.Missing, EndpointState.Missing));
        }
    }
    private Binding? Open(int flow)
    {
        IMMDevice? device = null; object? endpoint = null; var name = "Dispositivo";
        try
        {
            Check(enumerator!.GetDefaultAudioEndpoint(flow, 0, out device));
            name = ReadName(device);
            var iid = typeof(IAudioEndpointVolume).GUID;
            Check(device.Activate(ref iid, 1, 0, out endpoint));
            var volume = (IAudioEndpointVolume)endpoint;
            Check(volume.RegisterControlChangeNotify(endpointCallback));
            return new(volume, name);
        }
        catch (COMException ex)
        {
            Release(endpoint);
            log?.Invoke($"Endpoint {(flow == 0 ? "salida" : "entrada")}: 0x{ex.HResult:X8}");
            return ex.HResult == unchecked((int)0x80070490) ? null : new(null, name, ex.HResult == unchecked((int)0x80004002) ? Availability.Unsupported : Availability.Unknown);
        }
        finally { Release(device); }
    }
    private static string ReadName(IMMDevice device)
    {
        IPropertyStore? store = null; var value = new PropVariant();
        try
        {
            Check(device.OpenPropertyStore(0, out store));
            var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            Check(store.GetValue(ref key, out value));
            return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "Dispositivo" : "Dispositivo";
        }
        catch (COMException) { return "Dispositivo (nombre desconocido)"; }
        finally { Native.PropVariantClear(ref value); Release(store); }
    }
    private void Publish()
    {
        var outState = Read(output); var inState = Read(input, capture: true);
        needsRetry = outState.Availability != Availability.Available || inState.Availability != Availability.Available;
        Changed?.Invoke(new(outState, inState));
    }
    private static EndpointState Read(Binding? binding, bool capture = false)
    {
        if (binding == null) return EndpointState.Missing;
        if (binding.Volume == null) return new(binding.Availability, binding.Name);
        try
        {
            Check(binding.Volume.GetMute(out var mute));
            var volumeResult = binding.Volume.GetMasterVolumeLevelScalar(out var scalar);
            int? volume = volumeResult >= 0 && float.IsFinite(scalar) ? Math.Clamp((int)Math.Round(scalar * 100), 0, 100) : null;
            if (capture)
                return new(Availability.Available, binding.Name, Volume: volume, Muted: mute, Error: binding.MuteError, MuteControlSupported: binding.MuteControlSupported);
            Check(volumeResult);
            return volume == null ? new(Availability.Unknown, binding.Name, Error: "Volumen inválido") : new(Availability.Available, binding.Name, volume, mute);
        }
        catch (COMException ex)
        {
            return new(ex.HResult == unchecked((int)0x80004002) ? Availability.Unsupported : Availability.Unknown, binding.Name, Error: "Endpoint inaccesible");
        }
    }
    public void SetOutputVolume(int value) => Enqueue(() =>
    {
        try { if (output?.Volume is { } volume) Check(volume.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 100) / 100f, ref context)); Publish(); }
        catch (COMException) { RequestBind(); }
    });
    public void SetOutputMute(bool mute) => Enqueue(() =>
    {
        try { if (output?.Volume is { } volume) Check(volume.SetMute(mute, ref context)); Publish(); }
        catch (COMException) { RequestBind(); }
    });
    public void ToggleInputMute()
    {
        var requested = Volatile.Read(ref input);
        Enqueue(() =>
        {
            if (requested == null || requested != input || !requested.MuteControlSupported || requested.Volume is not { } endpoint) return;
            try
            {
                Check(endpoint.GetMute(out var muted));
                Check(endpoint.SetMute(!muted, ref context));
                Check(endpoint.GetMute(out var confirmed));
                requested.MuteError = confirmed == muted ? "Windows no confirmó el cambio de mute del micrófono." : null;
            }
            catch (COMException ex)
            {
                log?.Invoke($"Mute de entrada: 0x{ex.HResult:X8}");
                requested.MuteControlSupported = (uint)ex.HResult is not (0x80004001 or 0x80004002 or 0x80070032);
                requested.MuteError = requested.MuteControlSupported
                    ? "Windows no pudo cambiar el mute del micrófono."
                    : "Este dispositivo no admite el control de mute.";
            }
            Publish();
        });
    }
    private void ClearBindings()
    {
        ClearBinding(output); ClearBinding(input);
        output = input = null;
    }
    private void ClearBinding(Binding? binding)
    {
        if (binding?.Volume is not { } volume) return;
        var hr = volume.UnregisterControlChangeNotify(endpointCallback);
        if (hr < 0) log?.Invoke($"Unregister endpoint: 0x{hr:X8}");
        Release(volume);
    }
    private void ClearEnumerator()
    {
        if (enumerator == null) return;
        if (registered)
        {
            var hr = enumerator.UnregisterEndpointNotificationCallback(deviceCallback);
            if (hr < 0) log?.Invoke($"Unregister dispositivos: 0x{hr:X8}");
        }
        registered = false; Release(enumerator); enumerator = null;
    }
    private static void Release(object? instance) { if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance); }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        retry?.Dispose(); work.CompleteAdding();
        if (Volatile.Read(ref started) != 0 && Thread.CurrentThread != thread) thread.Join();
        work.Dispose(); Changed = null;
    }
    private sealed class Binding(IAudioEndpointVolume? volume, string name, Availability availability = Availability.Available)
    {
        public IAudioEndpointVolume? Volume { get; } = volume;
        public string Name { get; } = name;
        public Availability Availability { get; } = availability;
        public bool MuteControlSupported { get; set; } = true;
        public string? MuteError { get; set; }
    }
}
