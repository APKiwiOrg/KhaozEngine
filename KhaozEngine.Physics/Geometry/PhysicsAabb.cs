using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>The lower and upper corners of an axis-aligned physics query volume.</summary>
internal readonly record struct PhysicsAabb(Vector3 Lower, Vector3 Upper);
