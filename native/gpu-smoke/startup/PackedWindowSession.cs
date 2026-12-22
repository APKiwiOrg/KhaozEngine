#if PACKED_GPU_WINDOW
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Smoke.GpuStartup;

internal sealed partial record PackedWindowSession(string? Launch, int SessionId, string? SessionType,
    string? Display, string? WaylandDisplay, string? WaylandRuntime, string? WaylandSocket, string? IcdManifest)
{
    internal static PackedWindowSession Read(AppWindow window)
    {
        using var process = Process.GetCurrentProcess();
        int sessionId = OperatingSystem.IsWindows() ? process.SessionId
            : OperatingSystem.IsMacOS() ? DarwinSession(0) : LinuxSession(0);
        var display = window.WindowHandleKind == GpuWindowKind.X11
            ? Marshal.PtrToStringUTF8(XDisplayString(window.SilkWindow.Native!.X11!.Value.Display))
            : Environment.GetEnvironmentVariable("DISPLAY");
        var socket = window.WindowHandleKind == GpuWindowKind.Wayland
            ? ReadWaylandSocket(window.SilkWindow.Native!.Wayland!.Value.Display) : null;
        return new(Environment.GetEnvironmentVariable("KE_PACKED_WINDOW_LAUNCH"), sessionId,
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), display,
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), socket,
            Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "KE_PACKED_WINDOW_ICD" : "VK_DRIVER_FILES"));
    }

    static unsafe string ReadWaylandSocket(nint display)
    {
        const int familyBytes = sizeof(ushort);
        Span<byte> address = stackalloc byte[familyBytes + 108];
        uint length = (uint)address.Length;
        fixed (byte* buffer = address)
        {
            if (GetPeerName(WaylandDisplayFd(display), buffer, &length) != 0 || length <= familyBytes || length > address.Length)
                throw new IOException("The Wayland connection did not report its compositor socket.");
        }
        return Encoding.UTF8.GetString(address[familyBytes..(int)length].TrimEnd((byte)0));
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XDisplayString(nint display);

    [LibraryImport("libwayland-client.so.0", EntryPoint = "wl_display_get_fd")]
    private static partial int WaylandDisplayFd(nint display);

    [LibraryImport("libc.so.6", EntryPoint = "getpeername")]
    private static unsafe partial int GetPeerName(int socket, byte* address, uint* length);

    [LibraryImport("libc.so.6", EntryPoint = "getsid")]
    private static partial int LinuxSession(int process);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getsid")]
    private static partial int DarwinSession(int process);
}

internal sealed record PackedLinuxVulkan(PackedImage Loader, PackedImage Driver, PackedImage Validation)
{
    internal static PackedLinuxVulkan Read()
    {
        using var process = Process.GetCurrentProcess();
        var files = process.Modules.Cast<ProcessModule>().Select(module => module.FileName).Distinct().ToArray();
        return new(ReadImage(files.Single(path => Path.GetFileName(path).StartsWith("libvulkan.so.1.", StringComparison.Ordinal))),
            ReadImage(files.Single(path => Path.GetFileName(path) == "libvulkan_lvp.so")),
            ReadImage(files.Single(path => Path.GetFileName(path) == "libVkLayer_khronos_validation.so")));
    }

    static PackedImage ReadImage(string path)
    {
        using var image = File.OpenRead(path);
        return new(path, Convert.ToHexStringLower(SHA256.HashData(image)));
    }
}
#endif
