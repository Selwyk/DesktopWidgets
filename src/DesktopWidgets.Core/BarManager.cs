namespace DesktopWidgets.Core;

public interface IBarWindow
{
    Guid BarId { get; }
    event Action<Guid>? Closed;
    void Show();
    void FocusBar();
    void Refresh();
    void Close();
}
public sealed class BarManager(AppConfiguration configuration, Func<BarConfiguration, IBarWindow> factory)
{
    private readonly Dictionary<Guid, IBarWindow> windows = [];
    public AppConfiguration Configuration { get; } = configuration;
    public int OpenCount => windows.Count;
    public event Action? Changed;
    public IBarWindow Open(Guid id)
    {
        if (windows.TryGetValue(id, out var existing)) { existing.FocusBar(); return existing; }
        var bar = Configuration.Bars.First(x => x.Id == id);
        var window = factory(bar);
        window.Closed += OnClosed;
        windows.Add(id, window);
        bar.IsOpen = true;
        try { window.Show(); }
        catch { windows.Remove(id); window.Closed -= OnClosed; bar.IsOpen = false; throw; }
        Changed?.Invoke(); return window;
    }
    public void Restore() { foreach (var bar in Configuration.Bars.Where(x => x.IsOpen).ToArray()) Open(bar.Id); }
    public BarConfiguration Create(string template)
    {
        if (Configuration.Bars.Count >= 100) throw new InvalidOperationException("Máximo 100 barras.");
        var bar = BarTemplates.Create(template);
        bar.Name = UniqueName(bar.Name);
        Configuration.Bars.Add(bar); Open(bar.Id); return bar;
    }
    public void Update(BarConfiguration draft)
    {
        var index = Configuration.Bars.FindIndex(x => x.Id == draft.Id);
        if (index < 0) throw new InvalidOperationException("La barra ya no existe.");
        var old = Configuration.Bars[index];
        draft.IsOpen = old.IsOpen; draft.X = old.X; draft.Y = old.Y; draft.Monitor = old.Monitor;
        draft.PlacementAnchor = old.PlacementAnchor;
        new AppConfiguration { Bars = [draft] }.Normalize();
        Configuration.Bars[index] = draft;
        windows.GetValueOrDefault(draft.Id)?.Refresh(); Changed?.Invoke();
    }
    public void Close(Guid id) => windows.GetValueOrDefault(id)?.Close();
    public void RefreshAll() { foreach (var window in windows.Values.ToArray()) window.Refresh(); }
    public void Delete(Guid id)
    {
        Close(id); Configuration.Bars.RemoveAll(x => x.Id == id); Changed?.Invoke();
    }
    public void Shutdown()
    {
        // Closing for process exit must preserve which bars should reopen next time.
        var open = Configuration.Bars.Where(x => x.IsOpen).Select(x => x.Id).ToHashSet();
        foreach (var window in windows.Values.ToArray()) window.Close();
        foreach (var bar in Configuration.Bars) bar.IsOpen = open.Contains(bar.Id);
    }
    private void OnClosed(Guid id)
    {
        if (windows.Remove(id, out var window)) window.Closed -= OnClosed;
        var bar = Configuration.Bars.FirstOrDefault(x => x.Id == id);
        if (bar != null) bar.IsOpen = false;
        Changed?.Invoke();
    }
    private string UniqueName(string basis)
    {
        var name = basis; var count = 2;
        while (Configuration.Bars.Any(x => x.Name == name)) name = basis + " " + count++;
        return name;
    }
}
public readonly record struct DesktopRect(double X, double Y, double Width, double Height);
public sealed record MonitorArea(string Id, DesktopRect WorkArea, double DpiScale = 1, string StableId = "");
public sealed record MonitorPlacement(string StableId, DesktopRect WorkArea, double DpiScale)
{
    public bool IsValid => StableId != null && StableId.Length <= 1024 && double.IsFinite(DpiScale) && DpiScale is >= 0.5 and <= 8
        && double.IsFinite(WorkArea.X) && Math.Abs(WorkArea.X) <= 1_000_000
        && double.IsFinite(WorkArea.Y) && Math.Abs(WorkArea.Y) <= 1_000_000
        && double.IsFinite(WorkArea.Width) && WorkArea.Width is > 0 and <= 1_000_000
        && double.IsFinite(WorkArea.Height) && WorkArea.Height is > 0 and <= 1_000_000;
}
public static class Placement
{
    public static MonitorArea Target(BarConfiguration config, IReadOnlyList<MonitorArea> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("No hay monitores.", nameof(monitors));
        var stable = config.PlacementAnchor is { IsValid: true } anchor ? anchor.StableId : "";
        return (stable.Length == 0 ? monitors.FirstOrDefault(m => m.Id == config.Monitor)
                : monitors.FirstOrDefault(m => string.Equals(m.StableId, stable, StringComparison.OrdinalIgnoreCase)))
            ?? monitors.OrderBy(m => Distance(config.X, config.Y, m.WorkArea)).ThenBy(m => m.Id, StringComparer.Ordinal).First();
    }
    private static double Distance(double? x, double? y, DesktopRect area)
    {
        if (x is not { } px || y is not { } py || !double.IsFinite(px) || !double.IsFinite(py)) return 0;
        var dx = px - Math.Clamp(px, area.X, area.X + area.Width);
        var dy = py - Math.Clamp(py, area.Y, area.Y + area.Height);
        return dx * dx + dy * dy;
    }
    // Inputs: measured DIP size, physical saved coordinates, destination monitor DPI.
    // Pure calculation: never writes the preferred position while clamping an internal layout.
    public static DesktopRect Restore(BarConfiguration config, double widthDip, double heightDip, IReadOnlyList<MonitorArea> monitors)
    {
        var target = Target(config, monitors);
        var dpi = double.IsFinite(target.DpiScale) && target.DpiScale > 0 ? target.DpiScale : 1;
        var x = config.X; var y = config.Y;
        if (config.PlacementAnchor is { IsValid: true } anchor && x.HasValue && y.HasValue)
        {
            x = target.WorkArea.X + (x.Value - anchor.WorkArea.X) * dpi / anchor.DpiScale;
            y = target.WorkArea.Y + (y.Value - anchor.WorkArea.Y) * dpi / anchor.DpiScale;
        }
        else if (x.HasValue && y.HasValue && Distance(x, y, target.WorkArea) > 0
            && monitors.All(m => m.Id != config.Monitor))
        {
            // A legacy profile has no old monitor bounds from which to recover an offset.
            // Center it visibly rather than collapsing two offscreen coordinates to a corner.
            x = target.WorkArea.X + Math.Max(0, target.WorkArea.Width - widthDip * dpi) / 2;
            y = target.WorkArea.Y + Math.Max(0, target.WorkArea.Height - heightDip * dpi) / 2;
        }
        return Clamp(x, y, widthDip * dpi, heightDip * dpi, target.Id, [target]);
    }
    public static DesktopRect Clamp(double? x, double? y, double width, double height, string monitor, IReadOnlyList<MonitorArea> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("No hay monitores.", nameof(monitors));
        var target = monitors.FirstOrDefault(m => m.Id == monitor)
            ?? monitors.FirstOrDefault(m => x >= m.WorkArea.X && x < m.WorkArea.X + m.WorkArea.Width && y >= m.WorkArea.Y && y < m.WorkArea.Y + m.WorkArea.Height)
            ?? monitors[0];
        var a = target.WorkArea;
        width = Math.Clamp(double.IsFinite(width) ? width : 300, 1, a.Width);
        height = Math.Clamp(double.IsFinite(height) ? height : 40, 1, a.Height);
        return new(Math.Clamp(x is { } px && double.IsFinite(px) ? px : a.X + 24, a.X, a.X + a.Width - width),
            Math.Clamp(y is { } py && double.IsFinite(py) ? py : a.Y + 24, a.Y, a.Y + a.Height - height), width, height);
    }
}
