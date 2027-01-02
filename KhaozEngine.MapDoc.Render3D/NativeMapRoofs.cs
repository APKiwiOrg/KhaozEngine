using System;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>The sole emitter of registered roof parts. Concealment changes channels and never resources.</summary>
public static class NativeMapRoofs
{
    public static void Record(MapRenderPlan plan, MapFrameState frame, IMapDrawSink sink)
    {
        ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(sink);
        plan.Update(frame);
        RecordEvaluated(plan, frame, sink);
    }
    // Rooms decide only whether a roof shows, and preparing them can cost more than the ground of a window.
    internal static MapRoofEvaluationBuffer? Prepare(MapScopedScene scene, MapSceneAdmission admission)
    {
        if (scene.CapturedBuildingIntent.Roofs.Count == 0) return null;
        var result = MapRoofEvaluationBuffer.Prepare(scene, admission);
        return result.Buffer ?? throw new MapSceneSourceException(result.Status, result.Detail ?? "Roof preparation refused.", result.Capacity);
    }
    // The composite evaluates once before any pass emits a frame.
    internal static void RecordEvaluated(MapRenderPlan plan, MapFrameState frame, IMapDrawSink sink) =>
        plan.Inventory.Placements.RecordRoofs(frame, plan.RoofEvaluation, plan.RoofIndices, sink);
}
