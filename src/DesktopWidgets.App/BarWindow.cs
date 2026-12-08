using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopWidgets.App;

public sealed partial class BarWindow : Window, IBarWindow
{
    private readonly AppHost host;
    private readonly List<Action<AudioState>> updates = [];
    private readonly List<Action<HomeAssistantViewState>> homeAssistantUpdates = [];
    private readonly List<Action> notificationUpdates = [];
    private readonly DispatcherTimer highlight, topmostRetry, coverWatch;
    private int topmostAttempt, coveredStreak, coverPause;
    private int queued;
    private bool closing, placing, dragging, repositionQueued;
    private HwndSource? source;
    private Border frame = null!;
    public Guid BarId { get; }
    private BarConfiguration Config => host.Manager.Configuration.Bars.First(x => x.Id == BarId);
    event Action<Guid>? IBarWindow.Closed { add => barClosed += value; remove => barClosed -= value; }
    private event Action<Guid>? barClosed;
    public BarWindow(AppHost host, Guid id, bool diagnostics = false)
    {
        this.host = host; BarId = id;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight; ShowInTaskbar = false; ShowActivated = false;
        if (diagnostics) Opacity = 0;
        highlight = new() { Interval = TimeSpan.FromMilliseconds(800) };
        highlight.Tick += StopHighlight;
        topmostRetry = new(DispatcherPriority.Background);
        topmostRetry.Tick += RetryTopmost;
        coverWatch = new(DispatcherPriority.Background);
        coverWatch.Tick += RaiseIfCovered;
        host.Audio.Changed += OnAudio;
        host.HomeAssistant.Changed += OnAudio;
        host.Notifications.BlinkChanged += UpdateNotificationHighlights;
        SourceInitialized += (_, _) =>
        {
            NativePlacement.Round(this);
            source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(WindowMessage);
            placing = true;
            try { NativePlacement.Prepare(this, Config); }
            finally { placing = false; }
        };
        Loaded += (_, _) =>
        {
            Reposition(); ScheduleTopmostRetry();
            if (host.CoverCheck > TimeSpan.Zero) { coverWatch.Interval = host.CoverCheck; coverWatch.Start(); }
        };
        ContentRendered += (_, _) => Reposition();
        SizeChanged += (_, _) => QueueReposition();
        Closed += (_, _) =>
        {
            closing = true; highlight.Stop(); highlight.Tick -= StopHighlight;
            topmostRetry.Stop(); topmostRetry.Tick -= RetryTopmost;
            coverWatch.Stop(); coverWatch.Tick -= RaiseIfCovered;
            host.Audio.Changed -= OnAudio; updates.Clear();
            host.HomeAssistant.Changed -= OnAudio; homeAssistantUpdates.Clear();
            host.Notifications.BlinkChanged -= UpdateNotificationHighlights; notificationUpdates.Clear();
            source?.RemoveHook(WindowMessage); source = null;
            barClosed?.Invoke(BarId); barClosed = null;
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Config.Expanded) { ToggleExpanded(); e.Handled = true; } };
        Refresh();
    }
    private nint WindowMessage(nint hwnd, int message, nint wp, nint lp, ref bool handled)
    {
        if (message is 0x02E0 or 0x007E || (message == 0x001A && wp == 0x002F)) QueueReposition();
        return 0;
    }
    // At Windows sign-in a bar can end up not on top although the setting is saved.
    private void ScheduleTopmostRetry()
    {
        if (closing || topmostAttempt >= host.TopmostRetries.Count) return;
        topmostRetry.Interval = host.TopmostRetries[topmostAttempt];
        topmostRetry.Start();
    }
    private void RetryTopmost(object? sender, EventArgs args)
    {
        topmostRetry.Stop(); topmostAttempt++;
        // Mouse capture means an open menu or a drag: do not raise the bar over it.
        if (!closing && !dragging && Mouse.Captured == null && Config.AlwaysOnTop)
        {
            var kept = NativePlacement.IsTopmost(this);
            host.Log($"Siempre visible: barra {BarId} intento {topmostAttempt}/{host.TopmostRetries.Count}: estado {(kept ? "conservado" : "perdido")}");
            try { NativePlacement.SetTopmost(this, true); }
            catch (System.ComponentModel.Win32Exception ex) { host.Log($"Siempre visible: error Win32 {ex.NativeErrorCode}"); }
        }
        ScheduleTopmostRetry();
    }
    public string? CoveredBy() => NativePlacement.CoveringProcess(this);
    // Another topmost window (a full-screen player, for instance) can be raised over the bar at any time.
    private void RaiseIfCovered(object? sender, EventArgs args)
    {
        if (closing || dragging || Mouse.Captured != null || !IsVisible || !Config.AlwaysOnTop) return;
        if (coverPause > 0) { coverPause--; return; }
        var cover = CoveredBy();
        if (cover == null && NativePlacement.IsTopmost(this)) { coveredStreak = 0; return; }
        if (coveredStreak++ == 0)
            host.Log($"Siempre visible: barra {BarId} {(cover == null ? "estado perdido" : "tapada por " + cover)}: se vuelve a subir");
        try { NativePlacement.SetTopmost(this, true); }
        catch (System.ComponentModel.Win32Exception ex) { host.Log($"Siempre visible: error Win32 {ex.NativeErrorCode}"); }
        // A window that keeps climbing back would flicker against the bar: back off for 150 checks (30 s).
        if (coveredStreak >= 5) { coveredStreak = 0; coverPause = 150; host.Log($"Siempre visible: barra {BarId} pausa por competencia continua"); }
    }
    private void QueueReposition()
    {
        if (closing || placing || repositionQueued) return;
        repositionQueued = true;
        Dispatcher.BeginInvoke(() => { repositionQueued = false; Reposition(); }, DispatcherPriority.Loaded);
    }
    public void Reposition()
    {
        if (!IsLoaded || closing || placing || dragging) return;
        placing = true;
        try
        {
            NativePlacement.Apply(this, Config);
            if (Config.X == null || Config.Y == null) { NativePlacement.Capture(this, Config); host.ScheduleSave(); }
        }
        finally { placing = false; }
    }
    public void FocusBar()
    {
        if (!IsVisible) Show();
        // Explicit request from selector may focus; normal updates/restore never activate.
        if (Opacity > 0) Activate();
        frame.BorderBrush = new SolidColorBrush(Color.FromRgb(137, 198, 255)); highlight.Stop(); highlight.Start();
    }
    private void StopHighlight(object? sender, EventArgs e) { highlight.Stop(); frame.BorderBrush = new SolidColorBrush(Color.FromRgb(75, 84, 101)); }
    public void ToggleExpanded() { Config.Expanded = !Config.Expanded; Refresh(); host.ScheduleSave(); }
    public void Refresh()
    {
        if (closing) return;
        var config = Config;
        Title = config.Name + " — Desktop Widgets"; NativePlacement.SetTopmost(this, config.AlwaysOnTop);
        AutomationProperties.SetName(this, Title);
        updates.Clear(); homeAssistantUpdates.Clear(); notificationUpdates.Clear();
        var vertical = config.Orientation == BarOrientation.Vertical;
        var hasAudio = config.Compact.Any(w => !WidgetCatalog.IsHomeAssistant(w.Type));
        var stack = new StackPanel { MinWidth = config.Expanded ? 292 : vertical ? (hasAudio ? 112 : 84) : (hasAudio ? 260 : 0) };
        var header = new DockPanel { LastChildFill = true, Height = 30 };
        var grip = Button("⠿", "Arrastrar barra", () => { });
        grip.Background = Brushes.Transparent; grip.BorderBrush = Brushes.Transparent;
        grip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                dragging = true;
                try { DragMove(); } catch (InvalidOperationException) { return; }
                finally { dragging = false; }
                NativePlacement.Capture(this, Config); host.ScheduleSave(); e.Handled = true;
                QueueReposition();
            }
        };
        DockPanel.SetDock(grip, Dock.Left); header.Children.Add(grip);
        var menu = Button("⋯", "Barras y opciones", () => OpenMenu()); DockPanel.SetDock(menu, Dock.Right); header.Children.Add(menu);
        var expand = Button(config.Expanded ? "▴" : "▾", config.Expanded ? "Contraer barra" : "Expandir barra", ToggleExpanded);
        DockPanel.SetDock(expand, Dock.Right); header.Children.Add(expand);
        if (config.Expanded)
        {
            header.Children.Add(new TextBlock { Text = config.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 195, ToolTip = config.Name, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(header);
            var widgets = new StackPanel { Margin = new Thickness(3, 8, 3, 3) };
            foreach (var widget in config.ExpandedWidgets) widgets.Children.Add(ExpandedWidget(widget));
            if (config.ExpandedWidgets.Count == 0) widgets.Children.Add(Empty());
            // Scroll rather than make controls inaccessible on a small work area.
            stack.Children.Add(new ScrollViewer { Content = widgets, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(90, SystemParameters.WorkArea.Height - 110) });
        }
        else
        {
            var widgets = new StackPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal };
            foreach (var widget in config.Compact) widgets.Children.Add(CompactWidget(widget));
            if (config.Compact.Count == 0) widgets.Children.Add(Empty());
            if (vertical) { stack.Children.Add(header); stack.Children.Add(widgets); }
            else { header.Children.Add(widgets); stack.Children.Add(header); }
        }
        var factor = config.Scale switch { UiScale.Normal => 1.15, UiScale.Large => 1.3, _ => 1 };
        stack.LayoutTransform = new ScaleTransform(factor, factor);
        var scroll = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false, Focusable = false };
        frame = new Border { Child = scroll, Padding = new Thickness(5), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromRgb(75, 84, 101)), Background = new SolidColorBrush(Color.FromRgb(32, 35, 43)) };
        frame.ContextMenu = BuildMenu();
        Content = frame;
        foreach (var update in updates) update(host.Audio.State);
        foreach (var update in homeAssistantUpdates) update(host.HomeAssistant.State);
        UpdateNotificationHighlights();
        QueueReposition();
    }
    private FrameworkElement Empty() => Button("Sin módulos · editar", "Editar contenidos de esta barra", () => host.ShowEditor(BarId));
    private FrameworkElement CompactWidget(WidgetInstance widget)
    {
        if (WidgetCatalog.IsHomeAssistant(widget.Type)) return CompactHomeAssistant(widget);
        var definition = WidgetCatalog.Find(widget.Type);
        var text = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = widget.Type == WidgetCatalog.Device ? 132 : 104 };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = Glyph(widget.Type), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 5, 0), FontSize = 14 };
        var presentation = WidgetCatalog.ResolvePresentation(widget);
        icon.Visibility = presentation == WidgetPresentation.ValueOnly ? Visibility.Collapsed : Visibility.Visible;
        text.Visibility = presentation == WidgetPresentation.IconOnly ? Visibility.Collapsed : Visibility.Visible;
        if (presentation == WidgetPresentation.IconOnly) icon.Margin = new Thickness(0);
        panel.Children.Add(icon);
        panel.Children.Add(text);
        var action = widget.Type switch
        {
            WidgetCatalog.Volume => (Action)host.Audio.ToggleMute,
            WidgetCatalog.Microphone => host.Audio.ToggleMicrophoneMute,
            _ => ToggleExpanded
        };
        var button = Button(panel, definition?.Name ?? "Módulo no disponible", action);
        if (widget.Type == WidgetCatalog.Microphone) ToolTipService.SetShowOnDisabled(button, true);
        button.Margin = new Thickness(1, 0, 1, 0); button.Padding = new Thickness(5, 3, 5, 3); button.BorderBrush = Brushes.Transparent; button.Background = Brushes.Transparent;
        if (widget.Type == WidgetCatalog.Volume) button.PreviewMouseWheel += (_, e) =>
        { if (host.Audio.State.Output.Volume is { } volume) host.Audio.SetVolume(volume + Math.Sign(e.Delta) * 2); e.Handled = true; };
        updates.Add(state =>
        {
            var endpoint = widget.Type == WidgetCatalog.Microphone ? state.Input : state.Output;
            var value = widget.Type switch
            {
                WidgetCatalog.Volume => OutputText(endpoint), WidgetCatalog.Device => endpoint.Availability == Availability.Available ? endpoint.Name : StatusText(endpoint.Availability),
                WidgetCatalog.Microphone => MicText(endpoint), _ => "No compatible"
            };
            text.Text = string.IsNullOrEmpty(widget.Alias) ? value : widget.Alias + " · " + value;
            button.ToolTip = Tooltip(widget, endpoint);
            AutomationProperties.SetName(button, (definition?.Name ?? widget.Type) + ": " + text.Text);
            button.IsEnabled = widget.Type switch
            {
                WidgetCatalog.Volume => endpoint.Availability == Availability.Available,
                WidgetCatalog.Microphone => endpoint.CanToggleMute,
                _ => true
            };
            icon.Foreground = endpoint.Availability != Availability.Available ? Brushes.DarkGray : endpoint.Muted == true ? Brushes.Orange : Brushes.White;
        });
        return button;
    }
    private FrameworkElement ExpandedWidget(WidgetInstance widget)
    {
        if (WidgetCatalog.IsHomeAssistant(widget.Type)) return ExpandedHomeAssistant(widget);
        var card = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Width = 286 };
        var heading = new DockPanel();
        var stateText = new TextBlock { FontSize = 13, Margin = new Thickness(6, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(158, 205, 255)) };
        Button? microphone = null;
        if (widget.Type == WidgetCatalog.Microphone)
        {
            microphone = Button(stateText, "Estado del micrófono", host.Audio.ToggleMicrophoneMute);
            microphone.Background = microphone.BorderBrush = Brushes.Transparent;
            microphone.Padding = new Thickness(4, 0, 4, 0);
            microphone.MinHeight = 0;
            ToolTipService.SetShowOnDisabled(microphone, true);
        }
        FrameworkElement status = microphone is null ? stateText : microphone;
        DockPanel.SetDock(status, Dock.Right); heading.Children.Add(status);
        var name = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 };
        heading.Children.Add(name); card.Children.Add(heading);
        if (widget.Type == WidgetCatalog.Volume)
        {
            var controls = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var mute = Button("Silenciar", "Alternar mute de salida", host.Audio.ToggleMute);
            DockPanel.SetDock(mute, Dock.Right); controls.Children.Add(mute);
            var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 2, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(slider, "Volumen maestro de salida");
            var updating = false;
            slider.ValueChanged += (_, _) => { if (!updating) host.Audio.SetVolume((int)slider.Value); };
            controls.Children.Add(slider); card.Children.Add(controls);
            updates.Add(state =>
            {
                var endpoint = state.Output;
                name.Text = string.IsNullOrEmpty(widget.Alias) ? endpoint.Name : widget.Alias; name.ToolTip = Tooltip(widget, endpoint);
                stateText.Text = OutputText(endpoint);
                updating = true; slider.Value = endpoint.Volume ?? 0; updating = false;
                slider.IsEnabled = mute.IsEnabled = endpoint.Availability == Availability.Available;
                mute.Content = endpoint.Muted == true ? "Restaurar" : "Silenciar";
            });
        }
        else
        {
            updates.Add(state =>
            {
                var endpoint = widget.Type == WidgetCatalog.Microphone ? state.Input : state.Output;
                name.Text = string.IsNullOrEmpty(widget.Alias) ? endpoint.Name : widget.Alias;
                name.ToolTip = Tooltip(widget, endpoint);
                stateText.Text = widget.Type switch { WidgetCatalog.Microphone => MicText(endpoint), WidgetCatalog.Device => StatusText(endpoint.Availability), _ => "No compatible" };
                if (microphone != null)
                {
                    microphone.IsEnabled = endpoint.CanToggleMute;
                    microphone.ToolTip = name.ToolTip;
                    AutomationProperties.SetName(microphone, "Micrófono (endpoint): " + stateText.Text);
                }
            });
            if (widget.Type == WidgetCatalog.Microphone)
            {
                var info = new TextBlock { Text = "ⓘ", FontSize = 12, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Focusable = true, ToolTip = MicrophoneScope };
                AutomationProperties.SetName(info, "Información sobre el estado del micrófono"); card.Children.Add(info);
            }
        }
        return card;
    }
    private void OnAudio()
    {
        if (closing || Interlocked.Exchange(ref queued, 1) != 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref queued, 0);
            if (!closing)
            {
                foreach (var update in updates) update(host.Audio.State);
                foreach (var update in homeAssistantUpdates) update(host.HomeAssistant.State);
            }
        }, DispatcherPriority.Background);
    }
    private void OpenMenu() { var menu = BuildMenu(); menu.PlacementTarget = frame; menu.IsOpen = true; }
    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        Add(menu, "Abrir / crear barras…", host.ShowSelector);
        Add(menu, "Editar esta barra…", () => host.ShowEditor(BarId));
        Add(menu, "Home Assistant…", host.ShowHomeAssistantSetup);
        Add(menu, "Avisos de esta barra…", () => host.ShowNotificationRules(this, barId: BarId));
        Add(menu, Config.Expanded ? "Contraer" : "Expandir", ToggleExpanded);
        Add(menu, Config.Orientation == BarOrientation.Horizontal ? "Orientación vertical" : "Orientación horizontal", () => { Config.Orientation = Config.Orientation == BarOrientation.Horizontal ? BarOrientation.Vertical : BarOrientation.Horizontal; Refresh(); host.ScheduleSave(); });
        var pin = new MenuItem { Header = "Siempre visible", IsCheckable = true, IsChecked = Config.AlwaysOnTop };
        pin.Click += (_, _) => { Config.AlwaysOnTop = pin.IsChecked; NativePlacement.SetTopmost(this, pin.IsChecked); host.ScheduleSave(); }; menu.Items.Add(pin);
        menu.Items.Add(new Separator()); Add(menu, "Cerrar solo esta barra", Close);
        return menu;
    }
    private static void Add(ContextMenu menu, string label, Action action) { var item = new MenuItem { Header = label }; item.Click += (_, _) => action(); menu.Items.Add(item); }
    public static Button Button(object content, string accessibleName, Action click)
    {
        var button = new Button { Content = content, ToolTip = accessibleName };
        AutomationProperties.SetName(button, accessibleName); button.Click += (_, _) => click(); return button;
    }
    private static string Glyph(string type) => type switch { WidgetCatalog.Volume => "\uE767", WidgetCatalog.Microphone => "\uE720", _ => "\uE7F4" };
    public static string StatusText(Availability availability) => availability switch { Availability.Available => "Disponible", Availability.Unavailable => "No disponible", Availability.Unsupported => "No compatible", Availability.Reconnecting => "Reconectando…", _ => "Desconocido" };
    public static string OutputText(EndpointState state) => state.Availability != Availability.Available ? StatusText(state.Availability) : state.Muted == true ? "Mute" : state.Volume is { } v ? v + "%" : "Desconocido";
    public static string MicText(EndpointState state)
    {
        if (state.Availability != Availability.Available) return StatusText(state.Availability);
        var status = state.Muted switch { true => "Silenciado", false => "Abierto", null => "Desconocido" };
        return !state.MuteControlSupported ? status + " · Solo lectura" : state.Error != null ? status + " · Error" : status;
    }
    private const string MicrophoneScope = "Mute del dispositivo de entrada de Windows. El mute interno de Teams/Discord, el uso activo y el mute físico no expuesto son desconocidos.";
    private static string Tooltip(WidgetInstance widget, EndpointState state) => (string.IsNullOrEmpty(widget.Alias) ? "" : widget.Alias + "\n") + state.Name + "\n" + (widget.Type == WidgetCatalog.Microphone ? MicText(state) + "\n" + MicrophoneScope : OutputText(state)) + (state.Error == null ? "" : "\n" + state.Error);
}
