using System;

namespace KhaozEngine.Gpu;

/// <summary>Why a resource factory cannot create shaders from a compiled program.</summary>
public enum GpuCompiledShaderRefusal
{
    /// <summary>The factory does not implement compiled program creation.</summary>
    CompiledProgramsUnavailable,
}

/// <summary>A refusal to create shaders from a compiled program.</summary>
public sealed class GpuCompiledShaderUnsupportedException : NotSupportedException
{
    public GpuCompiledShaderUnsupportedException(GpuCompiledShaderRefusal reason, string programId, string variant, Type factoryType)
        : base($"{factoryType.Name} cannot create shaders from compiled program '{programId}'.")
    {
        Reason = reason;
        ProgramId = programId;
        Variant = variant;
        FactoryType = factoryType;
    }

    public GpuCompiledShaderRefusal Reason { get; }
    public string ProgramId { get; }
    /// <summary>The program variant, empty for the default variant.</summary>
    public string Variant { get; }
    public Type FactoryType { get; }
    /// <summary>The backend that refused the program, when known by the factory.</summary>
    public GpuBackendKind? Backend { get; init; }
    /// <summary>The factory operation that refused the program, when known.</summary>
    public string? Command { get; init; }
}
