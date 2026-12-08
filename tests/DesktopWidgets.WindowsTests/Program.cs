using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopWidgets.App;
using DesktopWidgets.Audio;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static int failures, count;
    private static string evidence = "";
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--inspect-proxmox") return InspectProxmox(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length == 5 && args[0] == "--cover-child") return RunCoverChild(args);
        if (args.Length == 2 && args[0] == "--lifecycle-child") return RunLifecycleChild(args[1]);
        evidence = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/windows-tests"); Directory.CreateDirectory(evidence);
        Console.WriteLine($"Environment: {Environment.OSVersion}; .NET {Environment.Version}; x64={Environment.Is64BitProcess}");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        DesktopWidgets.App.Program.LoadTheme(app);
        if (args.Contains("--restore-tests"))
        {
            CheckWindowRestoration(); app.Shutdown(); return failures == 0 ? 0 : 1;
        }
        if (args.Contains("--picker-tests"))
        {
            CheckGroupedPicker(); CheckHierarchicalPicker(); app.Shutdown(); return failures == 0 ? 0 : 1;
        }
        if (args.Contains("--alert-tests"))
        {
            CheckContextualAlerts(); app.Shutdown(); return failures == 0 ? 0 : 1;
        }
        if (args.Contains("--proxmox-tests"))
        {
            CheckProxmox(); app.Shutdown(); return failures == 0 ? 0 : 1;
        }
        var data = Path.Combine(evidence, "data-" + Guid.NewGuid().ToString("N"));
        var backend = new TestBackend(); var provider = new AudioProvider(backend);
        using (var host = new AppHost(data, provider, diagnostics: true))
        {
            host.Start(); backend.Emit(42, false); Pump();
            Check("real WPF two expanded peers close reopen deduplicate", () =>
            {
                var audio = host.Manager.Configuration.Bars[0];
                var lights = host.Manager.Create("Luces");
                audio.Expanded = lights.Expanded = true; host.Manager.RefreshAll(); Pump();
                Assert(host.Windows.Count == 2 && host.Windows.All(w => w.IsVisible));
                host.Manager.Close(audio.Id); Pump(); Assert(host.Windows.Count == 1 && host.Windows[0].BarId == lights.Id);
                host.Manager.Open(audio.Id); host.Manager.Open(audio.Id); Pump(); Assert(host.Windows.Count == 2 && backend.StartCount == 1);
            });
            Check("real WPF controls and two bars share observable provider", () =>
            {
                foreach (var config in host.Manager.Configuration.Bars) { config.Compact = [new() { Type = WidgetCatalog.Volume }]; config.Expanded = false; }
                host.Manager.RefreshAll(); backend.Emit(64, false); Pump();
                Assert(host.Windows.All(w => Descendants<TextBlock>(w).Any(t => t.Text == "64%")));
                var audioWindow = host.Windows.First(w => w.BarId == host.Manager.Configuration.Bars[0].Id);
                var button = Descendants<Button>(audioWindow).First(b => System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Volumen de salida:"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Assert(backend.LastMute == true);
                Assert(host.Windows.All(w => Descendants<TextBlock>(w).Any(t => t.Text == "Mute")));
                audioWindow.ToggleExpanded(); Pump();
                Click(audioWindow, "Alternar mute de salida"); Pump(); Assert(backend.LastMute == false);
                var slider = Descendants<Slider>(audioWindow).First(); slider.Value = 37; Pump(); Assert(backend.LastVolume == 37);
                Assert(host.Windows.All(w => Descendants<TextBlock>(w).Any(t => t.Text == "37%")));
            });
            CheckMicrophone(host, backend);
            Check("editor adds removes orders aliases independent views through controls", () =>
            {
                var id = host.Manager.Configuration.Bars[0].Id;
                var editor = new EditorWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false }; editor.Select(id); editor.Show(); Pump();
                var label = Descendants<TextBlock>(editor).First(t => t.Text == "Nombre");
                Assert(label.Foreground is SolidColorBrush labelBrush && labelBrush.Color.R > 200);
                var compactList = Named<ListBox>(editor, "Vista compacta: módulos y orden");
                compactList.SelectedIndex = 0;
                Named<TextBox>(editor, "Vista compacta: alias de módulo").Text = "Volumen escritorio";
                var expanded = Named<ListBox>(editor, "Vista expandida: módulos y orden");
                expanded.SelectedIndex = 0; Click(editor, "Vista expandida: quitar módulo");
                var catalog = Named<ComboBox>(editor, "Vista expandida: catálogo"); catalog.SelectedIndex = 1;
                Click(editor, "Vista expandida: añadir módulo"); Click(editor, "Vista expandida: subir módulo");
                Click(editor, "Guardar configuración de barras"); Pump();
                var saved = new ConfigurationStore(Path.Combine(data, "settings.json")).Load().Configuration.Bars.First(b => b.Id == id);
                Assert(saved.Compact[0].Alias == "Volumen escritorio"); Assert(saved.ExpandedWidgets[0].Type == WidgetCatalog.Device);
                Assert(saved.Compact.Count == 1 && saved.ExpandedWidgets.Count == 2);
                Capture(editor, "editor.png"); editor.Close(); Pump();
            });
            Check("compact horizontal vertical expanded all UI scales rendered", () =>
            {
                var config = host.Manager.Configuration.Bars[0];
                config.Compact = [new() { Type = WidgetCatalog.Volume }, new() { Type = WidgetCatalog.Microphone }]; config.ExpandedWidgets = BarTemplates.Create("Audio").ExpandedWidgets;
                foreach (var scale in Enum.GetValues<UiScale>())
                {
                    config.Scale = scale;
                    foreach (var orientation in Enum.GetValues<BarOrientation>())
                    {
                        config.Orientation = orientation;
                        foreach (var expand in new[] { false, true })
                        {
                            config.Expanded = expand; host.Manager.RefreshAll(); Pump();
                            var w = host.Windows.First(x => x.BarId == config.Id);
                            Assert(w.ActualWidth > 100 && w.ActualHeight >= 40);
                            Capture(w, $"bar-{orientation}-{scale}-{(expand ? "expanded" : "compact")}.png");
                            Console.WriteLine($"LAYOUT {orientation} {scale} expanded={expand}: {w.ActualWidth:F0}x{w.ActualHeight:F0} DIP");
                        }
                    }
                }
            });
            Check("unavailable audio does not show false endpoint mute", () =>
            {
                backend.EmitUnavailable(); Pump();
                Assert(host.Windows.All(w => Descendants<TextBlock>(w).Any(t => t.Text.Contains("No disponible") || t.Text.Contains("Desconocido"))));
                Assert(BarWindow.MicText(new(Availability.Unknown, "Input")) == "Desconocido");
                backend.Emit(42, false); Pump();
            });
            Check("custom views bounded to monitor and scroll in a small synthetic viewport", () =>
            {
                var config = host.Manager.Configuration.Bars[0]; var originalCompact = config.Compact; var originalExpanded = config.ExpandedWidgets;
                config.Orientation = BarOrientation.Horizontal;
                config.Compact = Enumerable.Range(0, 20).Select(_ => new WidgetInstance { Type = WidgetCatalog.Volume }).ToList();
                config.ExpandedWidgets = Enumerable.Range(0, 20).Select(_ => new WidgetInstance { Type = WidgetCatalog.Volume }).ToList();
                var w = host.Windows.First(x => x.BarId == config.Id);
                try
                {
                    foreach (var expanded in new[] { false, true })
                    {
                        config.Expanded = expanded; host.Manager.RefreshAll(); Pump();
                        Assert(w.ActualWidth <= w.MaxWidth + 1 && w.ActualHeight <= w.MaxHeight + 1);
                        // Deterministic narrow viewport independent of the test host resolution.
                        var viewport = Descendants<ScrollViewer>(w).First(); viewport.MaxWidth = 360; viewport.MaxHeight = 200; Pump();
                        Assert(Descendants<ScrollViewer>(w).Any(s => s.ComputedHorizontalScrollBarVisibility == Visibility.Visible || s.ComputedVerticalScrollBarVisibility == Visibility.Visible));
                    }
                }
                finally { config.Compact = originalCompact; config.ExpandedWidgets = originalExpanded; host.Manager.RefreshAll(); Pump(); }
            });
            Check("real WPF offscreen coordinates restored into physical work area", () =>
            {
                var config = host.Manager.Configuration.Bars[0];
                config.X = -99999; config.Y = 99999; config.Monitor = "removed-monitor";
                host.Windows.First(w => w.BarId == config.Id).Reposition(); Pump();
                var areas = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(host.Windows.First(w => w.BarId == config.Id)).Handle;
                Assert(GetWindowRect(hwnd, out var rect));
                Assert(areas.Any(a => rect.Left >= a.Left && rect.Left < a.Right && rect.Top >= a.Top && rect.Top < a.Bottom));
                Assert(config.X == -99999 && config.Y == 99999); // Recovery does not replace the preferred position.
            });
            Check("zero bars keeps actual NotifyIcon and can reopen", () =>
            {
                foreach (var bar in host.Manager.Configuration.Bars.ToArray()) host.Manager.Close(bar.Id); Pump();
                Assert(host.Manager.OpenCount == 0 && host.TrayVisible);
                host.Manager.Open(host.Manager.Configuration.Bars[0].Id); Pump(); Assert(host.Windows.Count == 1);
            });
            Check("window subscriptions released after 200 cycles", () =>
            {
                var id = host.Manager.Configuration.Bars[0].Id;
                host.Manager.Close(id); Pump();
                var weak = Cycle(host, id); Pump(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var process = Process.GetCurrentProcess(); process.Refresh(); var before = process.PrivateMemorySize64; var handles = process.HandleCount;
                var cycleReferences = new List<WeakReference>();
                for (var n = 0; n < 200; n++) cycleReferences.Add(Cycle(host, id));
                Pump(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); process.Refresh();
                Console.WriteLine($"METRIC cycles=200 private_before={before} private_after={process.PrivateMemorySize64} handles_before={handles} handles_after={process.HandleCount} weak_alive={weak.IsAlive} cycle_windows_alive={cycleReferences.Count(w => w.IsAlive)}");
                Assert(!weak.IsAlive && cycleReferences.All(w => !w.IsAlive) && host.Windows.Count == 0 && backend.StartCount == 1);
            });
            Check("idle CPU measured with real WPF windows and shared fake audio", () =>
            {
                foreach (var bar in host.Manager.Configuration.Bars) { bar.Expanded = false; host.Manager.Open(bar.Id); }
                Pump(); GC.Collect(); var p = Process.GetCurrentProcess(); p.Refresh(); var cpu = p.TotalProcessorTime;
                var watch = Stopwatch.StartNew(); Pump(15_000); watch.Stop(); p.Refresh();
                var consumed = (p.TotalProcessorTime - cpu).TotalMilliseconds;
                var metrics = new { environment = Environment.OSVersion.ToString(), mode = "real WPF windows opacity=0, fake audio; test harness", windowCount = host.Windows.Count, elapsedMs = watch.ElapsedMilliseconds, cpuMs = consumed, cpuPercentOneCore = consumed / watch.Elapsed.TotalMilliseconds * 100, workingSet = p.WorkingSet64, privateBytes = p.PrivateMemorySize64, handles = p.HandleCount, threads = p.Threads.Count };
                File.WriteAllText(Path.Combine(evidence, "metrics.json"), JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine("METRIC " + JsonSerializer.Serialize(metrics));
            });
        }
        Check("host dispose removes tray windows backend", () => { Assert(backend.Disposed); Assert(backend.SubscriberCount == 0); });
        Check("restart host restores independent lists and order", () =>
        {
            using var restarted = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true);
            restarted.Start(); Pump();
            Assert(restarted.Manager.Configuration.Bars.Count == 2 && restarted.Windows.Count == 2);
            var bars = restarted.Manager.Configuration.Bars;
            Assert(bars[0].Compact.Count == 2 && bars[1].Compact.Count == 1);
            Assert(bars[0].ExpandedWidgets[0].Type == WidgetCatalog.Volume);
        });
        Check("real Core Audio read-only probe", () =>
        {
            using var backendReal = new CoreAudioBackend(message => Console.WriteLine("AUDIO " + message));
            using var audio = new AudioProvider(backendReal);
            using var ready = new ManualResetEventSlim();
            audio.Changed += () => { if (audio.State.Output.Availability != Availability.Reconnecting) ready.Set(); };
            audio.Start(); Assert(ready.Wait(TimeSpan.FromSeconds(10)));
            var result = audio.State;
            Console.WriteLine($"AUDIO real output={result.Output.Availability} volume={result.Output.Volume} muted={result.Output.Muted}; input={result.Input.Availability} endpointMuted={result.Input.Muted}");
            File.WriteAllText(Path.Combine(evidence, "audio-readonly.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            Assert(result.Output.Availability is Availability.Available or Availability.Unavailable or Availability.Unknown or Availability.Unsupported);
        });
        Check("single instance coordination event actual Windows objects", () =>
        {
            using var one = new SingleInstance(Path.Combine(data, "mutex-test")); using var two = new SingleInstance(Path.Combine(data, "mutex-test"));
            Assert(one.IsFirst && !two.IsFirst); using var notified = new ManualResetEventSlim(); one.OnSignal = () => notified.Set(); two.Signal(); Assert(notified.Wait(3000));
        });
        Check("Windows DPAPI roundtrip ciphertext corruption and server binding", () =>
        {
            var directory = Path.Combine(evidence, "dpapi-" + Guid.NewGuid().ToString("N"));
            var credentials = new DpapiCredentialStore(directory); var server = HomeAssistantAddress.Parse("http://127.0.0.1:8123/");
            const string token = "synthetic-dpapi-fixture-token";
            credentials.SaveToken(server, token); Assert(credentials.HasToken(server)); Assert(credentials.ReadToken(server) == token);
            Assert(credentials.ReadToken(HomeAssistantAddress.Parse("http://127.0.0.1:8124/")) == null);
            var path = Directory.GetFiles(Path.Combine(directory, "secrets"), "*.bin").Single();
            Assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(token));
            credentials.SaveToken(server, token + "2"); Assert(credentials.ReadToken(server) == token + "2" && File.Exists(path + ".bak"));
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            var rejected = false; try { _ = credentials.ReadToken(server); } catch (System.Security.Cryptography.CryptographicException) { rejected = true; } Assert(rejected);
            credentials.DeleteToken(server); Assert(!credentials.HasToken(server));
        });
        var haData = Path.Combine(evidence, "ha-wpf-" + Guid.NewGuid().ToString("N")); var ha = new TestHomeAssistant(); var haAudio = new TestBackend();
        using (var lightHost = new AppHost(haData, new AudioProvider(haAudio), diagnostics: true, homeAssistant: ha))
        {
            lightHost.Start(); haAudio.Emit(42, false); ha.Emit(); Pump();
            var first = lightHost.Manager.Configuration.Bars[0]; var second = lightHost.Manager.Create("Luces");
            WidgetInstance Light(string id) => new() { Type = WidgetCatalog.Light, Settings = new() { ["entity_id"] = id } };
            first.Compact = [new() { Type = WidgetCatalog.Volume }, Light("light.desk"), Light("light.sofa")];
            first.ExpandedWidgets = [Light("light.desk"), Light("light.sofa"), new() { Type = WidgetCatalog.Microphone }];
            var countWidget = new WidgetInstance { Type = WidgetCatalog.LightCount }; HomeAssistantWidgetSettings.SetLightIds(countWidget, ["light.desk", "light.sofa"]);
            second.Compact = [Light("light.desk"), Light("light.sofa"), countWidget]; first.Expanded = second.Expanded = false; lightHost.Manager.RefreshAll(); Pump();
            BarWindow FirstWindow() => lightHost.Windows.First(w => w.BarId == first.Id);
            Button DeskButton(Window w) => Descendants<Button>(w).First(b => (b.ToolTip as string)?.Contains("light.desk") == true);
            Check("WPF HA icon only mixed audio and two bars observe state", () =>
            {
                foreach (var w in lightHost.Windows)
                {
                    var button = DeskButton(w); Assert(Descendants<TextBlock>(button).Single(t => t.Visibility == Visibility.Visible).Text == "\uE781");
                    Assert((button.ToolTip as string)!.Contains("Apagada"));
                }
                ha.Set("light.desk", LightPowerState.On); Pump();
                Assert(lightHost.Windows.All(w => (DeskButton(w).ToolTip as string)!.Contains("Encendida")));
                Assert(Descendants<TextBlock>(lightHost.Windows.First(w => w.BarId == second.Id)).Any(t => t.Text == "2/2"));
                Assert(Descendants<TextBlock>(FirstWindow()).Any(t => t.Text == "42%"));
                Capture(FirstWindow(), "ha-mixed-compact.png"); Capture(lightHost.Windows.First(w => w.BarId == second.Id), "ha-lights-compact.png");
                Assert(ha.StartCount == 1 && lightHost.Windows.First(w => w.BarId == second.Id).ActualWidth < 260);
            });
            Check("WPF HA default click sends nothing and individual opt-in toggles", () =>
            {
                DeskButton(FirstWindow()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); Assert(ha.Actions == 0);
                first.Compact[1].Settings["click_action"] = "toggle"; lightHost.Manager.RefreshAll(); Pump();
                DeskButton(FirstWindow()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); Assert(ha.Actions == 1 && ha.State.Lights["light.desk"].Power == LightPowerState.Off);
                Assert(!HomeAssistantWidgetSettings.CanToggleOnClick(second.Compact[0]));
            });
            Check("WPF HA disconnect leaves audio responsive and marks lights unknown", () =>
            {
                ha.Connection = HomeAssistantConnectionState.Reconnecting; ha.Emit(); haAudio.Emit(61, false); Pump();
                Assert(lightHost.Windows.All(w => (DeskButton(w).ToolTip as string)!.Contains("Desconocido")));
                Assert(Descendants<TextBlock>(FirstWindow()).Any(t => t.Text == "61%"));
                var before = ha.Actions; DeskButton(FirstWindow()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); Assert(ha.Actions == before);
                ha.Connection = HomeAssistantConnectionState.Connected; ha.Emit(); Pump();
            });
            Check("WPF HA expanded brightness explicit Apply confirmed failure and micro info", () =>
            {
                first.Expanded = true; lightHost.Manager.RefreshAll(); Pump(); var w = FirstWindow();
                var slider = Named<Slider>(w, "Intensidad de light.desk"); var before = ha.Actions; slider.Value = 77; Pump(); Assert(ha.Actions == before);
                Click(w, "Aplicar intensidad de light.desk"); Pump(); Assert(ha.Actions == before + 1 && ha.State.Lights["light.desk"].BrightnessPercent == 77);
                ha.FailNext = true; Click(w, "Alternar luz light.desk"); Pump(); Assert(ha.State.Lights["light.desk"].Power == LightPowerState.On);
                Assert(Descendants<TextBlock>(w).Any(t => t.Text.Contains("Error de prueba")));
                Assert(!Descendants<TextBlock>(w).Any(t => t.Text.StartsWith("Solo endpoint")));
                Assert(Named<TextBlock>(w, "Información sobre el estado del micrófono").ToolTip is string tip && tip.Contains("Teams/Discord"));
                Capture(w, "ha-expanded.png");
            });
            CheckNotifications(lightHost, ha, first, second, haData);
            Check("WPF HA searchable catalog selects only explicit light IDs", () =>
            {
                var picker = new EntityPickerWindow(lightHost) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false }; picker.Show(); Pump();
                ExpandPicker(picker);
                Assert(picker.SelectedIds.Count == 0 && Descendants<CheckBox>(picker).Count() == 2);
                Named<TextBox>(picker, "Buscar entidades").Text = "Sofá"; Pump(); Assert(Descendants<CheckBox>(picker).Count() == 1);
                Named<CheckBox>(picker, "light.sofa").IsChecked = true;
                Named<TextBox>(picker, "Buscar entidades").Text = "desk"; Pump(); Assert(Descendants<CheckBox>(picker).Count() == 1);
                Named<CheckBox>(picker, "light.desk").IsChecked = true; Assert(picker.SelectedIds.Count == 2);
                Capture(picker, "ha-catalog.png"); picker.Close(); Pump();
            });
            Check("WPF HA editor adds both independent views aliases presentation order remap remove", () =>
            {
                ha.SetEntity(new("light.remap", DateTimeOffset.UtcNow, true, "off", Details: new("Luz de remapeo", null, null, [])));
                var editor = new EditorWindow(lightHost) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false }; editor.Select(first.Id); editor.Show(); Pump();
                ChooseInPicker(() => Click(editor, "Añadir indicadores de Home Assistant"), p => Named<CheckBox>(p, "light.sofa").IsChecked = true);
                Pump();
                var list = Named<ListBox>(editor, "Vista compacta: módulos y orden"); list.SelectedIndex = list.Items.Count - 1;
                Named<TextBox>(editor, "Vista compacta: alias de módulo").Text = "Salón";
                Named<ComboBox>(editor, "Vista compacta: presentación").SelectedIndex = (int)WidgetPresentation.IconAndValue;
                Named<ComboBox>(editor, "Vista compacta: clic izquierdo de luz").SelectedIndex = 1;
                Click(editor, "Vista compacta: subir módulo");
                ChooseInPicker(() => Click(editor, "Vista compacta: cambiar entidades"), p => Named<CheckBox>(p, "light.remap").IsChecked = true);
                Click(editor, "Guardar configuración de barras"); Pump();
                var saved = lightHost.Manager.Configuration.Bars.First(b => b.Id == first.Id);
                var selected = saved.Compact.Single(w => w.Alias == "Salón"); Assert(selected.Presentation == WidgetPresentation.IconAndValue && HomeAssistantWidgetSettings.GetLightId(selected) == "light.remap" && HomeAssistantWidgetSettings.CanToggleOnClick(selected));
                var expandedSofa = saved.ExpandedWidgets.Single(w => HomeAssistantWidgetSettings.GetLightId(w) == "light.sofa");
                Assert(expandedSofa.Alias == "" && selected.Id != expandedSofa.Id);
                list = Named<ListBox>(editor, "Vista compacta: módulos y orden"); list.SelectedIndex = saved.Compact.FindIndex(w => w.Alias == "Salón"); Click(editor, "Vista compacta: quitar módulo"); Click(editor, "Guardar configuración de barras"); Pump();
                Assert(ha.State.Lights.Count == 2 && lightHost.Manager.Configuration.Bars.First(b => b.Id == first.Id).ExpandedWidgets.Count == 3);
                Capture(editor, "ha-editor.png"); editor.Close(); Pump();
            });
            Check("WPF HA config stores only URL and preserves credential and widget IDs after restart", () =>
            {
                Assert(lightHost.ConfigureHomeAssistantAsync("http://127.0.0.1:8123/", "synthetic-wpf-config-token", true).GetAwaiter().GetResult());
                var json = File.ReadAllText(Path.Combine(haData, "settings.json")); Assert(!json.Contains("synthetic-wpf-config-token") && !json.Contains("access_token"));
                var loaded = new ConfigurationStore(Path.Combine(haData, "settings.json")).Load().Configuration;
                Assert(loaded.Version == AppConfiguration.CurrentVersion && loaded.HomeAssistant.Enabled && loaded.Bars[0].Compact[1].Id == lightHost.Manager.Configuration.Bars[0].Compact[1].Id);
                Assert(new DpapiCredentialStore(haData).ReadToken(HomeAssistantAddress.Parse(loaded.HomeAssistant.ServerUrl)) == "synthetic-wpf-config-token");
            });
            Check("WPF HA connection form uses password field and saves through controls", () =>
            {
                var setup = new HomeAssistantSetupWindow(lightHost) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false }; setup.Show(); Pump();
                Named<TextBox>(setup, "Dirección de Home Assistant").Text = "http://127.0.0.1:8124/";
                Named<PasswordBox>(setup, "Nuevo token de Home Assistant").Password = "synthetic-form-token";
                Click(setup, "Guardar conexión Home Assistant"); Pump();
                Assert(lightHost.Manager.Configuration.HomeAssistant.ServerUrl == "http://127.0.0.1:8124/");
                Assert(Named<PasswordBox>(setup, "Nuevo token de Home Assistant").Password.Length == 0);
                Assert(!File.ReadAllText(Path.Combine(haData, "settings.json")).Contains("synthetic-form-token"));
                Capture(setup, "ha-connection.png"); setup.Close(); Pump();
            });
            CheckDomesticEntities(lightHost, ha, first.Id, second.Id, haData);
        }
        Check("HA UI and host dispose release provider subscriptions", () => Assert(ha.Disposed && ha.SubscriberCount == 0));
        CheckDomesticRestart(haData);
        CheckAppliances();
        CheckGroupedPicker();
        CheckHierarchicalPicker();
        CheckContextualAlerts();
        CheckProxmox();
        CheckWindowRestoration();
        Check("application explicit exit terminates child process with zero bars", () =>
        {
            var childData = Path.Combine(evidence, "child-" + Guid.NewGuid().ToString("N"));
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(Program).Assembly.Location); start.ArgumentList.Add("--lifecycle-child"); start.ArgumentList.Add(childData);
            using var child = Process.Start(start)!;
            if (!child.WaitForExit(10_000)) { child.Kill(); throw new InvalidOperationException("Child failed to exit in 10 seconds"); }
            Console.WriteLine("CHILD " + child.StandardOutput.ReadToEnd() + child.StandardError.ReadToEnd()); Assert(child.ExitCode == 0);
        });
        CheckSoundPlayback(app);
        CheckPriorityPlayback(app);
        Console.WriteLine($"RESULT {count - failures}/{count} passed");
        app.Shutdown(); return failures == 0 ? 0 : 1;
    }
    private static int RunLifecycleChild(string data)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; DesktopWidgets.App.Program.LoadTheme(app);
        new ConfigurationStore(Path.Combine(data, "settings.json")).Save(new AppConfiguration());
        using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        app.Startup += (_, _) => { host.Start(); timer.Start(); };
        timer.Tick += (_, _) => { timer.Stop(); if (!host.TrayVisible || host.Manager.OpenCount != 0) Environment.Exit(3); host.Exit(); };
        var result = app.Run(); Console.WriteLine("Explicit Exit returned from Application.Run; tray removed."); return result;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Cycle(AppHost host, Guid id)
    {
        var window = host.Manager.Open(id); Pump(1); var weak = new WeakReference(window); host.Manager.Close(id); return weak;
    }
    private static void Check(string name, Action test)
    {
        count++; try { test(); Console.WriteLine("PASS " + name); } catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex); }
    }
    private static void Assert(bool condition) { if (!condition) throw new InvalidOperationException("Assertion failed"); }
    private static void Pump(int ms = 50)
    {
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static T Named<T>(Window window, string name) where T : DependencyObject
    {
        if (window is EntityPickerWindow picker && (typeof(T) == typeof(CheckBox) || typeof(T) == typeof(Expander)))
        {
            var list = Descendants<ListBox>(picker).Single();
            var row = list.Items.OfType<EntityTreeRow>().FirstOrDefault(r => typeof(T) == typeof(CheckBox) ? r.Node.Entity?.Id == name : r.Node.Label == name);
            if (row == null && typeof(T) == typeof(CheckBox))
            {
                Named<TextBox>(picker, "Buscar entidades").Text = name; Pump();
                row = list.Items.OfType<EntityTreeRow>().FirstOrDefault(r => r.Node.Entity?.Id == name);
            }
            if (row != null) { list.ScrollIntoView(row); Pump(); }
        }
        return Descendants<T>(window).First(e => System.Windows.Automation.AutomationProperties.GetName(e) == name);
    }
    private static void ExpandPicker(EntityPickerWindow picker, string? prefix = null)
    {
        var list = Descendants<ListBox>(picker).Single();
        for (var depth = 0; depth < 5; depth++)
        {
            var groups = list.Items.OfType<EntityTreeRow>().Where(row => !row.Node.IsEntity && !row.Expanded && (prefix == null || row.Node.Key.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
            if (groups.Length == 0) break;
            foreach (var group in groups) group.Expanded = true;
        }
        Pump();
    }
    private static void Click(Window window, string name) => Named<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void ChooseInPicker(Action open, Action<EntityPickerWindow> select)
    {
        Exception? error = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            var picker = Application.Current.Windows.OfType<EntityPickerWindow>().Single();
            try
            {
                ExpandPicker(picker); select(picker); Click(picker, "Usar entidades seleccionadas");
            }
            catch (Exception ex) { error = ex; }
            finally { if (picker.IsVisible) picker.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        open(); if (error != null) throw new InvalidOperationException("Picker test failed", error);
    }
    private static void Capture(Window window, string filename)
    {
        var element = (FrameworkElement)window.Content; element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, element.ActualWidth, element.ActualHeight);
            context.DrawRectangle(window.Background, null, bounds);
            context.DrawRectangle(new VisualBrush(element), null, bounds);
        }
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(evidence, filename)); encoder.Save(stream);
    }
}
internal sealed class TestBackend : IAudioBackend
{
    public event Action<AudioState>? Changed;
    public int StartCount, LastVolume = -1;
    public bool? LastMute;
    public bool Disposed;
    private int volume = 42; private bool muted, inputMuted;
    public int InputToggles;
    public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;
    public void Start() => StartCount++;
    public void Emit(int value, bool mute, bool inputControl = true)
    {
        volume = value;
        muted = mute;
        Changed?.Invoke(new(new(Availability.Available, "Altavoces de prueba · nombre largo", value, mute),
            new(Availability.Available, "Micrófono de prueba", 100, inputMuted, MuteControlSupported: inputControl)));
    }
    public void EmitUnavailable() => Changed?.Invoke(new(EndpointState.Missing, new(Availability.Unknown, "Input")));
    public void SetOutputVolume(int value) { LastVolume = value; Emit(value, muted); }
    public void SetOutputMute(bool mute) { LastMute = mute; Emit(volume, mute); }
    public void ToggleInputMute() { InputToggles++; inputMuted = !inputMuted; Emit(volume, muted); }
    public void Dispose() { Disposed = true; Changed = null; }
}

internal sealed class TestHomeAssistant : IHomeAssistantProvider, IEntityEventSource
{
    private readonly Dictionary<string, HomeAssistantLight> lights = new()
    {
        ["light.desk"] = new("light.desk", "Escritorio", LightPowerState.Off, 40, true, DateTimeOffset.UtcNow),
        ["light.sofa"] = new("light.sofa", "Sofá", LightPowerState.On, null, false, DateTimeOffset.UtcNow)
    };
    private readonly Dictionary<string, LightOperation> operations = new();
    private readonly Dictionary<string, EntityObservation> entities = new();
    public event Action? Changed;
    public event Action<EntityFeed>? EntityFeedChanged;
    public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;
    public string Id => "homeassistant";
    public HomeAssistantConnectionState Connection = HomeAssistantConnectionState.Connected;
    public HomeAssistantViewState State { get; private set; } = HomeAssistantViewState.Empty;
    public int Actions, StartCount;
    public bool FailNext, Disposed;
    public void Start() => StartCount++;
    public System.Threading.Tasks.Task ConfigureAsync(HomeAssistantConnectionSettings settings, string? token, CancellationToken cancellationToken = default) => System.Threading.Tasks.Task.CompletedTask;
    public void Emit()
    {
        State = new(Connection, new Dictionary<string, HomeAssistantLight>(lights), new Dictionary<string, LightOperation>(operations))
        { Entities = new Dictionary<string, EntityObservation>(entities), Registry = Registry };
        Changed?.Invoke();
    }
    public void Set(string id, LightPowerState power)
    {
        var light = lights[id] = lights[id] with { Power = power, UpdatedAt = DateTimeOffset.UtcNow };
        Emit();
        EntityFeedChanged?.Invoke(new EntityUpdate(Observe(light)));
    }
    public void SetEntity(EntityObservation observation)
    {
        entities[observation.EntityId] = observation;
        Emit();
        EntityFeedChanged?.Invoke(new EntityUpdate(observation));
    }
    public EntityRegistryCatalog Registry { get; set; } = EntityRegistryCatalog.Empty;
    public void Baseline() => EntityFeedChanged?.Invoke(new EntityBaseline(lights.Values.Select(Observe).Concat(entities.Values).ToArray()));
    public void DisconnectFeed() => EntityFeedChanged?.Invoke(new EntityFeedDisconnected());
    private static EntityObservation Observe(HomeAssistantLight light) =>
        new(light.EntityId, light.UpdatedAt, light.Power is LightPowerState.On or LightPowerState.Off, light.Power.ToString().ToLowerInvariant());
    public System.Threading.Tasks.Task<LightActionResult> ToggleAsync(string entityId, CancellationToken cancellationToken = default) => SetPowerAsync(entityId, lights[entityId].Power != LightPowerState.On, cancellationToken);
    public System.Threading.Tasks.Task<LightActionResult> SetPowerAsync(string entityId, bool on, CancellationToken cancellationToken = default)
    {
        Actions++;
        if (FailNext) { FailNext = false; operations[entityId] = new(false, "Error de prueba"); Emit(); return System.Threading.Tasks.Task.FromResult(new LightActionResult(false, "Error de prueba")); }
        operations.Remove(entityId); Set(entityId, on ? LightPowerState.On : LightPowerState.Off); return System.Threading.Tasks.Task.FromResult(new LightActionResult(true));
    }
    public System.Threading.Tasks.Task<LightActionResult> SetBrightnessAsync(string entityId, int percent, CancellationToken cancellationToken = default)
    {
        lights[entityId] = lights[entityId] with { BrightnessPercent = percent };
        return SetPowerAsync(entityId, percent > 0, cancellationToken);
    }
    public void Dispose() { Disposed = true; Changed = null; }
}
