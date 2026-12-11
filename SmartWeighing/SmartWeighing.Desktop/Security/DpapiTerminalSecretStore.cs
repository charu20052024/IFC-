using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace SmartWeighing.Desktop.Security;

/// <summary>
/// Stores and retrieves the terminal's 256-bit authentication secret protected
/// with Windows DPAPI (CurrentUser scope). Never persists plaintext secrets or
/// logs secret material.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiTerminalSecretStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("SmartWeighing.TerminalSecret.v1");

    public string FilePath { get; }

    public DpapiTerminalSecretStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePath.Trim());
    }

    public static string GetDefaultFilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "SmartWeighing", "terminal-secret.dat");
    }

    public void SaveSecret(string terminalId, string secret)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI is required to protect terminal credentials.");

        var normalizedTerminalId = (terminalId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedTerminalId))
            throw new ArgumentException("Terminal ID is required.", nameof(terminalId));

        if (string.IsNullOrWhiteSpace(secret))
            throw new ArgumentException("Terminal secret cannot be empty.", nameof(secret));

        var plaintextBytes = Encoding.UTF8.GetBytes(secret.Trim());
        byte[] encryptedBytes;
        try
        {
            encryptedBytes = ProtectCurrentUser(plaintextBytes, AppEntropy);
        }
        finally
        {
            Array.Clear(plaintextBytes);
        }

        var envelope = new SecretEnvelope(
            Version: 1,
            Scope: "CurrentUser",
            TerminalId: normalizedTerminalId,
            ProtectedSecretBase64: Convert.ToBase64String(encryptedBytes));

        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = FilePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            var json = JsonSerializer.Serialize(envelope);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore temp cleanup */ }
            }
        }
    }

    public string LoadSecret(string? expectedTerminalId = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI is required to unprotect terminal credentials.");

        if (!File.Exists(FilePath))
            throw new InvalidOperationException("TERMINAL_SECRET_MISSING:Terminal credential file was not found.");

        SecretEnvelope? envelope;
        try
        {
            var rawJson = File.ReadAllText(FilePath, Encoding.UTF8);
            envelope = JsonSerializer.Deserialize<SecretEnvelope>(rawJson);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("TERMINAL_SECRET_CORRUPT:Stored terminal credential could not be read.", ex);
        }

        if (envelope is null ||
            envelope.Version != 1 ||
            string.IsNullOrWhiteSpace(envelope.TerminalId) ||
            string.IsNullOrWhiteSpace(envelope.ProtectedSecretBase64))
        {
            throw new InvalidOperationException("TERMINAL_SECRET_CORRUPT:Stored terminal credential payload is invalid.");
        }

        if (!string.IsNullOrWhiteSpace(expectedTerminalId) &&
            !string.Equals(envelope.TerminalId.Trim(), expectedTerminalId.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("TERMINAL_SECRET_MISMATCH:Stored credential belongs to a different terminal ID.");
        }

        byte[] encryptedBytes;
        try
        {
            encryptedBytes = Convert.FromBase64String(envelope.ProtectedSecretBase64);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("TERMINAL_SECRET_CORRUPT:Stored terminal credential encoding is invalid.", ex);
        }

        byte[] decryptedBytes;
        try
        {
            decryptedBytes = UnprotectCurrentUser(encryptedBytes, AppEntropy);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("TERMINAL_SECRET_UNAVAILABLE:Failed to decrypt DPAPI terminal credential for the current user.", ex);
        }

        try
        {
            var secret = Encoding.UTF8.GetString(decryptedBytes).Trim();
            if (string.IsNullOrEmpty(secret))
                throw new InvalidOperationException("TERMINAL_SECRET_CORRUPT:Decrypted terminal credential is empty.");
            return secret;
        }
        finally
        {
            Array.Clear(decryptedBytes);
        }
    }

    public bool TryLoadSecret(out string? secret, string? expectedTerminalId = null)
    {
        try
        {
            secret = LoadSecret(expectedTerminalId);
            return true;
        }
        catch
        {
            secret = null;
            return false;
        }
    }

    private static byte[] ProtectCurrentUser(byte[] plainBytes, byte[] entropyBytes)
    {
        var inBlob = new DataBlob();
        var entropyBlob = new DataBlob();
        var outBlob = new DataBlob();
        try
        {
            inBlob = AllocBlob(plainBytes);
            entropyBlob = AllocBlob(entropyBytes);

            if (!CryptProtectData(
                    ref inBlob,
                    "SmartWeighing Terminal Secret",
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeInputBlob(ref inBlob, clear: true);
            FreeInputBlob(ref entropyBlob, clear: false);
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }

    private static byte[] UnprotectCurrentUser(byte[] cipherBytes, byte[] entropyBytes)
    {
        var inBlob = new DataBlob();
        var entropyBlob = new DataBlob();
        var outBlob = new DataBlob();
        try
        {
            inBlob = AllocBlob(cipherBytes);
            entropyBlob = AllocBlob(entropyBytes);

            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeInputBlob(ref inBlob, clear: false);
            FreeInputBlob(ref entropyBlob, clear: false);
            if (outBlob.pbData != IntPtr.Zero)
            {
                RtlZeroMemory(outBlob.pbData, (UIntPtr)outBlob.cbData);
                LocalFree(outBlob.pbData);
            }
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeInputBlob(ref DataBlob blob, bool clear)
    {
        if (blob.pbData == IntPtr.Zero) return;
        if (clear && blob.cbData > 0)
            RtlZeroMemory(blob.pbData, (UIntPtr)blob.cbData);
        Marshal.FreeHGlobal(blob.pbData);
        blob.pbData = IntPtr.Zero;
        blob.cbData = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")]
    private static extern void RtlZeroMemory(IntPtr destination, UIntPtr length);

    private sealed record SecretEnvelope(
        int Version,
        string Scope,
        string TerminalId,
        string ProtectedSecretBase64);
}
