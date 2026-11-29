namespace KhaozEngine.Gpu;

/// <summary>Why GpuStagingMap refused an operation.</summary>
public enum GpuStagingMapRefusal
{
    /// <summary>Refuses a map or mapped read while the staging resource is already mapped.</summary>
    AlreadyMapped,
    /// <summary>Refuses a fenced read map until its completion fence signals.</summary>
    CompletionNotSignaled,
    /// <summary>Refuses a staging write without mapped backing memory.</summary>
    MappingMissing,
    /// <summary>Refuses an unmap when no map is open.</summary>
    NotMapped,
    /// <summary>Refuses mapping or reading a resource without the required staging usage.</summary>
    StagingUsageRequired,
    /// <summary>Refuses a GPU operation that refers to an open staging map.</summary>
    UsedWhileMapped,
}
