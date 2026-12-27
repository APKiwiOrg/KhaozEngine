using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D
{
    public sealed partial class Scene3D
    {
        bool _disposalComplete;
        bool _pointShadowOwnersReleased;
        internal bool DisposalSafeForDependants { get; private set; }
        public void Dispose()
        {
            _nativeRenderer?.Dispose();
            _nativeRenderer?.Assets.RetireLeases(_retired);
            // Drain in-flight GPU work before destroying anything because uploads or draws may still be queued on
            // the device's async submission thread (Mesa lavapipe can segfault on destroyed resources).
            DisposeShadowReconfiguration();
            DisposeSceneResources();
            if (_disposalComplete) return;
            DisposalSafeForDependants = false;
            var disposal = new ResourceDisposal();
            bool drained = disposal.Release("drain", _gd.WaitForIdle);
            if (!drained) disposal.ThrowIfFailed();
            // Optical fields retire into the queue before it flushes. Sharing the stage keeps later ordinals stable.
            // A retirement.<n> failure is therefore either the optical field invalidation or the queue flush.
            if (!disposal.Release("retirement", () => { _water?.Optics.Dispose(); DisposeCoverage(); _retired.Dispose(); })) disposal.ThrowIfFailed();
            DisposalSafeForDependants = true;
            _disposalComplete = true;
            bool Release(string kind, Action? release) => disposal.Release(kind, release);
            DisposeFoliage(disposal);
            Release("post", () => _post?.Dispose());
            Release("lines", () => _lines?.Dispose());
            Release("depthLines", () => _depthLines?.Dispose());
            Release("fills", () => _fills?.Dispose());
            Release("billboards", () => _billboards?.Dispose());
            Release("transitions", () => _transitions?.Dispose());
            Release("texBillboards", () => _texBillboards?.Dispose());
            Release("beams", () => _beams?.Dispose());
            Release("trails", () => _trails?.Dispose());
            Release("decalRenderer", () => _decalRenderer?.Dispose());
            Release("particleRenderer", () => _particleRenderer?.Dispose());
            Release("distortionRenderer", () => _distortionRenderer?.Dispose());
            Release("sky", () => _sky?.Dispose());
            Release("starfield", () => _starfield?.Dispose());
            Release("water", () =>
            {
                try { _water?.Dispose(drained); }
                finally
                {
                    try { _waterColumnColor?.Dispose(); }
                    finally { _waterCaustics?.Dispose(); }
                }
            });
            Release("overlayMeshes", () => _overlayMeshes?.Dispose());
            Release("silhouettes", () => _silhouettes?.Dispose());
            Release("targetOutlines", () => _targetOutlines?.Dispose());
            Release("res", () => _res?.Dispose());
            // Match the external shadow receivers defined by CollectLiveMaterialSets.
            bool shadowReceiversReleased = true;
            foreach (var m in _meshes)
                if (m is { } mesh)
                {
                    Release("meshVb", () => mesh.Vb?.Dispose());
                    Release("meshOutlineNormalVb", () => mesh.OutlineNormalVb?.Dispose());
                    Release("meshIb", () => mesh.Ib?.Dispose());
                    shadowReceiversReleased &= Release("meshMaterialSet", () => mesh.MaterialSet?.Dispose());
                    Release("meshOutlineMaterialSet", () => mesh.OutlineMaterialSet?.Dispose());
                    Release("meshShadowCutoutSet", () => mesh.ShadowCutoutSet?.Dispose());
                }
            foreach (var m in _skinnedMeshes)
                if (m is { IsView: true } view)
                {
                    Release("viewIb", () => view.Ib?.Dispose());
                    if (view.OwnedViewVertexBuffer is { } buffer) Release("viewVb", buffer.Dispose);
                }
                else if (m is { } e)
                {
                    Release("eVb", () => e.Vb?.Dispose());
                    Release("eIb", () => e.Ib?.Dispose());
                    shadowReceiversReleased &= Release("eMaterialSet", () => e.MaterialSet?.Dispose());
                    shadowReceiversReleased &= Release("eSkinnedMaterialSet", () => e.SkinnedMaterialSet?.Dispose());
                    Release("eOutlineMaterialSet", () => e.OutlineMaterialSet?.Dispose());
                }
            _pendingSkinnedViewReleases.Clear();   // their owned buffers went with the entries above
            _skinnedLiveViews.Clear();
            foreach (var set in _texBillboardSets) Release("texturedBillboardSet", () => set?.Dispose());
            _texBillboardSets.Clear();
            // Per-mesh sets name these scene-loaded maps and owned material parameter buffers. Ground bundles own
            // their maps separately.
            if (shadowReceiversReleased)
            {
                List<SceneUploadLease> leases = DisposeMaterialResidency(disposal);
                foreach (var texture in _textures) Release("texture", () => texture?.Dispose());
                _textures.Clear();
                // A resident texture an admitted upload created was destroyed with the list just now, which is the
                // destruction its upload's reservation waits for.
                foreach (SceneUploadLease lease in leases) Release("materialLease", lease.Settle);
            }
            shadowReceiversReleased &= DisposeSplatMaterials(disposal);
            shadowReceiversReleased &= DisposeTileGroundMaterials(disposal);
            DisposeModelWithInteriorCutBorrowers(disposal, shadowReceiversReleased);
            DisposeMotionVectorsView(disposal);
            DisposePointShadowResources(disposal, shadowReceiversReleased);
            DisposeTemporalResolve(disposal);
            if (_pointShadowOwnersReleased) Release("atmosphere", () => _atmosphere?.Dispose());
            disposal.ThrowIfFailed();
        }
    }
}
