using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.MapEditor;

/// <summary>The line over the status strip that says why no window shows the map, now or in the game.</summary>
public partial class MapEditorScene
{
    static readonly Color NoticeText = new(1f, 0.78f, 0.45f, 1f);
    string _roofNotice = "";

    /// <summary>A refused view first, until one is accepted again, then what the last save found.</summary>
    internal string NoticeLine() => string.Join("  |  ", new[] { ViewNotice(), _roofNotice }.Where(part => part.Length > 0));

    string ViewNotice() => _viewport?.NativeRefusal is not { } refusal ? ""
        : refusal.RoofPlacementId is { } roof ? MapEditorStrings.Resolve(MapEditorStrings.ViewRefusedRoof, roof, refusal.RoofAssetId)
        : MapEditorStrings.Resolve(MapEditorStrings.ViewRefused, refusal.Findings.FirstOrDefault() ?? refusal.Status.ToString());

    /// <summary>The render policy belongs to the game and can change without the map, so a bad roof never refuses the save.</summary>
    string RoofNotice()
    {
        if (_document.Doc.ResolverIdentity is null) return "";
        var report = MapRoofReport.Of(_document.Doc, _options.DocumentPath!, _options.NativeRenderHost, _options.NativeStyleId, _viewport?.NativeContext?.Closure);
        string bad = report.Findings is not [var first, ..] ? ""
            : MapEditorStrings.Resolve(first.Fault == MapRoofFault.Animated ? MapEditorStrings.RoofsAnimated : MapEditorStrings.RoofsMissing,
                report.Findings.Count, first.PlacementId, first.AssetId);
        string missed = report.State switch
        {
            MapRoofCheckState.NoRenderPolicy => MapEditorStrings.Resolve(MapEditorStrings.RoofsNoPolicy),
            MapRoofCheckState.Failed => MapEditorStrings.Resolve(MapEditorStrings.RoofsUnchecked, report.Failure),
            _ => "",
        };
        return string.Join(" ", new[] { bad, missed }.Where(part => part.Length > 0));
    }

    void DrawNotice(SpriteBatch batch, SpriteFont font, ChromeLayout layout)
    {
        string notice = NoticeLine();
        if (notice.Length == 0) return;
        var strip = new Rect(layout.Viewport.X, layout.Status.Y - StatusHeight, layout.Viewport.Width, StatusHeight);
        FillPanel(batch, strip, StatusBackground);
        batch.DrawString(font, TruncateStatusLine(notice, strip.Width, s => font.Measure(s).X),
            new Vector2(MathF.Floor(strip.X + StatusTextInset), MathF.Floor(strip.Y + (StatusHeight - font.LineHeight) * 0.5f)), NoticeText);
    }
}
