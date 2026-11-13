using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Moxzk.Desktop.Translation;

internal static class WindowsCredentials
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string? TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Read(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Write(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Delete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public static string? Get(string target)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("การเก็บ API key รองรับ Windows");
        if (!Read(target, 1, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == 1168) return null;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "อ่าน API key จาก Windows Credential Manager ไม่สำเร็จ");
        }
        try
        {
            var value = Marshal.PtrToStructure<Credential>(pointer);
            if (value.BlobSize > 2048 || value.BlobSize % 2 != 0) throw new InvalidDataException("API key ที่บันทึกไว้ไม่ถูกต้อง");
            return Marshal.PtrToStringUni(value.Blob, (int)value.BlobSize / 2);
        }
        finally { CredFree(pointer); }
    }

    public static void Set(string target, string? secret)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("การเก็บ API key รองรับ Windows");
        if (secret is null)
        {
            if (!Delete(target, 1, 0) && Marshal.GetLastWin32Error() != 1168)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "ลบ API key จาก Windows Credential Manager ไม่สำเร็จ");
            return;
        }
        var pointer = Marshal.StringToCoTaskMemUni(secret);
        try
        {
            var value = new Credential { Type = 1, TargetName = target, BlobSize = (uint)secret.Length * 2,
                Blob = pointer, Persist = 2, UserName = "Google Gemini API" };
            if (!Write(ref value, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "บันทึก API key ใน Windows Credential Manager ไม่สำเร็จ");
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(pointer); }
    }
}
