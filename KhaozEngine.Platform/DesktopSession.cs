using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Platform;

/// <summary>Tells whether this process runs where somebody can see a window.</summary>
internal static class DesktopSession
{
    const uint CallerSession = 0xFFFFFFFF;
    const uint HasGraphicAccess = 0x10;

    internal static bool IsPresent => CanShowWindows(HasGraphicSession(),
        Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? Environment.GetEnvironmentVariable("SDL_VIDEODRIVER"));

    /// <summary>False without a graphic session, or when SDL is told to use only drivers that draw nowhere.</summary>
    internal static bool CanShowWindows(bool graphicSession, string? videoDrivers)
    {
        if (!graphicSession || string.IsNullOrEmpty(videoDrivers)) return graphicSession;
        foreach (string driver in videoDrivers.Split(','))
        {
            if (!driver.Equals("offscreen", StringComparison.OrdinalIgnoreCase)
                && !driver.Equals("dummy", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static bool HasGraphicSession()
    {
        if (OperatingSystem.IsWindows()) return Environment.UserInteractive;
        if (!OperatingSystem.IsMacOS())
            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        try
        {
            return SessionGetInfo(CallerSession, out _, out uint attributes) == 0 && (attributes & HasGraphicAccess) != 0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    static extern int SessionGetInfo(uint session, out uint id, out uint attributes);
}
