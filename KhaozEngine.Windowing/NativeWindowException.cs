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
    /// <summary><c>KE_WINDOW_PROVIDER</c> holds a value that names no window host.</summary>
    UnknownProvider,
}

/// <summary>Why the native library could not host a window.</summary>
public enum NativeWindowBackendStatus { UnsupportedRid, LoadFailed, MissingExport, AbiMismatch }

/// <summary>The native library problem behind a refused window, with its runtime and ABI identifiers.</summary>
public readonly record struct NativeWindowBackendFailure(
    NativeWindowBackendStatus Status, string RuntimeIdentifier, uint ExpectedAbi, uint? ActualAbi);

/// <summary>A refusal from the window host choice or from the native window provider.</summary>
public sealed class NativeWindowException : InvalidOperationException
{
    public WindowPlatformFailureReason Reason { get; }

    /// <summary>The library or export failure behind <see cref="WindowPlatformFailureReason.BackendUnavailable"/>, otherwise null.</summary>
    public NativeWindowBackendFailure? BackendFailure { get; }

    /// <summary>The value behind <see cref="WindowPlatformFailureReason.UnknownProvider"/> as it was given, otherwise null.</summary>
    public string? RequestedProvider { get; internal init; }

    internal NativeWindowException(WindowPlatformFailureReason reason, string message, Exception? inner = null)
        : base(message, inner) => Reason = reason;

    internal NativeWindowException(NativeWindowBackendFailure failure, string message, Exception inner)
        : this(WindowPlatformFailureReason.BackendUnavailable, message, inner) => BackendFailure = failure;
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
