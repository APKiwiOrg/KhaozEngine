namespace KhaozEngine.Gpu;

/// <summary>Why a pipeline diagnostic could not supply a value.</summary>
public enum GpuDiagnosticAvailabilityReason
{
    /// <summary>The requested value is available.</summary>
    None = 0,
    /// <summary>The backend has no native diagnostic implementation.</summary>
    BackendUnavailable = 1,
    /// <summary>The frozen device settings did not request capture.</summary>
    NotRequested = 2,
    /// <summary>The opened device lacks the requested diagnostic feature.</summary>
    DeviceUnsupported = 3,
    /// <summary>The pipeline was created without the requested capture.</summary>
    CaptureMissing = 4,
    /// <summary>The diagnostic source could not provide valid data.</summary>
    QueryFailed = 5,
    /// <summary>The value exceeds a caller-supplied read limit.</summary>
    LimitExceeded = 6,
}
