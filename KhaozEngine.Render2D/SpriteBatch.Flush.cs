using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render2D;

public sealed partial class SpriteBatch
{
    private bool _batchActive;

    /// <summary>
    /// Submits and clears all queued draws while leaving the current batch open and reusable. The active
    /// transform, sampler, blend mode, texture-grouping mode, and scissor remain in effect. This is an ordering
    /// boundary for scoping <see cref="GroupByTexture"/> to part of a Begin/End pass.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// There is no active batch. Call a <c>Begin</c> overload before flushing, and do not flush after
    /// <see cref="End"/> until the next <c>Begin</c>.
    /// </exception>
    public void Flush()
    {
        if (!_batchActive)
            throw new InvalidOperationException("SpriteBatch.Flush requires an active Begin/End batch.");
        FlushCore();
    }

    /// <summary>
    /// Flush the current batch and close it. A failure before the first draw keeps the queued work and the open batch,
    /// so the call can be repeated. A failure of the native canvas after it drops the work and closes the batch.
    /// </summary>
    public void End()
    {
        try { FlushCore(); }
        catch
        {
            _batchActive = _runs.RunCount != 0 || _canvas is { Count: > 0 };
            throw;
        }
        _batchActive = false;
    }

    /// <summary>
    /// Draw the accumulated runs (in submission order) and clear them, keeping the current transform and
    /// scissor. Used by <see cref="End"/> and by the scissor calls so a clip can be applied mid-batch
    /// without a <see cref="Begin(KhaozEngine.Render2D.Camera2D, KhaozEngine.Render2D.SamplerMode)"/> that would reset the design-viewport transform.
    /// </summary>
    void FlushCore()
    {
        CancelMotion();
        _canvas?.Close();
        if (_canvas is { Count: > 0 } canvas)
        {
            FlushCanvas(canvas);
            return;
        }

        var f = _gd.Factory;

        // All accumulated vertices across every run, in submission order. Size the one persistent buffer for
        // the whole frame. No per-run List<V> to sum (see QuadRunBuilder), just the one backing list's length.
        Span<V> allVerts = _runs.AllItems;
        int totalCount = allVerts.Length;
        if (totalCount == 0) { _runs.Reset(); return; }

        // A dedicated buffer for THIS flush so a prior flush's pending Draw isn't overwritten.
        IGpuBuffer vb = AcquireFlushBuffer((uint)totalCount * VertexSizeBytes);
        _stats.Flushes++;   // a flush that actually issues draws (totalCount > 0)

        IReadOnlyList<object>? groups = _groupByTexture ? _runs.GroupKeysInFirstSeenOrder() : null;
        // One device write per flush, ahead of every bind, so a refused upload leaves the list as it was.
        _gd.UpdateBuffer(vb, 0, groups == null ? (ReadOnlySpan<V>)allVerts : _runs.ItemsInGroupOrder());
        _stats.AddSpriteUpload((long)totalCount * VertexSizeBytes);   // vertex bytes counted at upload

        if (groups == null) FlushInSubmissionOrder(f, vb);
        else FlushGrouped(f, vb, groups);

        _runs.Reset();
    }

    // Default path: one draw call per submission-order run, so painter's order across textures is preserved
    // exactly (byte-identical to before texture-grouping existed).
    void FlushInSubmissionOrder(IGpuResourceFactory f, IGpuBuffer vb)
    {
        uint vertexStart = 0;
        foreach (var (key, _, count) in _runs.Runs)
        {
            if (count == 0) continue;
            DrawSpriteRun(f, vb, key, (uint)count, vertexStart);
            vertexStart += (uint)count;
        }
    }

    // GroupByTexture path: one draw call per distinct key, over the group-ordered vertices FlushCore uploaded.
    // Preserves order within a group, not between groups (see the GroupByTexture doc).
    void FlushGrouped(IGpuResourceFactory f, IGpuBuffer vb, IReadOnlyList<object> keys)
    {
        IReadOnlyList<(object Key, int Start, int Count)> runs = _runs.Runs;
        uint vertexStart = 0;
        foreach (object key in keys)
        {
            uint groupCount = 0;
            foreach (int idx in _runs.RunIndicesForGroup(key)) groupCount += (uint)runs[idx].Count;
            if (groupCount == 0) continue;
            ResolveKey(key, out IGpuTexture tex, out IGpuPipeline pipeline);
            _texLastUsedFrame[tex] = _frame;
            // A texture switch on a real bind change, same rule as the submission-order path. Each merged
            // group issues ONE draw for all its runs, so it counts as a single draw call.
            if (!ReferenceEquals(tex, _lastBoundTex)) { _stats.TextureSwitches++; _lastBoundTex = tex; }
            _cl.SetPipeline(pipeline);
            _stats.DrawCalls++;
            BindAndDraw(f, key, tex, vb, groupCount, vertexStart);
            vertexStart += groupCount;
        }
    }

}
