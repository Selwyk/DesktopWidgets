using System.Security.Cryptography;
using System.Text;
using DesktopWidgets.Audio;

namespace DesktopWidgets.App;

public sealed class Program : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopWidgets");
        if (args.Length == 2 && args[0] == "--data-dir") data = Path.GetFullPath(args[1]);
        else if (args.Length != 0) return 2;
        using var instance = new SingleInstance(data);
        if (!instance.IsFirst) { instance.Signal(); return 0; }
        var app = new Program { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        LoadTheme(app);
        using var host = new AppHost(data, new AudioProvider(new CoreAudioBackend(message => LocalLog.Write(data, message))));
        app.DispatcherUnhandledException += (_, e) =>
        {
            LocalLog.Write(data, $"UI: {e.Exception.GetType().Name} 0x{e.Exception.HResult:X8}");
            host.ShowError("No se pudo completar la acción. Consulta el registro local."); e.Handled = true;
        };
        instance.OnSignal = () => app.Dispatcher.BeginInvoke(host.ShowSelector);
        app.Startup += (_, _) => host.Start();
        app.Exit += (_, _) => host.Dispose();
        return app.Run();
    }
    public static void LoadTheme(Application app) => app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopWidgets;component/Theme.xaml", UriKind.Relative) });
}

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle? wait;
    public bool IsFirst { get; }
    public Action? OnSignal { get; set; }
    public SingleInstance(string dataPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + Path.GetFullPath(dataPath).TrimEnd('\\').ToUpperInvariant())))[..24];
        mutex = new Mutex(true, @"Local\DesktopWidgets-" + key, out var created);
        IsFirst = created;
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DesktopWidgets-Open-" + key);
        if (created) wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => OnSignal?.Invoke(), null, Timeout.Infinite, false);
    }
    public void Signal() => signal.Set();
    public void Dispose() { wait?.Unregister(null); signal.Dispose(); if (IsFirst) mutex.ReleaseMutex(); mutex.Dispose(); }
}
public static class LocalLog
{
    private static readonly object Gate = new();
    public static void Write(string data, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(data);
                var path = Path.Combine(data, "errors.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256_000) File.Move(path, path + ".1", true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine("Registro no disponible."); }
    }
}
