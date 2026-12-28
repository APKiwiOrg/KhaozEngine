namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>Which code evaluates a pose.</summary>
internal enum AnimationEngine
{
    /// <summary>The C++ evaluator in the native library.</summary>
    Native,

    /// <summary>The C# loops with the runtime's acos and sin, for a process without the native library.</summary>
    Managed,

    /// <summary>The C# loops with the portable acos and sin, the bit-exact reference of the native code.</summary>
    Portable,
}
