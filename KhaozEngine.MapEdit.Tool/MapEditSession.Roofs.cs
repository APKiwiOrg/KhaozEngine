using System.Linq;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Render3D;

namespace KhaozEngine.MapEdit;

public sealed partial class MapEditSession
{
    ValidateResult WithRoofsLocked(ValidateResult result, MapAssetClosure? verified)
    {
        var report = MapRoofReport.Of(_doc!, _storagePath ?? _path!, NativeRenderHost, verified: verified);
        return result with
        {
            Valid = result.Valid && report.Findings.Count == 0 && report.State != MapRoofCheckState.Failed,
            RoofCheck = report.State,
            RoofErrors = report.Findings.Select(f => f.Message).ToArray(),
            RoofsUnchecked = report.Unchecked,
        };
    }

    /// <summary>A written map stays written. The render policy belongs to the game and can change without the map.</summary>
    SaveResult WithRoofWarningsLocked(SaveResult result)
    {
        var report = MapRoofReport.Of(_doc!, _storagePath ?? _path!, NativeRenderHost, verified: _nativeAssets);
        return result with
        {
            RoofCheck = report.State,
            Warnings = report.Findings.Select(f => f.Message).Concat(report.Unchecked is { } missed ? [missed] : []).ToArray(),
        };
    }
}
