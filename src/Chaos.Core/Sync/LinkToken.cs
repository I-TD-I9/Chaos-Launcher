using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Chaos.Sync;

public static class LinkToken
{
    public const string FileName = "link.bin";

    static readonly byte[] Entropy = "Chaos Launcher link"u8.ToArray();

    public static string? Read(string folder, string name = FileName)
    {
        try
        {
            byte[] sealedBytes = File.ReadAllBytes(Path.Combine(folder, name));
            string token = Encoding.ASCII.GetString(Unprotect(sealedBytes));
            return token.Length > 0 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? token : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
    }

    public static void Write(string folder, string token, string name = FileName)
    {
        Directory.CreateDirectory(folder);
        LauncherFiles.Replace(Path.Combine(folder, name), Protect(Encoding.ASCII.GetBytes(token)));
    }

    public static void Forget(string folder, string name = FileName) => LauncherFiles.TryDelete(Path.Combine(folder, name));

    internal static byte[] Protect(byte[] plain) => Crypt(plain, protect: true);

    internal static byte[] Unprotect(byte[] sealedBytes) => Crypt(sealedBytes, protect: false);

    const int UiForbidden = 0x1;

    static byte[] Crypt(byte[] data, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        var salt = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var inBlob = new Blob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var saltBlob = new Blob { Size = Entropy.Length, Data = salt.AddrOfPinnedObject() };
            bool done = protect
                ? CryptProtectData(ref inBlob, null, ref saltBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref saltBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output);
            if (!done)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
                LocalFree(output.Data);
            input.Free();
            salt.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptProtectData(ref Blob data, string? description, ref Blob entropy, IntPtr reserved,
                                        IntPtr prompt, int flags, ref Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref Blob data, IntPtr description, ref Blob entropy, IntPtr reserved,
                                          IntPtr prompt, int flags, ref Blob output);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
}
