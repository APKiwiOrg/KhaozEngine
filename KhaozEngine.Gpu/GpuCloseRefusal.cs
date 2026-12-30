namespace KhaozEngine.Gpu;

/// <summary>What a host must do when GPU close leaves the device or its window ownership in place.</summary>
public enum GpuCloseRefusal
{
    /// <summary>Process window events and retry once GPU or window-system work has progressed.</summary>
    WorkPending,
    /// <summary>Let the active device call finish, then retry.</summary>
    DeviceBusy,
    /// <summary>Retry on the window's owner thread.</summary>
    OwnerThreadRequired,
    /// <summary>Keep the borrowed window alive until the process ends because retry cannot release it.</summary>
    Unrecoverable,
}
