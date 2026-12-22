using System;

namespace KhaozEngine.Windowing;

public enum WindowPlatformFailureReason
{
    BackendUnavailable,
    NoVideoDriver,
    NoDisplay,
    WrongOwner,
    StaleWindow,
    NoNativeHandles,
    OperationFailed,
    OperationInProgress,
    /// <summary>A GPU device still leases the window.</summary>
    WindowLeased,
}

/// <summary>A refusal from the selected native window provider.</summary>
public sealed class NativeWindowException : InvalidOperationException
{
    public WindowPlatformFailureReason Reason { get; }

    internal NativeWindowException(WindowPlatformFailureReason reason, string message, Exception? inner = null)
        : base(message, inner) => Reason = reason;
}

public enum NativeWindowHandleFailureReason
{
    NoNativeHandles,
}

/// <summary>The selected window cannot provide native presentation handles.</summary>
public sealed class NativeWindowHandleException : NotSupportedException
{
    public NativeWindowHandleFailureReason Reason => NativeWindowHandleFailureReason.NoNativeHandles;

    internal NativeWindowHandleException(string message) : base(message) { }
}
