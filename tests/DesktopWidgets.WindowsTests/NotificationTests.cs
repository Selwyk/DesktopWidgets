using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private static void CheckMicrophone(AppHost host, TestBackend backend)
    {
        Check("microphone label is hit-testable and toggles only input in both views", () =>
        {
            var bar = host.Manager.Configuration.Bars[0];
            var previous = (bar.Compact, bar.ExpandedWidgets, bar.Expanded);
            var template = BarTemplates.Create("Audio");
            var window = host.Windows.First(w => w.BarId == bar.Id);
            bar.Compact = template.Compact;
            bar.ExpandedWidgets = template.ExpandedWidgets;
            bar.Expanded = false;
            host.Manager.RefreshAll(); Pump();
            try
            {
                var before = backend.InputToggles;
                var lastOutput = backend.LastMute;
                var label = Descendants<TextBlock>(window).Single(t => t.Text == "Abierto");
                var point = label.TranslatePoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2), window);
                var hit = window.InputHitTest(point) as DependencyObject;
                while (hit != null && hit is not Button) hit = VisualTreeHelper.GetParent(hit);
                Assert(ReferenceEquals(hit, Named<Button>(window, "Micrófono (endpoint): Abierto")));
                Click(window, "Micrófono (endpoint): Abierto"); Pump();
                Assert(!bar.Expanded && backend.InputToggles == before + 1 && host.Audio.State.Input.Muted == true);
                Click(window, "Micrófono (endpoint): Silenciado"); Pump();
                Assert(!bar.Expanded && host.Audio.State.Input.Muted == false && backend.LastMute == lastOutput);

                Click(window, "Expandir barra"); Pump();
                Assert(bar.Expanded && backend.InputToggles == before + 2);
                Click(window, "Micrófono (endpoint): Abierto"); Pump();
                Assert(bar.Expanded && backend.InputToggles == before + 3 && host.Audio.State.Input.Muted == true);
                Click(window, "Micrófono (endpoint): Silenciado"); Pump();
                backend.Emit(37, false, inputControl: false); Pump();
                Assert(!Named<Button>(window, "Micrófono (endpoint): Abierto · Solo lectura").IsEnabled);
                Click(window, "Contraer barra"); Pump();
                Assert(!bar.Expanded && backend.InputToggles == before + 4);
            }
            finally
            {
                backend.Emit(37, false);
                (bar.Compact, bar.ExpandedWidgets, bar.Expanded) = previous;
                host.Manager.RefreshAll(); Pump();
            }
        });
    }

    private static void CheckNotifications(AppHost host, TestHomeAssistant ha, BarConfiguration first, BarConfiguration second, string data)
    {
        Check("one light notice blinks synchronized compact and expanded indicators and expires", () =>
        {
            first.Expanded = true;
            second.Expanded = false;
            host.Manager.RefreshAll();
            var rule = new NotificationRule { EntityId = "light.desk", Blink = new(1000, 500, "#12ABEF"), CooldownSeconds = 5 };
            Assert(host.SaveNotificationSettings(true, [rule]));
            Border Overlay(Window w) => Descendants<Border>(w).Single(b => AutomationProperties.GetAutomationId(b) == "notification-light.desk");
            ha.Baseline(); Pump();
            Assert(host.Windows.All(w => Overlay(w).Background == null));
            ha.Set("light.desk", LightPowerState.Off); Pump();
            Assert(host.Windows.All(w => Overlay(w).Background is SolidColorBrush brush && brush.Color == Color.FromRgb(0x12, 0xAB, 0xEF)));
            Assert(ha.State.Lights["light.desk"].Power == LightPowerState.Off);
            Assert(host.Windows.All(w => !Overlay(w).IsHitTestVisible));
            PumpUntil(() => host.Windows.All(w => Overlay(w).Background == null), 700);
            PumpUntil(() => host.Windows.All(w => Overlay(w).Background != null), 700);
            ha.Set("light.desk", LightPowerState.On);
            Pump(1000);
            Assert(host.Windows.All(w => Overlay(w).Background == null));
            Assert(ha.State.Lights["light.desk"].Power == LightPowerState.On);

            host.Notifications.PreviewBlink("light.desk", new());
            Assert(host.Windows.All(w => Overlay(w).Background != null));
            ha.DisconnectFeed(); Pump();
            Assert(host.Windows.All(w => Overlay(w).Background == null));
        });
        Check("automatic sound dispatch is shared by both bars and logs failures without the file path", () =>
        {
            var original = host.Manager.Configuration.NotificationRules.Single();
            var missingFile = Path.Combine(data, "missing-notification-test.wav");
            var rule = original with { Sound = new(NotificationSound.Custom, 10, missingFile), Blink = null };
            // Start the case with a fresh interval after the earlier test's notice on this entity.
            Assert(host.SaveNotificationSettings(false, [original]));
            Assert(host.SaveNotificationSettings(true, [rule]));
            var log = Path.Combine(data, "errors.log");
            int Notices() => File.Exists(log)
                ? File.ReadAllLines(log).Count(line => line.Contains("Aviso sonoro (Custom):") && line.Contains("No se encontró"))
                : 0;
            try
            {
                var before = Notices();
                ha.Baseline(); Pump();
                Assert(Notices() == before);
                ha.Set("light.desk", LightPowerState.Off);
                PumpUntil(() => Notices() > before, 3000);
                ha.Set("light.desk", LightPowerState.On);
                Pump();
                Assert(Notices() == before + 1 && !File.ReadAllText(log).Contains(missingFile));
            }
            finally
            {
                Assert(host.SaveNotificationSettings(true, [original]));
                if (ha.State.Lights["light.desk"].Power != LightPowerState.On) ha.Set("light.desk", LightPowerState.On);
            }
        });
        Check("light settings validate, preview without service actions and survive reload", () =>
        {
            var settings = new NotificationRulesWindow(host) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            settings.Show(); Pump();
            try
            {
                var previous = host.Manager.Configuration.NotificationRules.Single();
                var cooldown = Named<TextBox>(settings, "Intervalo mínimo entre avisos");
                var sound = Named<ComboBox>(settings, "Sonido del aviso");
                Named<TextBox>(settings, "Color de parpadeo").Text = "#0AB123";
                var services = ha.Actions;
                Click(settings, "Probar parpadeo del aviso");
                Assert(host.Notifications.AccentFor("light.desk") is SolidColorBrush brush && brush.Color == Color.FromRgb(0x0A, 0xB1, 0x23));
                Assert(ha.Actions == services);
                sound.SelectedIndex = 2;
                Named<Slider>(settings, "Volumen del aviso").Value = 25;
                cooldown.Text = "0";
                Click(settings, "Guardar avisos de entidades");
                Assert(host.Manager.Configuration.NotificationRules.Single() == previous);
                cooldown.Text = "7";
                var global = Descendants<CheckBox>(settings).Single(box => Equals(box.Content, "Activar avisos de Desktop Widgets"));
                global.IsChecked = false;
                Click(settings, "Guardar avisos de entidades");
                var saved = new ConfigurationStore(Path.Combine(data, "settings.json")).Load().Configuration;
                var updated = saved.NotificationRules.Single();
                Assert(!saved.NotificationsEnabled && updated.CooldownSeconds == 7 && updated.Sound == new SoundCue(NotificationSound.StateChange, 25));
                Assert(updated.Blink?.Color == "#0AB123" && updated.EntityId == "light.desk");
                Assert(host.Notifications.AccentFor("light.desk") == null);
                var blink = Descendants<CheckBox>(settings).Single(box => Equals(box.Content, "Parpadear"));
                blink.IsChecked = false;
                Click(settings, "Guardar avisos de entidades");
                Assert(host.Manager.Configuration.NotificationRules.Single().Blink is { Enabled: false, Color: "#0AB123" });
                ha.Baseline();
                ha.Set("light.desk", LightPowerState.Off); Pump();
                Assert(host.Notifications.AccentFor("light.desk") == null);
                ha.Set("light.desk", LightPowerState.On); Pump();
            }
            finally { settings.Close(); Pump(); }
        });
    }

    private static void CheckSoundPlayback(Application app)
    {
        Check("WPF media plays four original WAVs and custom WAV and MP3, and reports invalid files", () =>
        {
            using var player = new SoundPlayback(app.Dispatcher);
            string? Play(SoundCue cue, bool preview = true)
            {
                var task = app.Dispatcher.InvokeAsync(() => player.PlayAsync(cue, preview)).Task.Unwrap();
                PumpUntil(() => task.IsCompleted, 8000);
                return task.GetAwaiter().GetResult();
            }

            foreach (var source in new[] { NotificationSound.Soft, NotificationSound.StateChange, NotificationSound.Notice, NotificationSound.Alert })
            {
                var result = Play(new(source, 1));
                if (result != null) throw new InvalidOperationException(source + " — " + result);
            }
            var wav = Path.Combine(evidence, "notification-custom.wav");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Sounds", "soft.wav"), wav, overwrite: true);
            var mp3 = Path.Combine(AppContext.BaseDirectory, "Fixtures", "notification.mp3");
            Assert(Play(new(NotificationSound.Custom, 1, wav)) == null);
            Assert(Play(new(NotificationSound.Custom, 1, mp3)) == null);
            Assert(Play(new(NotificationSound.Soft, 1), preview: false) == null);
            File.Delete(wav);
            Assert(Play(new(NotificationSound.Custom, 1, wav))?.Contains("No se encontró") == true);
            File.WriteAllText(wav, "invalid audio fixture");
            Assert(Play(new(NotificationSound.Custom, 1, wav)) != null);
            File.Delete(wav);
            Assert(Play(new(NotificationSound.Custom, 1, @"\\example.invalid\share\sound.wav"))?.Contains("unidad local") == true);
            Assert(Play(new(NotificationSound.Off)) == null);

            var first = app.Dispatcher.InvokeAsync(() => player.PlayAsync(new(NotificationSound.Alert, 1))).Task.Unwrap();
            Assert(Play(new(NotificationSound.Custom, 1, wav), preview: false) == null);
            PumpUntil(() => first.IsCompleted, 8000);
            Assert(first.GetAwaiter().GetResult() == null);
        });
    }

    private static void PumpUntil(Func<bool> predicate, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Expected dispatcher condition not observed.");
            Pump(15);
        }
    }
}
