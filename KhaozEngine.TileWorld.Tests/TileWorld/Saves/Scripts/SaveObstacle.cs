using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Things in the way of a save.</summary>
internal static class SaveObstacle
{
    /// <summary>False for an administrator on Unix, who may write to every folder.</summary>
    public static bool CanCloseFolders => OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess;

    /// <summary>False where only an administrator can lock a single file.</summary>
    public static bool CanLockFiles => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>Puts a folder where a file has to go, in place of that file.</summary>
    public static void Folder(string path)
    {
        File.Delete(path);
        Directory.CreateDirectory(path);
    }

    /// <summary>No file directly in the folder can be made, replaced or deleted.</summary>
    public static IDisposable CloseFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            string[] files = Directory.GetFiles(folder);
            foreach (string file in files) File.SetAttributes(file, FileAttributes.ReadOnly);
            return new Undo(() => { foreach (string file in files) File.SetAttributes(file, FileAttributes.Normal); });
        }
        UnixFileMode open = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Undo(() => { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, open); });
    }

    /// <summary>One file cannot be replaced or deleted, while everything beside it can.</summary>
    public static IDisposable LockFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
            return new Undo(() => File.SetAttributes(path, FileAttributes.Normal));
        }
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        SetFlags(path, 2); // UF_IMMUTABLE
        return new Undo(() => { if (OperatingSystem.IsMacOS()) SetFlags(path, 0); });
    }

    /// <summary>Gives a file a second name, which keeps the old bytes when the first one gets another file.</summary>
    public static void SecondName(string path, string second)
    {
        if (OperatingSystem.IsWindows() ? !CreateHardLink(second, path, 0) : HardLink(path, second) != 0)
            throw new IOException($"no second name for a file, error {Marshal.GetLastPInvokeError()}");
    }

    [SupportedOSPlatform("macos")]
    static void SetFlags(string path, uint flags)
    {
        if (ChangeFlags(path, flags) != 0) throw new IOException($"chflags failed with {Marshal.GetLastPInvokeError()}");
    }

    [DllImport("libc", EntryPoint = "chflags", SetLastError = true)]
    static extern int ChangeFlags([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint flags);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    static extern int HardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string second);

    [DllImport("kernel32", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string second, string path, nint security);

    sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
