using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DayZUM.V5.Services;

/// <summary>Protects secrets for the current Windows user using DPAPI.</summary>
public static class DpapiSecretProtector
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Length; public IntPtr Data; }

    [DllImport("Crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("Crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("Kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    public static string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return "";
        var inputBytes = Encoding.UTF8.GetBytes(plainText);
        var input = MakeBlob(inputBytes);
        try
        {
            if (!CryptProtectData(ref input, "DayZ Ultimate Manager V5", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var bytes = new byte[output.Length];
                Marshal.Copy(output.Data, bytes, 0, output.Length);
                return Convert.ToBase64String(bytes);
            }
            finally { FreeLocalBlob(output); }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(inputBytes);
            FreeBlob(input);
        }
    }

    public static string Unprotect(string protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText)) return "";
        var protectedBytes = Convert.FromBase64String(protectedText);
        var input = MakeBlob(protectedBytes);
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var bytes = new byte[output.Length];
                Marshal.Copy(output.Data, bytes, 0, output.Length);
                try { return Encoding.UTF8.GetString(bytes); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            }
            finally { FreeLocalBlob(output); }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(protectedBytes);
            FreeBlob(input);
        }
    }

    private static DataBlob MakeBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { Length = bytes.Length, Data = ptr };
    }

    private static void FreeBlob(DataBlob blob)
    {
        if (blob.Data == IntPtr.Zero) return;
        try { ZeroMemory(blob); }
        finally { Marshal.FreeHGlobal(blob.Data); }
    }

    private static void FreeLocalBlob(DataBlob blob)
    {
        if (blob.Data == IntPtr.Zero) return;
        try { ZeroMemory(blob); }
        finally { LocalFree(blob.Data); }
    }

    private static void ZeroMemory(DataBlob blob)
    {
        if (blob.Length <= 0) return;
        var zeros = new byte[blob.Length];
        Marshal.Copy(zeros, 0, blob.Data, blob.Length);
    }
}
