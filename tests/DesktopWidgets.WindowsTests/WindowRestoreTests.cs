using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using DesktopWidgets.App;
using DesktopWidgets.Core;
using Forms = System.Windows.Forms;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    private static bool NativeTopmost(nint hwnd) => (GetWindowLongPtrW(hwnd, -20).ToInt64() & 8) != 0;

    private static int RunCoverChild(string[] args)
    {
        var form = new Forms.Form { FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
            StartPosition = Forms.FormStartPosition.Manual,
            Bounds = new(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4])) };
        form.Shown += (_, _) => { SetWindowPos(form.Handle, -1, 0, 0, 0, 0, 0x13); Console.WriteLine("ready"); };
        // Self-terminates if the parent test dies.
        var limit = new Forms.Timer { Interval = 15000, Enabled = true };
        limit.Tick += (_, _) => form.Close();
        Forms.Application.Run(form);
        return 0;
    }

    private static void CheckWindowRestoration()
    {
        Check("restore reasserts native Topmost without activation and respects each bar", () =>
        {
            var data = Path.Combine(evidence, "restore-z-" + Guid.NewGuid().ToString("N"));
            var config = new AppConfiguration { Bars = [BarTemplates.Create("Audio"), BarTemplates.Create("Audio")] };
            config.Bars[1].AlwaysOnTop = false;
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            var foreground = GetForegroundWindow();
            using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true);
            host.Start(); Pump();
            var top = host.Windows.Single(w => w.BarId == config.Bars[0].Id);
            var normal = host.Windows.Single(w => w.BarId == config.Bars[1].Id);
            var hwnd = new WindowInteropHelper(top).Handle;
            Assert(NativeTopmost(hwnd) && !NativeTopmost(new WindowInteropHelper(normal).Handle));
            // Deterministic native/WPF disagreement: the managed value stays true.
            Assert(SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13));
            Assert(top.Topmost && !NativeTopmost(hwnd));
            top.Reposition(); Pump();
            Assert(NativeTopmost(hwnd) && GetForegroundWindow() == foreground);
            var saved = host.Manager.Configuration.Bars[0]; saved.AlwaysOnTop = false;
            top.Refresh(); Pump(); Assert(!top.Topmost && !NativeTopmost(hwnd));
            saved.AlwaysOnTop = true; top.Refresh(); Pump(); Assert(top.Topmost && NativeTopmost(hwnd));
        });
        Check("startup retries recover a lost Topmost state, log it and then stop", () =>
        {
            var data = Path.Combine(evidence, "restore-retry-" + Guid.NewGuid().ToString("N"));
            var config = new AppConfiguration { Bars = [BarTemplates.Create("Audio"), BarTemplates.Create("Audio")] };
            config.Bars[1].AlwaysOnTop = false;
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            var foreground = GetForegroundWindow();
            using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true,
                topmostRetries: [TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(400)]);
            host.Start(); Pump();
            var hwnd = new WindowInteropHelper(host.Windows.Single(w => w.BarId == config.Bars[0].Id)).Handle;
            var normal = new WindowInteropHelper(host.Windows.Single(w => w.BarId == config.Bars[1].Id)).Handle;
            Assert(SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13) && !NativeTopmost(hwnd));
            Pump(1500);
            Assert(NativeTopmost(hwnd) && !NativeTopmost(normal) && GetForegroundWindow() == foreground);
            var log = File.ReadAllText(Path.Combine(data, "errors.log"));
            Assert(log.Contains($"{config.Bars[0].Id} intento 1/2: estado perdido"));
            Assert(log.Contains($"{config.Bars[0].Id} intento 2/2: estado conservado"));
            Assert(!log.Contains(config.Bars[1].Id.ToString()));
            Assert(SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13));
            Pump(900);
            Assert(!NativeTopmost(hwnd));
        });
        Check("a topmost window of another process covering the bar is overtaken without activation", () =>
        {
            var data = Path.Combine(evidence, "restore-cover-" + Guid.NewGuid().ToString("N"));
            var config = new AppConfiguration { Bars = [BarTemplates.Create("Audio")] };
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true,
                topmostRetries: [], coverCheck: TimeSpan.FromMilliseconds(1000));
            host.Start(); Pump();
            var bar = host.Windows.Single();
            var hwnd = new WindowInteropHelper(bar).Handle;
            Assert(GetWindowRect(hwnd, out var rect));
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var value in new[] { "--cover-child", $"{rect.Left - 10}", $"{rect.Top - 10}",
                $"{rect.Right - rect.Left + 20}", $"{rect.Bottom - rect.Top + 20}" }) start.ArgumentList.Add(value);
            using var child = Process.Start(start)!;
            try
            {
                Assert(child.StandardOutput.ReadLine() == "ready");
                var foreground = GetForegroundWindow();
                var covered = bar.CoveredBy();
                Pump(2500);
                Console.WriteLine($"COVER before={covered ?? "none"} after={bar.CoveredBy() ?? "none"}");
                Assert(covered != null && bar.CoveredBy() == null);
                Assert(NativeTopmost(hwnd) && GetForegroundWindow() == foreground);
                Assert(File.ReadAllText(Path.Combine(data, "errors.log")).Contains("tapada por " + covered));
            }
            finally { child.Kill(); child.WaitForExit(); }
        });
        Check("internal restore and shutdown never overwrite persisted preferred coordinates", () =>
        {
            var data = Path.Combine(evidence, "restore-position-" + Guid.NewGuid().ToString("N"));
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var config = AppConfiguration.Default(); var saved = config.Bars[0];
            saved.Monitor = Forms.Screen.PrimaryScreen.DeviceName;
            saved.X = area.Right - 80; saved.Y = area.Bottom - 30;
            var x = saved.X; var y = saved.Y;
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            using (var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true))
            {
                host.Start(); Pump();
                var live = host.Manager.Configuration.Bars[0];
                Assert(live.X == x && live.Y == y);
                foreach (var expanded in new[] { true, false, true, false })
                {
                    live.Expanded = expanded; host.Manager.RefreshAll(); Pump();
                    Assert(live.X == x && live.Y == y);
                    Assert(GetWindowRect(new WindowInteropHelper(host.Windows[0]).Handle, out var rect));
                    Assert(rect.Left >= area.Left && rect.Top >= area.Top && rect.Right <= area.Right + 1 && rect.Bottom <= area.Bottom + 1);
                }
            }
            var reloaded = new ConfigurationStore(Path.Combine(data, "settings.json")).Load().Configuration.Bars[0];
            Assert(reloaded.X == x && reloaded.Y == y && reloaded.Monitor == saved.Monitor);
        });
        Check("startup restores two independent native positions sizes and options", () =>
        {
            var data = Path.Combine(evidence, "restore-peers-" + Guid.NewGuid().ToString("N"));
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var config = new AppConfiguration { Bars = [BarTemplates.Create("Audio"), BarTemplates.Create("Audio")] };
            for (var i = 0; i < 2; i++)
            {
                var bar = config.Bars[i]; bar.X = area.Left + 40 + 200 * i; bar.Y = area.Top + 70 + 100 * i;
                bar.Monitor = Forms.Screen.PrimaryScreen.DeviceName; bar.Expanded = i == 1;
                bar.Orientation = i == 1 ? BarOrientation.Vertical : BarOrientation.Horizontal;
                bar.Scale = i == 1 ? UiScale.Large : UiScale.Small; bar.AlwaysOnTop = i == 0;
            }
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            (int Width, int Height)[]? sizes = null;
            for (var run = 0; run < 2; run++)
            {
                using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true);
                host.Start(); Pump();
                var actual = config.Bars.Select(bar =>
                {
                    var window = host.Windows.Single(w => w.BarId == bar.Id);
                    var hwnd = new WindowInteropHelper(window).Handle;
                    Assert(GetWindowRect(hwnd, out var rect));
                    Assert(rect.Left == bar.X && rect.Top == bar.Y && NativeTopmost(hwnd) == bar.AlwaysOnTop);
                    return (rect.Right - rect.Left, rect.Bottom - rect.Top);
                }).ToArray();
                if (sizes != null) Assert(sizes.SequenceEqual(actual)); sizes = actual;
            }
        });
        Check("native startup measures on each available monitor DPI with isolated bars", () =>
        {
            var data = Path.Combine(evidence, "restore-dpi-" + Guid.NewGuid().ToString("N"));
            var screens = Forms.Screen.AllScreens;
            var config = new AppConfiguration { Bars = screens.Select(screen => new BarConfiguration
            {
                X = screen.WorkingArea.Left + 50, Y = screen.WorkingArea.Top + 60, Monitor = screen.DeviceName,
                Compact = [new() { Type = WidgetCatalog.Volume }]
            }).ToList() };
            new ConfigurationStore(Path.Combine(data, "settings.json")).Save(config);
            using var host = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true);
            host.Start(); Pump();
            foreach (var window in host.Windows)
            {
                var saved = config.Bars.Single(b => b.Id == window.BarId);
                var hwnd = new WindowInteropHelper(window).Handle;
                Assert(GetWindowRect(hwnd, out var rect));
                var dpi = GetDpiForWindow(hwnd) / 96d;
                Assert(rect.Left == saved.X && rect.Top == saved.Y);
                Assert(Math.Abs(rect.Right - rect.Left - window.ActualWidth * dpi) <= 2);
                Assert(Math.Abs(rect.Bottom - rect.Top - window.ActualHeight * dpi) <= 2);
                Assert(host.Manager.Configuration.Bars.Single(b => b.Id == saved.Id).PlacementAnchor?.DpiScale == dpi);
                Console.WriteLine($"RESTORE DPI scale={dpi:F2} physicalSize={rect.Right - rect.Left}x{rect.Bottom - rect.Top}; monitors={screens.Length}");
            }
        });
    }
}
