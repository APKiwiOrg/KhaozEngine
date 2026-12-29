using System.Linq;

namespace KhaozEngine.TileWorld;

public static partial class TileWorldFile
{
    // Every default is written out, so a saved block reads the same without knowing this engine's defaults.
    internal static TileWorldClearanceDto ClearanceToDto(TileClearanceSettings s) => new()
    {
        MeshRoot = s.MeshRoot,
        CellSize = s.CellSize,
        WaiverTag = s.WaiverTag,
        Rules = s.Rules.Select(r => new TileClearanceRuleDto
        {
            Name = r.Name,
            SubjectTags = r.SubjectTags.ToList(),
            ObstacleTags = r.ObstacleTags.ToList(),
            Tolerance = r.Tolerance,
        }).ToList(),
    };
}
