using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;

namespace NovaCommander.Services.Vfs;

public enum ServerProtocol { Ftp, FtpsExplicit, FtpsImplicit, Sftp }

public sealed class ServerProfile
{
    public string Name { get; set; } = "New connection";
    public ServerProtocol Protocol { get; set; } = ServerProtocol.Ftp;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 21;
    public string User { get; set; } = "";
    public string? ProtectedPassword { get; set; }
    public bool SavePassword { get; set; } = true;
    public string RemoteDir { get; set; } = "/";
    public bool IgnoreCertificateErrors { get; set; }
    public string? KeyFile { get; set; }
    public string? TrustedFingerprint { get; set; }

    /// <summary>Session-only password when not saved</summary>
    [JsonIgnore] public string? SessionPassword { get; set; }

    [JsonIgnore]
    public int DefaultPort => Protocol switch
    {
        ServerProtocol.Sftp => 22,
        ServerProtocol.FtpsImplicit => 990,
        _ => 21
    };

    [JsonIgnore]
    public string Password
    {
        get => SessionPassword ?? (ProtectedPassword is null ? "" : Dpapi.Unprotect(ProtectedPassword));
        set
        {
            SessionPassword = value;
            ProtectedPassword = SavePassword && !string.IsNullOrEmpty(value) ? Dpapi.Protect(value) : null;
        }
    }

    public ServerProfile Clone() => (ServerProfile)MemberwiseClone();
}

/// <summary>Passwords encrypted with DPAPI (current user only)</summary>
public static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    public static string Protect(string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        return Convert.ToBase64String(Transform(data, protect: true));
    }

    public static string Unprotect(string b64)
    {
        try { return Encoding.UTF8.GetString(Transform(Convert.FromBase64String(b64), protect: false)); }
        catch { return ""; }
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        var output = new DATA_BLOB();
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            bool ok = protect
                ? CryptProtectData(ref input, "NovaCommander", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }
}
