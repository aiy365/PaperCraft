using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PaperCraft.App.Services.Settings;

public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedValue);
}

public sealed class DpapiSecretProtector : ISecretProtector
{
    private const uint CryptprotectUiForbidden = 0x1;
    private const string Prefix = "dpapi:v1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PaperCraft.Settings.v1");

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        EnsureWindows();

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        using var input = NativeBlob.FromBytes(plaintextBytes);
        using var entropy = NativeBlob.FromBytes(Entropy);

        try
        {
            if (!CryptProtectData(
                    ref input.Value,
                    "PaperCraft local setting",
                    ref entropy.Value,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptprotectUiForbidden,
                    out var output))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows DPAPI encryption failed.");
            }

            try
            {
                return Prefix + Convert.ToBase64String(CopyFromNative(output));
            }
            finally
            {
                ZeroAndFreeLocal(output);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public string Unprotect(string protectedValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        EnsureWindows();
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new FormatException("The setting is not a supported DPAPI value.");
        }

        byte[] encryptedBytes;
        try
        {
            encryptedBytes = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new FormatException("The DPAPI value contains invalid Base64.", exception);
        }

        using var input = NativeBlob.FromBytes(encryptedBytes);
        using var entropy = NativeBlob.FromBytes(Entropy);
        try
        {
            if (!CryptUnprotectData(
                    ref input.Value,
                    IntPtr.Zero,
                    ref entropy.Value,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptprotectUiForbidden,
                    out var output))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows DPAPI decryption failed.");
            }

            try
            {
                var plaintextBytes = CopyFromNative(output);
                try
                {
                    return Encoding.UTF8.GetString(plaintextBytes);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintextBytes);
                }
            }
            finally
            {
                ZeroAndFreeLocal(output);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encryptedBytes);
        }
    }

    private static byte[] CopyFromNative(DataBlob blob)
    {
        if (blob.Size < 0)
        {
            throw new CryptographicException("Windows DPAPI returned an invalid buffer.");
        }

        var bytes = new byte[blob.Size];
        if (blob.Size > 0)
        {
            Marshal.Copy(blob.Data, bytes, 0, blob.Size);
        }

        return bytes;
    }

    private static void ZeroAndFreeLocal(DataBlob blob)
    {
        if (blob.Data == IntPtr.Zero)
        {
            return;
        }

        if (blob.Size > 0)
        {
            Marshal.Copy(new byte[blob.Size], 0, blob.Data, blob.Size);
        }

        _ = LocalFree(blob.Data);
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only available on Windows.");
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? dataDescription,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr dataDescription,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    private sealed class NativeBlob : IDisposable
    {
        private NativeBlob(byte[] bytes)
        {
            Value = new DataBlob
            {
                Size = bytes.Length,
                Data = bytes.Length == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(bytes.Length),
            };
            if (bytes.Length > 0)
            {
                Marshal.Copy(bytes, 0, Value.Data, bytes.Length);
            }
        }

        public DataBlob Value;

        public static NativeBlob FromBytes(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            return new NativeBlob(bytes);
        }

        public void Dispose()
        {
            if (Value.Data == IntPtr.Zero)
            {
                return;
            }

            if (Value.Size > 0)
            {
                Marshal.Copy(new byte[Value.Size], 0, Value.Data, Value.Size);
            }

            Marshal.FreeHGlobal(Value.Data);
            Value = default;
        }
    }
}
