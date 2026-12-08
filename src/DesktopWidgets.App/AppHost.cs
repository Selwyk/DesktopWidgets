using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DesktopWidgets.App;

public sealed class AppHost : IDisposable
{
    private readonly string data;
    private readonly IConfigurationStore store;
    private readonly DispatcherTimer saveTimer;
    private readonly bool diagnostics;
    private Forms.NotifyIcon? tray;
    private SelectorWindow? selector;
    private EditorWindow? editor;
    private HomeAssistantSetupWindow? homeAssistantSetup;
    private NotificationRulesWindow? notificationRules;
    private bool disposed, exiting, loading;
    public IAudioProvider Audio { get; }
    public IHomeAssistantProvider HomeAssistant { get; }
    public IHomeAssistantCredentialStore Credentials { get; }
    public NotificationEffects Notifications { get; }
    public BarManager Manager { get; }
    internal IReadOnlyList<TimeSpan> TopmostRetries { get; }
    internal TimeSpan CoverCheck { get; }
    internal void Log(string message) => LocalLog.Write(data, message);
    public string? Status { get; private set; }
    public bool TrayVisible => tray?.Visible == true;
    public List<BarWindow> Windows { get; } = [];
    public event Action? NotificationSettingsChanged;
    public AppHost(string data, IAudioProvider audio, bool diagnostics = false, IHomeAssistantProvider? homeAssistant = null, IHomeAssistantCredentialStore? credentials = null, IReadOnlyList<TimeSpan>? topmostRetries = null, TimeSpan? coverCheck = null)
    {
        this.data = data; this.diagnostics = diagnostics; Audio = audio;
        // Zero disables the watch; diagnostics runs opt in so tests stay deterministic.
        CoverCheck = coverCheck ?? (diagnostics ? TimeSpan.Zero : TimeSpan.FromMilliseconds(200));
        // Waits between attempts: 2, 5, 10, 20, 40 and 60 seconds after a bar loads.
        TopmostRetries = topmostRetries ?? new[] { 2, 3, 5, 10, 20, 20 }.Select(s => TimeSpan.FromSeconds(s)).ToArray();
        HomeAssistant = homeAssistant ?? new DesktopWidgets.HomeAssistant.HomeAssistantProvider(log: message => LocalLog.Write(data, message));
        Credentials = credentials ?? new DpapiCredentialStore(data);
        store = new ConfigurationStore(Path.Combine(data, "settings.json"));
        var loaded = store.Load(); Status = loaded.Warning;
        Notifications = new(Application.Current.Dispatcher, HomeAssistant as IEntityEventSource, message => LocalLog.Write(data, message));
        Notifications.ReplaceRules(loaded.Configuration);
        Manager = new(loaded.Configuration, config =>
        {
            var window = new BarWindow(this, config.Id, diagnostics);
            Windows.Add(window);
            window.Closed += (_, _) => Windows.Remove(window);
            return window;
        });
        saveTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        saveTimer.Tick += OnSave;
        Manager.Changed += ScheduleSave;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }
    public void Start()
    {
        Audio.Start();
        HomeAssistant.Start();
        _ = StartHomeAssistantAsync();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir / crear barras…", null, (_, _) => Dispatch(ShowSelector));
        menu.Items.Add("Editar barras…", null, (_, _) => Dispatch(() => ShowEditor(null)));
        menu.Items.Add("Home Assistant…", null, (_, _) => Dispatch(ShowHomeAssistantSetup));
        menu.Items.Add("Avisos de entidades…", null, (_, _) => Dispatch(() => ShowNotificationRules()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Salir completamente", null, (_, _) => Dispatch(Exit));
        tray = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "Desktop Widgets", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Dispatch(ShowSelector);
        loading = true; Manager.Restore(); loading = false;
        if (Manager.OpenCount == 0 && Status != null && !diagnostics) ShowSelector();
        if (Status != null) { tray.BalloonTipTitle = "Desktop Widgets"; tray.BalloonTipText = Status; if (!diagnostics) tray.ShowBalloonTip(6000); }
    }
    public void ShowSelector()
    {
        if (disposed) return;
        if (selector != null) { selector.Activate(); return; }
        selector = new(this); selector.Closed += (_, _) => selector = null; selector.Show();
    }
    public void ShowEditor(Guid? id)
    {
        if (disposed) return;
        if (editor != null) { editor.Select(id); editor.Activate(); return; }
        editor = new(this); editor.Select(id); editor.Closed += (_, _) => editor = null; editor.Show();
    }
    public void ShowHomeAssistantSetup()
    {
        if (disposed) return;
        if (homeAssistantSetup != null) { homeAssistantSetup.Activate(); return; }
        homeAssistantSetup = new(this); homeAssistantSetup.Closed += (_, _) => homeAssistantSetup = null; homeAssistantSetup.Show();
    }
    public void ShowNotificationRules(Window? owner = null, IReadOnlyList<BarConfiguration>? bars = null, Guid? barId = null, IReadOnlyList<string>? ids = null)
    {
        if (disposed) return;
        if (notificationRules != null)
        {
            if (bars == null && barId == null && ids == null) { if (notificationRules.Opacity > 0) notificationRules.Activate(); }
            else notificationRules.Navigate(bars, barId, ids);
            return;
        }
        var window = new NotificationRulesWindow(this, bars, barId, ids);
        if (owner != null) window.Owner = owner;
        if (diagnostics || owner?.Opacity == 0) { window.Opacity = 0; window.ShowActivated = false; window.ShowInTaskbar = false; }
        notificationRules = window; window.Closed += (_, _) => notificationRules = null;
        window.ShowDialog();
    }
    private async Task StartHomeAssistantAsync()
    {
        try
        {
            var settings = Manager.Configuration.HomeAssistant;
            var token = settings.Enabled && !string.IsNullOrWhiteSpace(settings.ServerUrl) ? Credentials.ReadToken(HomeAssistantAddress.Parse(settings.ServerUrl)) : null;
            await HomeAssistant.ConfigureAsync(settings, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            await HomeAssistant.ConfigureAsync(new(), null);
            ShowError("No se pudo leer la conexión de Home Assistant. Revísala desde la bandeja.");
        }
    }
    public async Task<bool> ConfigureHomeAssistantAsync(string address, string newToken, bool enabled)
    {
        try
        {
            var server = string.IsNullOrWhiteSpace(address) && !enabled ? null : HomeAssistantAddress.Parse(address);
            if (server != null && newToken.Length > 0) Credentials.SaveToken(server, newToken);
            var token = server == null ? null : Credentials.ReadToken(server);
            if (enabled && string.IsNullOrWhiteSpace(token)) { ShowError("Introduce un token para este servidor."); return false; }
            var previous = Manager.Configuration.HomeAssistant;
            var settings = new HomeAssistantConnectionSettings { ServerUrl = server?.AbsoluteUri ?? "", Enabled = enabled };
            Manager.Configuration.HomeAssistant = settings;
            if (!SaveNow()) { Manager.Configuration.HomeAssistant = previous; return false; }
            await HomeAssistant.ConfigureAsync(settings, token);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
        { ShowError(ex is ArgumentException ? "Dirección o formato del token no válidos." : "No se pudo proteger o leer el token de Home Assistant."); return false; }
    }
    public void ScheduleSave()
    {
        if (disposed || exiting || loading) return;
        saveTimer.Stop(); saveTimer.Start();
    }
    public bool SaveNotificationSettings(bool enabled, List<NotificationRule> rules)
    {
        var configuration = Manager.Configuration;
        var previous = (configuration.NotificationsEnabled, configuration.NotificationRules);
        configuration.NotificationsEnabled = enabled;
        configuration.NotificationRules = rules;
        if (SaveNow())
        {
            Notifications.ReplaceRules(configuration);
            NotificationSettingsChanged?.Invoke();
            return true;
        }
        (configuration.NotificationsEnabled, configuration.NotificationRules) = previous;
        return false;
    }
    public bool SaveDeviceProfile(HomeDeviceProfile profile)
        => SaveDeviceProfiles([profile]);
    public bool SaveDeviceProfiles(IReadOnlyList<HomeDeviceProfile> profiles)
    {
        var configuration = Manager.Configuration;
        var previous = configuration.HomeDevices;
        var ids = profiles.Select(profile => profile.EntityId).ToHashSet(StringComparer.Ordinal);
        if (previous.Count(item => !ids.Contains(item.EntityId)) + ids.Count > HomeDeviceProfile.MaxProfiles)
        {
            ShowError("Se alcanzó el máximo de dispositivos configurados.");
            return false;
        }
        configuration.HomeDevices = previous.Where(item => !ids.Contains(item.EntityId)).Concat(profiles).ToList();
        if (!SaveNow())
        {
            configuration.HomeDevices = previous;
            return false;
        }
        Notifications.ReplaceRules(configuration);
        Manager.RefreshAll();
        return true;
    }
    private void OnSave(object? sender, EventArgs args) { saveTimer.Stop(); SaveNow(); }
    public bool SaveNow()
    {
        try { store.Save(Manager.Configuration); Status = null; return true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        { LocalLog.Write(data, $"Guardar configuración: {ex.GetType().Name} 0x{ex.HResult:X8}"); ShowError(ex is InvalidOperationException or InvalidDataException ? ex.Message : "No se pudo guardar la configuración. Los cambios permanecen en memoria."); return false; }
    }
    public void ShowError(string message)
    {
        Status = message;
        if (tray != null) { tray.BalloonTipTitle = "Desktop Widgets"; tray.BalloonTipText = message; if (!diagnostics) tray.ShowBalloonTip(6000); }
    }
    private void OnDisplayChanged(object? sender, EventArgs args) => Dispatch(() => { foreach (var window in Windows.ToArray()) window.Reposition(); });
    private static void Dispatch(Action action) { var dispatcher = Application.Current?.Dispatcher; if (dispatcher != null && !dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action); }
    public void Exit() { Dispose(); Application.Current?.Shutdown(); }
    public void Dispose()
    {
        if (disposed) return;
        exiting = true; saveTimer.Stop(); saveTimer.Tick -= OnSave;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        Manager.Changed -= ScheduleSave;
        notificationRules?.Close(); selector?.Close(); editor?.Close(); homeAssistantSetup?.Close(); Manager.Shutdown(); SaveNow();
        if (tray != null) { tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); tray = null; }
        Notifications.Dispose(); HomeAssistant.Dispose(); Audio.Dispose(); disposed = true;
    }
}
