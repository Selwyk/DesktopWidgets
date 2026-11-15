using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidgets.App;

internal static class NativePlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    public static void Round(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var preference = 2; _ = DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int));
        var dark = 1; _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    public static void Apply(Window window, BarConfiguration config)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        var scale = Math.Max(1, GetDpiForWindow(hwnd)) / 96d;
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == config.Monitor)
            ?? (config.X is { } x && config.Y is { } y ? Forms.Screen.FromPoint(new System.Drawing.Point((int)x, (int)y)) : Forms.Screen.FromHandle(hwnd));
        window.MaxWidth = screen.WorkingArea.Width / scale;
        window.MaxHeight = screen.WorkingArea.Height / scale;
        var monitors = Forms.Screen.AllScreens.Select(s => new MonitorArea(s.DeviceName, new(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height))).ToArray();
        var rect = Placement.Clamp(config.X, config.Y, window.ActualWidth * scale, window.ActualHeight * scale, config.Monitor, monitors);
        // SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOSIZE: WPF handles measured DIP size.
        SetWindowPos(hwnd, 0, (int)rect.X, (int)rect.Y, 0, 0, 0x10 | 0x4 | 0x1);
        Capture(window, config);
    }
    public static void Capture(Window window, BarConfiguration config)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
        config.X = rect.Left; config.Y = rect.Top;
        config.Monitor = Forms.Screen.FromHandle(hwnd).DeviceName;
    }
}
