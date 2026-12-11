using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace HxsyLauncher.Services;

/// <summary>
/// Windows DPAPI CurrentUser wrapper via native crypt32.dll (zero external package dependencies).
/// </summary>
internal static class DpapiProtector
{
    private const uint CryptProtectUiForbidden = 0x1;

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
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] AccountEntropy(string account) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("HxsyLauncher.Credential.v1\0" + account));

    public static string Protect(string plaintext, string account)
    {
        var inputBytes = Encoding.UTF8.GetBytes(plaintext);
        var entropyBytes = AccountEntropy(account);
        var inBlob = default(DataBlob);
        var entBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        try
        {
            inBlob = AllocBlob(inputBytes);
            entBlob = AllocBlob(entropyBytes);
            if (!CryptProtectData(ref inBlob, "HxsyLauncher", ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new CryptographicException($"CryptProtectData failed (Win32={Marshal.GetLastWin32Error()}).");
            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
            FreeAllocBlob(ref inBlob);
            FreeAllocBlob(ref entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static string? TryUnprotect(string? base64Ciphertext, string account)
    {
        if (string.IsNullOrWhiteSpace(base64Ciphertext)) return null;
        byte[] cipherBytes;
        try { cipherBytes = Convert.FromBase64String(base64Ciphertext); }
        catch (FormatException) { return null; }

        var entropyBytes = AccountEntropy(account);
        var inBlob = default(DataBlob);
        var entBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        try
        {
            inBlob = AllocBlob(cipherBytes);
            entBlob = AllocBlob(entropyBytes);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                return null;
            var plainBytes = new byte[outBlob.cbData];
            try
            {
                Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        finally
        {
            FreeAllocBlob(ref inBlob);
            FreeAllocBlob(ref entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static DataBlob AllocBlob(byte[] data)
    {
        var ptr = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, ptr, data.Length);
        return new DataBlob { cbData = data.Length, pbData = ptr };
    }

    private static void FreeAllocBlob(ref DataBlob blob)
    {
        if (blob.pbData == IntPtr.Zero) return;
        Marshal.FreeHGlobal(blob.pbData);
        blob.pbData = IntPtr.Zero;
        blob.cbData = 0;
    }
}
