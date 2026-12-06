using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace KhaozEngine.Gpu;

/// <summary>A compiled compute program with its arithmetic policy, bindings and workgroup dimensions.</summary>
public sealed class GpuComputeProgram
{
    internal GpuComputeProgram(string id, string variant, GpuShaderStageCode compute,
        IEnumerable<GpuShaderBinding> bindings, uint x, uint y, uint z, bool preciseMath = false)
    {
        Id = id;
        Variant = variant;
        PreciseMath = preciseMath;
        Compute = compute;
        Bindings = bindings.OrderBy(b => b.Set).ThenBy(b => b.Binding).ToImmutableArray();
        (ThreadGroupSizeX, ThreadGroupSizeY, ThreadGroupSizeZ) = (x, y, z);
    }

    /// <summary>The program id.</summary>
    public string Id { get; }

    /// <summary>The variant name, empty for the default variant.</summary>
    public string Variant { get; }

    /// <summary>Whether the compute stage compiles with precise arithmetic.</summary>
    public bool PreciseMath { get; }

    /// <summary>The compute stage.</summary>
    public GpuShaderStageCode Compute { get; }

    /// <summary>The bindings, sorted by set then binding.</summary>
    public IReadOnlyList<GpuShaderBinding> Bindings { get; }

    /// <summary>The number of invocations per workgroup along X.</summary>
    public uint ThreadGroupSizeX { get; }

    /// <summary>The number of invocations per workgroup along Y.</summary>
    public uint ThreadGroupSizeY { get; }

    /// <summary>The number of invocations per workgroup along Z.</summary>
    public uint ThreadGroupSizeZ { get; }
}
