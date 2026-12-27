using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    readonly StagedInteriorField _interiorField = new(renderer);

    // A null field is staged too, so the texture goes after the next recorded view as the managed one does.
    internal void PrepareInteriorField(InteriorHeightField? field, GpuRetireQueue retire)
    {
        ulong key = InteriorFieldKey(field);
        if (!_interiorField.Misses(key, retire)) return;
        _interiorField.Load(key, field is null ? 0 : renderer.CreateInteriorField(key, field.Window.Cells, field.Texels.Span));
    }

    /// <summary>Names a field alike in every scene and for both renderers. Zero is no field.</summary>
    internal static ulong InteriorFieldKey(InteriorHeightField? field) => field is null ? 0 : (ulong)field.Version;

    internal void CommitInteriorField(GpuRetireQueue retire) => _interiorField.Commit(retire);

    internal bool ReadInteriorField(Span<byte> destination) => _interiorField.Read(destination);

    sealed class StagedInteriorField(NativeRendererHandle renderer) : StagedField(renderer)
    {
        protected override void Unpublish(ulong token) => Renderer.UnpublishInteriorField(token);
        protected override void Read(ulong token, Span<byte> destination) => Renderer.ReadInteriorField(token, destination);
    }
}
