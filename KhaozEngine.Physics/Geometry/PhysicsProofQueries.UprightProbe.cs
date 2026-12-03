namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    /// <summary>Checks the bounded upright-probe domain shared by feature and neighborhood proofs.</summary>
    internal static bool UprightProbe(CapsuleShape probe, Pose pose, float band) =>
        pose.Orientation.X == 0 && pose.Orientation.Z == 0 &&
        probe.Radius is >= 0.01f and <= 2f && probe.Length is >= 0 and <= 8f && band is >= 0 and <= 0.01f;
}
