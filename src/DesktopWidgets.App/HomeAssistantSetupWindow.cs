using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class HomeAssistantSetupWindow : Window
{
    private readonly AppHost host;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    public HomeAssistantSetupWindow(AppHost host)
    {
        this.host = host;
        Title = "Home Assistant · Conexión"; Width = 480; Height = 410; MinWidth = 400; MinHeight = 340;
        Style = (Style)Application.Current.FindResource(typeof(Window)); WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(18), Background = (Brush)Application.Current.FindResource("Surface") };
        var enabled = new CheckBox { Content = "Conectar con Home Assistant", IsChecked = host.Manager.Configuration.HomeAssistant.Enabled };
        root.Children.Add(enabled);
        root.Children.Add(new TextBlock { Text = "Dirección del servidor", Margin = new Thickness(0, 10, 0, 2) });
        var address = new TextBox { Text = host.Manager.Configuration.HomeAssistant.ServerUrl, MaxLength = 2048 };
        AutomationProperties.SetName(address, "Dirección de Home Assistant"); root.Children.Add(address);
        root.Children.Add(new TextBlock { Text = "Token de larga duración", Margin = new Thickness(0, 10, 0, 2) });
        var password = new PasswordBox { MaxLength = 8192, Padding = new Thickness(5) };
        AutomationProperties.SetName(password, "Nuevo token de Home Assistant"); root.Children.Add(password);
        var saved = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        void UpdateSaved()
        {
            try { saved.Text = host.Credentials.HasToken(HomeAssistantAddress.Parse(address.Text)) ? "Hay un token protegido para este servidor. Vacío conserva ese token." : "Introduce un token para este servidor. Se protege con tu usuario de Windows."; }
            catch (ArgumentException) { saved.Text = "Usa una dirección http:// o https:// sin credenciales ni parámetros."; }
        }
        address.TextChanged += (_, _) => UpdateSaved(); UpdateSaved(); root.Children.Add(saved);
        root.Children.Add(new TextBlock { Text = "Obtén el token en tu perfil de Home Assistant → Seguridad → Tokens de acceso de larga duración. No lo compartas en el chat. Con HTTP viaja sin cifrar por tu red; usa HTTPS si lo necesitas.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 10, 0, 10) });
        var save = BarWindow.Button("Guardar y conectar", "Guardar conexión Home Assistant", () => { });
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                var success = await host.ConfigureHomeAssistantAsync(address.Text, password.Password, enabled.IsChecked == true);
                password.Clear(); UpdateSaved(); status.Text = success ? "Configuración guardada. " + ConnectionStatus() : host.Status;
            }
            finally { save.IsEnabled = true; }
        };
        root.Children.Add(save);
        root.Children.Add(BarWindow.Button("Avisos de entidades…", "Configurar avisos generales", () => host.ShowNotificationRules(this)));
        root.Children.Add(status);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        host.HomeAssistant.Changed += OnChanged;
        Closed += (_, _) => host.HomeAssistant.Changed -= OnChanged;
        status.Text = ConnectionStatus();
    }
    private string ConnectionStatus() => HomeAssistantPresentation.ConnectionText(host.HomeAssistant.State.Connection) + (host.HomeAssistant.State.Error is { } error ? " · " + error : "");
    private void OnChanged() { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => { if (IsLoaded) status.Text = ConnectionStatus(); }); }
}
