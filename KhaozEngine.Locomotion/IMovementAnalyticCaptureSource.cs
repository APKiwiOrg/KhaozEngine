namespace KhaozEngine.Locomotion;

/// <summary>Supplies the complete authored identity candidates for an authenticated installed face.</summary>
public interface IMovementAnalyticCaptureSource
{
    /// <summary>Visits the authoritative key or a complete set of possible keys for the installed owner and feature address.</summary>
    MovementAvailability VisitCaptureCandidates(MovementSupportKey installedOwner, int feature,
        MovementAnalyticSupportCandidateVisitor visitor);
}
