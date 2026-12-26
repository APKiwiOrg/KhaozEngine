using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

/// <summary>The way of a message to the system, on the offscreen driver, which never opens a box.</summary>
public sealed class SystemMessageBoxTests
{
    const string Title = "Spiel \u00e4", Text = "Treiber zu alt.\n\n/tmp/\u65e5.log";

    [NativeTheory]
    [InlineData("message-box", "khaoz_native_platform_fixture")]
    [InlineData("message-box-without-desktop", "khaoz_native_platform_fixture")]
    [InlineData("message-box-without-library", null)]
    [InlineData("message-box-without-library", "khaoz_native_stale_abi_fixture")]
    public Task Native_message_box_carries_its_text_or_says_why_not(string scenario, string? library) =>
        RunOnStockHost(scenario, library);

    internal static void Replay(string scenario)
    {
        var shown = new List<(string, string)>();
        void Show(string title, string text) => SystemMessageBox.ShowError(title, text, (_, _) => Assert.Fail("The library did load."));

        switch (scenario)
        {
            case "message-box":
                using (CreateWindow("message box replay"))
                {
                    MessageBoxReply reply = (_, title, text) => { shown.Add((title, text)); return 1; };
                    Assert.Equal(1, ReplaceMessageBox(reply));
                    Show(Title, Text);
                    GC.KeepAlive(reply);
                }
                break;
            case "message-box-without-desktop":
                Assert.Throws<InvalidOperationException>(() => Show(Title, Text));
                return;
            default:
                Assert.Throws<NativeLibraryUnavailableException>(() => SystemMessageBox.ShowError(Title, Text, null));
                SystemMessageBox.ShowError(Title, Text, (title, text) => shown.Add((title, text)));
                break;
        }
        Assert.Equal((Title, Text), Assert.Single(shown));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int MessageBoxReply(uint flags, [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport("khaoz_platform_replay", EntryPoint = "ke_platform_fixture_message_box", CallingConvention = CallingConvention.Cdecl)]
    static extern int ReplaceMessageBox(MessageBoxReply reply);
}
