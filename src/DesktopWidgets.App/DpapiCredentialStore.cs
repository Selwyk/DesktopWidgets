using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopWidgets.App;

public sealed class DpapiCredentialStore(string dataDirectory) : IHomeAssistantCredentialStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DesktopWidgets.HomeAssistant.v1");
    private readonly string folder = Path.Combine(Path.GetFullPath(dataDirectory), "secrets");
    private string FileFor(Uri server) => Path.Combine(folder, "ha-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri))) + ".bin");
    public bool HasToken(Uri server) => File.Exists(FileFor(server));
    public string? ReadToken(Uri server)
    {
        var path = FileFor(server);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 64_000) throw new CryptographicException("Credencial protegida no válida.");
        var clear = Transform(File.ReadAllBytes(path), false);
        try
        {
            var secret = JsonSerializer.Deserialize<StoredSecret>(clear) ?? throw new CryptographicException("Credencial protegida no válida.");
            if (secret.Server != server.AbsoluteUri) throw new CryptographicException("La credencial pertenece a otro servidor.");
            return secret.Token;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public void SaveToken(Uri server, string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl)) throw new ArgumentException("El token no tiene un formato válido.");
        var clear = JsonSerializer.SerializeToUtf8Bytes(new StoredSecret(server.AbsoluteUri, token));
        byte[] encrypted;
        try { encrypted = Transform(clear, true); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        Directory.CreateDirectory(folder);
        var path = FileFor(server); var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { stream.Write(encrypted); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void DeleteToken(Uri server)
    {
        // Only names derived from this store's URI hash, never user-provided paths.
        var path = FileFor(server); File.Delete(path); File.Delete(path + ".bak");
    }
    private static byte[] Transform(byte[] input, bool protect)
    {
        var data = Allocate(input); var entropy = Allocate(Entropy); var result = new Blob();
        try
        {
            var success = protect ? CryptProtectData(ref data, "Desktop Widgets Home Assistant", ref entropy, 0, 0, 1, out result) : CryptUnprotectData(ref data, 0, ref entropy, 0, 0, 1, out result);
            if (!success) throw new CryptographicException("Windows no pudo procesar la credencial protegida.");
            var output = new byte[result.Length]; Marshal.Copy(result.Data, output, 0, output.Length); return output;
        }
        finally
        {
            ClearAndFree(data, false); ClearAndFree(entropy, false); ClearAndFree(result, true);
        }
    }
    private static Blob Allocate(byte[] value)
    {
        var p = Marshal.AllocHGlobal(value.Length); Marshal.Copy(value, 0, p, value.Length); return new() { Data = p, Length = value.Length };
    }
    private static void ClearAndFree(Blob blob, bool local)
    {
        if (blob.Data == 0) return;
        Marshal.Copy(new byte[blob.Length], 0, blob.Data, blob.Length);
        if (local) _ = LocalFree(blob.Data); else Marshal.FreeHGlobal(blob.Data);
    }
    private sealed record StoredSecret(string Server, string Token);
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob data, string description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob data, nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
