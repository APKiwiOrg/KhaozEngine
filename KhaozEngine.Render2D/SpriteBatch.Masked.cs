using System.Collections.Generic;
using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render2D;

public sealed partial class SpriteBatch
{
    readonly GpuOutputDescription _maskedOutput;
    readonly GpuVertexLayoutDescription _maskedVertexLayout;
    MaskedSpriteBatchResources? _maskedResources;
    Action<object>? _forgetMaskedKey;
    Action<IGpuResourceSet>? _retireMaskedSet;

    /// <summary>SpriteBatchMaskedTestRig observes lazy ownership and cleanup using an opaque owner identity.</summary>
    internal object? MaskedResourceIdentityForTests => _maskedResources is { } owner
        ? TestObservationIdentity.For(owner) : null;

    /// <summary>SpriteBatchMaskedVertexTests observes pending keys as opaque identities, never mutable cache entries.</summary>
    internal IReadOnlyList<(object Key, int Start, int Count)> RunsForTests =>
        new List<(object Key, int Start, int Count)>(_runs.Runs)
            .ConvertAll(run => (TestObservationIdentity.For(run.Key), run.Start, run.Count)).AsReadOnly();

    /// <summary>SpriteBatchMaskedTestRig checks that eviction forgets the selected grouping key.</summary>
    internal bool HasGroupForTests(object key) => _runs.HasGroupForTests(key);

    /// <summary>SpriteBatchMaskedTestRig observes retained grouping order after key eviction.</summary>
    internal IReadOnlyList<object> GroupOrderForTests => _runs.GroupOrderForTests;

    /// <summary>SpriteBatchMaskedTestRig exercises failure cleanup through the actual lazy construction path.</summary>
    internal void EnsureMaskedResourcesForTests() => EnsureMaskedResources();

    /// <summary>SpriteBatchMaskedBatchTests checks the selected masked pipeline without borrowing it.</summary>
    internal bool IsMaskedPipelineForTests(BlendMode blend, IGpuPipeline? pipeline) =>
        _maskedResources is { } owner && ReferenceEquals(owner.PipelineFor(blend), pipeline);

    internal int CachedMaskedSetCount => _maskedResources?.CachedSetCount ?? 0;

    /// <summary>
    /// Draw a flat tinted sprite through an independent alpha mask. <paramref name="destRect"/> is
    /// (x, y, width, height) in the current pass's authoring space. <paramref name="srcUV"/> and
    /// <paramref name="maskUV"/> each contain independent normalized (u0, v0, u1, v1) endpoints,
    /// which may be reversed. The source uses the current Begin sampler. The mask defaults to Linear.
    /// Source and tint are straight alpha. Only mask alpha contributes coverage, sampled with
    /// <paramref name="maskSampler"/>. Mask RGB is ignored. Both textures remain owned by the caller.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Vector4 destRect, Vector4 srcUV, Texture2D mask,
        Vector4 maskUV, Color color, SamplerMode maskSampler = SamplerMode.Linear) =>
        DrawMasked(tex, destRect, srcUV, mask, maskUV, color, color, maskSampler);

    /// <summary>
    /// Draw a sprite with a vertical RGBA tint gradient through an independent alpha mask.
    /// <paramref name="destRect"/> is (x, y, width, height) in the current pass's authoring space.
    /// <paramref name="srcUV"/> and <paramref name="maskUV"/> each contain independent normalized
    /// (u0, v0, u1, v1) endpoints, which may be reversed. The source uses the current Begin sampler.
    /// The mask uses <paramref name="maskSampler"/>, defaulting to Linear independently of the source.
    /// Source and tints are straight alpha. Mask RGB is ignored. Mask alpha multiplies the tinted
    /// source alpha once, before the current blend equation. Both textures remain owned by the caller.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Vector4 destRect, Vector4 srcUV, Texture2D mask,
        Vector4 maskUV, Color top, Color bottom, SamplerMode maskSampler = SamplerMode.Linear)
    {
        ArgumentNullException.ThrowIfNull(tex);
        ArgumentNullException.ThrowIfNull(mask);
        CancelMotion();
        var key = EnsureMaskedResources().KeyFor(tex.Handle, _sampler, mask.Handle,
            Resolve(maskSampler), _blend, _frame);
        float x = destRect.X, y = destRect.Y, w = destRect.Z, h = destRect.W;
        Vector4 topTint = top, bottomTint = bottom;
        V tl = new V
        {
            Pos = new Vector2(x, y),
            Uv = new Vector2(srcUV.X, srcUV.Y),
            Color = topTint,
            Local = new Vector2(maskUV.X, maskUV.Y),
            Shape = Vector4.Zero,
            Mode = Vector2.Zero
        };
        V tr = new V
        {
            Pos = new Vector2(x + w, y),
            Uv = new Vector2(srcUV.Z, srcUV.Y),
            Color = topTint,
            Local = new Vector2(maskUV.Z, maskUV.Y),
            Shape = Vector4.Zero,
            Mode = Vector2.Zero
        };
        V br = new V
        {
            Pos = new Vector2(x + w, y + h),
            Uv = new Vector2(srcUV.Z, srcUV.W),
            Color = bottomTint,
            Local = new Vector2(maskUV.Z, maskUV.W),
            Shape = Vector4.Zero,
            Mode = Vector2.Zero
        };
        V bl = new V
        {
            Pos = new Vector2(x, y + h),
            Uv = new Vector2(srcUV.X, srcUV.W),
            Color = bottomTint,
            Local = new Vector2(maskUV.X, maskUV.W),
            Shape = Vector4.Zero,
            Mode = Vector2.Zero
        };
        _runs.Add(key, tl); _runs.Add(key, tr); _runs.Add(key, br);
        _runs.Add(key, tl); _runs.Add(key, br); _runs.Add(key, bl);
        _stats.Quads++;
    }

    /// <summary>
    /// Draw a flat tinted sprite using the complete source and mask regions (0, 0, 1, 1).
    /// The source uses the current Begin sampler. The mask uses <paramref name="maskSampler"/>,
    /// defaulting to Linear. Source and tint are straight alpha. Mask RGB is ignored and mask alpha
    /// supplies coverage. Both textures remain owned by the caller.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Vector4 destRect, Texture2D mask, Color color,
        SamplerMode maskSampler = SamplerMode.Linear) =>
        DrawMasked(tex, destRect, new Vector4(0, 0, 1, 1), mask, new Vector4(0, 0, 1, 1), color, maskSampler);

    /// <summary>
    /// Draw a flat tinted masked sprite with a typed destination. Only the destination is converted.
    /// <paramref name="srcUV"/> and <paramref name="maskUV"/> are independent normalized
    /// (u0, v0, u1, v1) endpoints and may be reversed. The source uses the current Begin sampler.
    /// The mask uses <paramref name="maskSampler"/>, defaulting to Linear. Source and tint are straight
    /// alpha. Mask RGB is ignored and mask alpha supplies coverage. Both textures remain caller-owned.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Rect destRect, Vector4 srcUV, Texture2D mask,
        Vector4 maskUV, Color color, SamplerMode maskSampler = SamplerMode.Linear) =>
        DrawMasked(tex, new Vector4(destRect.X, destRect.Y, destRect.Width, destRect.Height),
            srcUV, mask, maskUV, color, maskSampler);

    /// <summary>
    /// Draw a masked sprite with a vertical RGBA tint gradient and typed destination.
    /// Only the destination is converted. <paramref name="srcUV"/> and <paramref name="maskUV"/>
    /// are independent normalized (u0, v0, u1, v1) endpoints and may be reversed. The source uses the
    /// current Begin sampler. The mask uses <paramref name="maskSampler"/>, defaulting to Linear.
    /// Source and tints are straight alpha. Mask RGB is ignored and mask alpha supplies coverage.
    /// Both textures remain owned by the caller.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Rect destRect, Vector4 srcUV, Texture2D mask,
        Vector4 maskUV, Color top, Color bottom, SamplerMode maskSampler = SamplerMode.Linear) =>
        DrawMasked(tex, new Vector4(destRect.X, destRect.Y, destRect.Width, destRect.Height),
            srcUV, mask, maskUV, top, bottom, maskSampler);

    /// <summary>
    /// Draw a flat tinted masked sprite with a typed destination and complete source and mask regions
    /// (0, 0, 1, 1). The source uses the current Begin sampler. The mask uses
    /// <paramref name="maskSampler"/>, defaulting to Linear. Source and tint are straight alpha.
    /// Mask RGB is ignored and mask alpha supplies coverage. Both textures remain owned by the caller.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="tex"/> or <paramref name="mask"/> is null.</exception>
    public void DrawMasked(Texture2D tex, Rect destRect, Texture2D mask, Color color,
        SamplerMode maskSampler = SamplerMode.Linear) =>
        DrawMasked(tex, new Vector4(destRect.X, destRect.Y, destRect.Width, destRect.Height), mask, color, maskSampler);

    private bool TryResolveMaskedKey(object key, out IGpuTexture source, out IGpuPipeline pipeline)
    {
        if (key is MaskedSpriteBatchResources.RunKey masked)
        {
            source = masked.Source;
            pipeline = _maskedResources!.PipelineFor(masked.Blend);
            return true;
        }
        source = null!;
        pipeline = null!;
        return false;
    }

    private bool TryBindMaskedAndDraw(object key, IGpuBuffer vb, uint vertexCount, uint vertexStart)
    {
        if (key is not MaskedSpriteBatchResources.RunKey masked) return false;
        _cl.SetGraphicsResourceSet(0, _maskedResources!.SetFor(masked, _frame));
        _cl.SetGraphicsResourceSet(1, _vpSet, _vpDynamicOffset);
        _cl.SetVertexBuffer(0, vb);
        _cl.Draw(vertexCount, 1, vertexStart, 0);
        return true;
    }

    // A failed construction releases its own resources and leaves the ordinary path usable for a retry.
    private MaskedSpriteBatchResources EnsureMaskedResources()
    {
        if (_maskedResources == null)
        {
            var owner = new MaskedSpriteBatchResources(_gd, _maskedOutput, _vpLayout, _maskedVertexLayout);
            _forgetMaskedKey = _runs.ForgetGroup;
            _retireMaskedSet = _retire.Retire;
            _maskedResources = owner;
        }
        return _maskedResources;
    }

    private void EvictMaskedSets()
    {
        if (_maskedResources is not { } owner) return;
        _runs.Reset();
        owner.Evict(_frame, SetEvictAfterFrames, _forgetMaskedKey!, _retireMaskedSet!);
    }

    // The caller has already passed the GPU drain and retirement barrier.
    private void DisposeMaskedResources()
    {
        if (_maskedResources is not { } owner) return;
        _runs.Reset();
        try { owner.Dispose(_forgetMaskedKey); }
        finally
        {
            _maskedResources = null;
            _forgetMaskedKey = null;
            _retireMaskedSet = null;
        }
    }
}
