using System;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    Scene3D ManagedOnly([CallerMemberName] string member = "") =>
        _nativeRenderer is null ? this : throw new InvalidOperationException(
            $"Scene3D.{member} requires the managed renderer.");
}
