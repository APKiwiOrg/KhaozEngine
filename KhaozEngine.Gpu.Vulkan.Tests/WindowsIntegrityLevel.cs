using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

/// <summary>The integrity level of this process, which decides whether the Vulkan loader reads its environment.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsIntegrityLevel
{
    const uint TokenQuery = 0x8, TokenAdjustDefault = 0x80, GroupIntegrity = 0x20;
    const int TokenIntegrityLevel = 25;

    /// <summary>Gives this process the level of a program that a player starts. It cannot be raised again.</summary>
    internal static unsafe void LowerToMedium()
    {
        using var process = Process.GetCurrentProcess();
        if (!OpenProcessToken(process.SafeHandle, TokenQuery | TokenAdjustDefault, out var token))
            throw new Win32Exception();
        using (token)
        {
            var medium = new SecurityIdentifier("S-1-16-8192");
            var bytes = new byte[medium.BinaryLength];
            medium.GetBinaryForm(bytes, 0);
            fixed (byte* sid = bytes)
            {
                var label = new MandatoryLabel { Sid = (nint)sid, Attributes = GroupIntegrity };
                if (!SetTokenInformation(token, TokenIntegrityLevel, in label, sizeof(MandatoryLabel) + bytes.Length))
                    throw new Win32Exception();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MandatoryLabel
    {
        public nint Sid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetTokenInformation(SafeAccessTokenHandle token, int kind, in MandatoryLabel label, int length);
}
