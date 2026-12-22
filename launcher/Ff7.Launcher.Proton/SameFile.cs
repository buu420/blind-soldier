using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FF7_Launcher.Proton;

/// <summary>
/// Whether two paths name the same file. Under Proton one file has several names: the mod
/// manager's wrapper passes Z:\mnt\...\FFVII_LAUNCHER.exe while Proton runs the game from its
/// S: drive for the Steam library. Wine reports the Linux device and inode as the volume serial
/// number and file index, so comparing those is reliable there and on Windows alike.
/// </summary>
internal static class SameFile
{
    internal static bool Check(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            if (string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase))
            {
                return File.Exists(left);
            }
        }
        catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException)
        {
            return false;
        }

        return Identify(left, out FileIdentity a) && Identify(right, out FileIdentity b) &&
            a.VolumeSerialNumber == b.VolumeSerialNumber &&
            a.FileIndexHigh == b.FileIndexHigh && a.FileIndexLow == b.FileIndexLow;
    }

    private static bool Identify(string path, out FileIdentity identity)
    {
        identity = default(FileIdentity);
        using (SafeFileHandle handle = CreateFileW(path, 0, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
        {
            return !handle.IsInvalid && GetFileInformationByHandle(handle, out identity);
        }
    }

    private const uint ShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileIdentity information);
}
