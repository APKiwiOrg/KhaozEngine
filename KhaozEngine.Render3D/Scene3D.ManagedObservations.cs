using System;
using System.Linq;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal bool HasManagedRenderResourcesForTests =>
        _res is not null || _model is not null || _post is not null || _atmosphere is not null || _water is not null
        || _targetOutlines is not null || _motionHistory is not null || _temporalHistory.TargetsAllocated
        || _temporalResolve is not null || _temporalPost is not null || _laterRenderPost is not null
        || _motionVectorsView is not null || _managedFramePacket is not null
        || _pointShadowAtlas is not null || _pointShadowTransientAtlas is not null || _pointShadows is not null
        || _waterColumnColor is not null || _waterCaustics is not null || _coverageBatch is not null
        || _foliagePointStreams.Count != 0
        || _meshes.Any(mesh => mesh?.Vb is not null || mesh?.MaterialSet is not null)
        || _skinnedMeshes.Any(mesh => mesh?.Vb is not null || mesh?.MaterialSet is not null)
        || _textures.Any(texture => texture is not null)
        || _splatMaterials.Any(material => material is not null) || _tileGroundMaterials.Any(material => material is not null)
        || _foliageBatches.Any(batch => batch.Buffer is not null || batch.AnchorBuffer is not null);

    Scene3D ManagedOnly([CallerMemberName] string member = "") =>
        _nativeRenderer is null ? this : throw new InvalidOperationException(
            $"Scene3D.{member} requires the managed renderer.");
}
