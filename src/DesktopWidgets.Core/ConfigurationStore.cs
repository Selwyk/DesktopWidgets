using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopWidgets.Core;

public sealed record ConfigurationLoad(AppConfiguration Configuration, string? Warning = null, bool ReadOnly = false);
public interface IConfigurationStore
{
    ConfigurationLoad Load();
    void Save(AppConfiguration configuration);
}
public sealed class ConfigurationStore(string path) : IConfigurationStore
{
    private const int MaximumBytes = 2_000_000;
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    private bool readOnly;
    public ConfigurationLoad Load()
    {
        readOnly = false;
        if (!File.Exists(Path)) return new(AppConfiguration.Default());
        try { return new(Read(Path)); }
        catch (FutureVersionException)
        {
            readOnly = true;
            return new(AppConfiguration.Default(), "Configuración de una versión más reciente. Se conserva intacta; cambios solo en memoria.", true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            // Preserve the damaged original for recovery; never overwrite it if preservation fails.
            try { File.Copy(Path, Path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")); }
            catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException) { readOnly = true; }
            try { return new(Read(Path + ".bak"), "Se recuperó la copia de seguridad de configuración." + (readOnly ? " Cambios solo en memoria." : ""), readOnly); }
            catch (Exception backupError) when (backupError is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
            { return new(AppConfiguration.Default(), "Configuración inválida o inaccesible. Se usa una barra recuperable." + (readOnly ? " Cambios solo en memoria." : ""), readOnly); }
        }
    }
    private static AppConfiguration Read(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaximumBytes) throw new InvalidDataException("Configuración demasiado grande.");
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("Raíz inválida.");
        var version = (root["Version"] ?? root["version"])?.GetValue<int>() ?? 0;
        if (version > AppConfiguration.CurrentVersion) throw new FutureVersionException();
        if (version < 0) throw new InvalidDataException("Versión inválida.");
        if (version == 0)
        {
            // Legacy shared Widgets list -> two independent copies (never shared references).
            var bars = (root["Bars"] ?? root["bars"]) as JsonArray;
            if (bars != null) foreach (var bar in bars.OfType<JsonObject>())
            {
                var widgets = bar["Widgets"] ?? bar["widgets"];
                if (widgets != null)
                {
                    if (bar["Compact"] == null && bar["compact"] == null) bar["Compact"] = widgets.DeepClone();
                    if (bar["ExpandedWidgets"] == null && bar["expandedWidgets"] == null) bar["ExpandedWidgets"] = widgets.DeepClone();
                }
            }
            root.Remove("version"); root["Version"] = AppConfiguration.CurrentVersion;
        }
        if (version is >= 1 and < AppConfiguration.CurrentVersion)
        {
            // Additive migration: existing bars, IDs, lists, aliases and coordinates are unchanged.
            root.Remove("version"); root["Version"] = AppConfiguration.CurrentVersion;
        }
        var config = root.Deserialize<AppConfiguration>(ConfigurationJson.Options) ?? throw new InvalidDataException("Configuración vacía.");
        config.Normalize(); return config;
    }
    public void Save(AppConfiguration configuration)
    {
        if (readOnly) throw new InvalidOperationException("Configuración protegida; los cambios solo permanecen en memoria.");
        configuration.Normalize();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, configuration, ConfigurationJson.Options);
                if (stream.Length > MaximumBytes) throw new InvalidDataException("Configuración demasiado grande.");
                stream.Flush(true);
            }
            if (File.Exists(Path))
            {
                // Retain an immutable rollback copy before an upgrade.
                try
                {
                    var oldRoot = JsonNode.Parse(File.ReadAllText(Path));
                    var oldVersion = (oldRoot?["Version"] ?? oldRoot?["version"])?.GetValue<int>();
                    if (oldVersion is >= 1 and < AppConfiguration.CurrentVersion) File.Copy(Path, Path + $".v{oldVersion}-" + Guid.NewGuid().ToString("N") + ".bak");
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { /* corrupt primary is handled below */ }
                // Do not replace a good backup with a known-corrupt primary.
                try { _ = Read(Path); File.Replace(temp, Path, Path + ".bak"); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or FormatException or OverflowException) { File.Move(temp, Path, true); }
            }
            else File.Move(temp, Path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private sealed class FutureVersionException : IOException;
}
