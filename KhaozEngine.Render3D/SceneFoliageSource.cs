using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Render3D;

public sealed class SceneFoliageModelBinding
{
    public string ModelId { get; }
    public IReadOnlyList<MeshHandle> Parts { get; }
    public FoliageMotionProfile Motion { get; }
    public bool CastShadows { get; }
    public SceneFoliageModelBinding(string modelId, IReadOnlyList<MeshHandle> parts, FoliageMotionProfile motion, bool castShadows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId); ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0 || parts.Any(p => p.Generation <= 0)) throw new ArgumentException("Foliage model needs published mesh parts.", nameof(parts));
        ModelId = modelId; Parts = Array.AsReadOnly(parts.ToArray()); Motion = motion; CastShadows = castShadows;
    }
}

public enum SceneFoliageTransformSpace { World, AnchorLocal }

public sealed class SceneFoliageSource
{
    readonly ReadOnlyMemory<Matrix4x4> _transforms;
    readonly ReadOnlyMemory<float> _ranks;
    readonly ReadOnlyMemory<int> _indices;
    public RenderAnchor Anchor { get; }
    public SceneFoliageTransformSpace TransformSpace { get; }
    public ReadOnlyMemory<Matrix4x4> WorldTransforms => _transforms.ToArray();
    public ReadOnlyMemory<float> Ranks => _ranks.ToArray();
    public ReadOnlyMemory<int> ModelIndices => _indices.ToArray();
    public IReadOnlyList<SceneFoliageModelBinding> Models { get; }
    internal ReadOnlySpan<Matrix4x4> BorrowTransforms => _transforms.Span;
    internal ReadOnlySpan<float> BorrowRanks => _ranks.Span;
    internal ReadOnlySpan<int> BorrowModelIndices => _indices.Span;

    internal SceneFoliageDescription Describe() => new(Anchor, _transforms, _ranks, _indices, Models, TransformSpace);

    public SceneFoliageSource(RenderAnchor anchor, ReadOnlyMemory<Matrix4x4> worldTransforms,
        ReadOnlyMemory<float> ranks, ReadOnlyMemory<int> modelIndices, IReadOnlyList<SceneFoliageModelBinding> models,
        SceneFoliageTransformSpace transformSpace = SceneFoliageTransformSpace.World)
    {
        ArgumentNullException.ThrowIfNull(models);
        float[] rankRows = ranks.ToArray(); int[] indexRows = modelIndices.ToArray();
        _transforms = worldTransforms.ToArray(); _ranks = rankRows; _indices = indexRows;
        Models = Array.AsReadOnly(models.ToArray()); Anchor = anchor; TransformSpace = transformSpace;
        if (!Enum.IsDefined(transformSpace)) throw new ArgumentOutOfRangeException(nameof(transformSpace));
        if (_transforms.Length != rankRows.Length || indexRows.Length != rankRows.Length ||
            Models.Any(m => m is null) || Models.Select(m => m.ModelId).Distinct(StringComparer.Ordinal).Count() != Models.Count ||
            indexRows.Any(i => i < 0 || i >= Models.Count) || rankRows.Any(r => !float.IsFinite(r) || r < 0 || r >= 1))
            throw new ArgumentException("Foliage rows require matching transforms, ranks and valid model indices.");
    }

    // Rows in their owner's memory. Measurement has validated them, and they must not change while they are read.
    internal static SceneFoliageSource Borrow(SceneFoliageDescription measured) => new(measured);
    SceneFoliageSource(SceneFoliageDescription measured)
    {
        _transforms = measured.Transforms; _ranks = measured.Ranks; _indices = measured.ModelIndices;
        Models = Array.AsReadOnly(measured.Models.ToArray()); Anchor = measured.Anchor; TransformSpace = measured.TransformSpace;
    }
}
