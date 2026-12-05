namespace KhaozEngine.Gpu;

/// <summary>Rules that refuse GpuRecordingState operations.</summary>
public enum GpuRecordingStateRefusal
{
    /// <summary>Refuses Begin while a command list is already recording.</summary>
    BeginWhileRecording,

    /// <summary>Refuses a command that requires an open recording.</summary>
    CommandOutsideRecording,

    /// <summary>Refuses End before a recording has begun or after a failed recording was abandoned.</summary>
    EndWithoutRecording,

    /// <summary>Refuses End when the recording is already sealed.</summary>
    RecordingAlreadySealed,

    /// <summary>Refuses submission of a command list without a sealed recording.</summary>
    SubmissionWithoutSeal,

    /// <summary>Refuses Draw or DrawIndexed without a graphics pipeline bound in the current recording.
    /// Carries Backend and Command, naming Draw or DrawIndexed.</summary>
    GraphicsPipelineNotBound,

    /// <summary>Refuses Dispatch without a compute pipeline bound in the current recording.
    /// Carries Backend and Command, naming Dispatch.</summary>
    ComputePipelineNotBound,

    /// <summary>Refuses a draw or dispatch when the pipeline requires a set at an unbound slot.</summary>
    ResourceSetNotBound,

    /// <summary>Refuses a draw or dispatch when a resource set layout differs from the pipeline layout at that slot.</summary>
    ResourceSetIncompatible,

    /// <summary>Refuses a draw when a vertex input slot required by the pipeline is unbound.</summary>
    VertexBufferNotBound,

    /// <summary>Refuses an indexed draw when no index buffer is bound.</summary>
    IndexBufferNotBound,

    /// <summary>Refuses a draw whose vertex or instance fetch exceeds the bound vertex stream.</summary>
    VertexFetchOutOfRange,

    /// <summary>Refuses same-thread device reentry or teardown from a sink when the target's validation delivery is busy.</summary>
    ValidationSinkReentry,

    /// <summary>Refuses flushing resource or vertex bindings without a native encoder.</summary>
    BindingEncoderMissing,

    /// <summary>Refuses flushing resource bindings without a pipeline binding table.</summary>
    BindingPipelineTableMissing,
}
