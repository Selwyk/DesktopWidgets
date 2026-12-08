using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidgets.App;

internal static class NativePlacement
{
    private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, NoOwnerZOrder = 0x200;
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice display, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    // Reads WS_EX_TOPMOST from the HWND; Window.Topmost only reflects what WPF last asked for.
    public static bool IsTopmost(Window window) => (GetWindowLongPtrW(new WindowInteropHelper(window).Handle, -20).ToInt64() & 8) != 0;
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    // Process name of a window above this one that hides it completely, or null. Own windows, partial
    // overlaps (tooltips, small popups), cloaked windows and click-through overlays do not count.
    public static string? CoveringProcess(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var own)) return null;
        var current = hwnd;
        for (var step = 0; step < 512 && (current = GetWindow(current, 3)) != 0; step++)
        {
            if (!IsWindowVisible(current) || (GetWindowLongPtrW(current, -20).ToInt64() & 0x20) != 0) continue;
            if (DwmGetWindowAttribute(current, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (!GetWindowRect(current, out var other) || other.Left > own.Left || other.Top > own.Top
                || other.Right < own.Right || other.Bottom < own.Bottom) continue;
            GetWindowThreadProcessId(current, out var id);
            if (id == Environment.ProcessId) continue;
            try { using var process = System.Diagnostics.Process.GetProcessById((int)id); return process.ProcessName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return "otra aplicación"; }
        }
        return null;
    }
    private static double Dpi(nint hwnd) => Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
    private static string StableId(Forms.Screen screen)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevices(screen.DeviceName, 0, ref device, 1) ? device.DeviceId ?? "" : "";
    }
    private static MonitorArea Area(Forms.Screen screen, double dpi = 1) => new(screen.DeviceName,
        new(screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Width, screen.WorkingArea.Height), dpi, StableId(screen));
    public static void Round(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var preference = 2; _ = DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int));
        var dark = 1; _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    // Move the HWND before layout so WPF measures on the destination DPI, not the launch monitor.
    public static void Prepare(Window window, BarConfiguration config)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var target = Placement.Target(config, Forms.Screen.AllScreens.Select(s => Area(s)).ToArray());
        // Seed inside the target; precise relative/DPI restoration follows after WPF measures it.
        GetWindowRect(hwnd, out var current);
        var point = Placement.Clamp(config.X, config.Y, Math.Max(1, current.Right - current.Left),
            Math.Max(1, current.Bottom - current.Top), target.Id, [target]);
        Move(hwnd, config.AlwaysOnTop, (int)point.X, (int)point.Y, NoSize);
    }
    public static void Apply(Window window, BarConfiguration config)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        var screens = Forms.Screen.AllScreens;
        var target = Placement.Target(config, screens.Select(s => Area(s)).ToArray());
        var screen = screens.First(s => s.DeviceName == target.Id);
        // SourceInitialized normally seeded this already; display changes can select a new monitor.
        if (Forms.Screen.FromHandle(hwnd).DeviceName != screen.DeviceName) Prepare(window, config);
        var dpi = Dpi(hwnd);
        target = Area(screen, dpi);
        window.MaxWidth = target.WorkArea.Width / dpi; window.MaxHeight = target.WorkArea.Height / dpi;
        window.UpdateLayout();
        var rect = Placement.Restore(config, window.ActualWidth, window.ActualHeight, [target]);
        // Reconcile native Z order even when WPF Topmost already equals the saved value.
        window.Topmost = config.AlwaysOnTop;
        Move(hwnd, config.AlwaysOnTop, (int)Math.Round(rect.X), (int)Math.Round(rect.Y), NoSize);
        // Enrich legacy profiles without replacing their preferred coordinates.
        if (config.PlacementAnchor == null && config.X >= target.WorkArea.X && config.X < target.WorkArea.X + target.WorkArea.Width
            && config.Y >= target.WorkArea.Y && config.Y < target.WorkArea.Y + target.WorkArea.Height)
            config.PlacementAnchor = new(target.StableId, target.WorkArea, dpi);
    }
    public static void SetTopmost(Window window, bool value)
    {
        window.Topmost = value;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != 0) Move(hwnd, value, 0, 0, NoMove | NoSize);
    }
    private static void Move(nint hwnd, bool topmost, int x, int y, uint flags)
    {
        if (!SetWindowPos(hwnd, topmost ? -1 : -2, x, y, 0, 0, flags | NoActivate | NoOwnerZOrder))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo restaurar la ventana.");
    }
    // Called only after a completed user drag, or once for a bar with no saved coordinates.
    public static void Capture(Window window, BarConfiguration config)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
        var monitor = Area(Forms.Screen.FromHandle(hwnd), Dpi(hwnd));
        config.X = rect.Left; config.Y = rect.Top; config.Monitor = monitor.Id;
        config.PlacementAnchor = new(monitor.StableId, monitor.WorkArea, monitor.DpiScale);
    }
}
