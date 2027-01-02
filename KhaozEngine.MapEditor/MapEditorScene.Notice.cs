using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.MapEditor;

/// <summary>The lines over the status strip that say why no window shows the map, now or in the game.</summary>
public partial class MapEditorScene
{
    static readonly Color NoticeText = new(1f, 0.78f, 0.45f, 1f);
    IReadOnlyList<string> _roofNotice = [];

    /// <summary>A refused view until one of the newest map is accepted, then what the last save found. Each has its own line, so none pushes another out.</summary>
    internal IReadOnlyList<string> NoticeLines() => _viewport?.NativeRefusal is not { } refusal ? _roofNotice
        : [refusal.RoofPlacementId is { } roof ? MapEditorStrings.Resolve(MapEditorStrings.ViewRefusedRoof, MapRoofFinding.Shown(roof), MapRoofFinding.Shown(refusal.RoofAssetId ?? ""))
            : refusal.Capacity is { } limit ? MapEditorStrings.Resolve(MapEditorStrings.ViewRefusedLimit, MathF.Round(_viewport.NativeRefusalPlace.X), MathF.Round(_viewport.NativeRefusalPlace.Z),
                limit.LimitName, limit.Requested, limit.Allowance)
            : MapEditorStrings.Resolve(MapEditorStrings.ViewRefused, refusal.Findings.FirstOrDefault() ?? refusal.Status.ToString()), .. _roofNotice];

    /// <summary>The render policy belongs to the game and can change without the map, so a bad roof never refuses the save.</summary>
    IReadOnlyList<string> RoofNotice()
    {
        if (_document.Doc.ResolverIdentity is null) return [];
        var report = MapRoofReport.Of(_document.Doc, _options.DocumentPath!, _options.NativeRenderHost, _options.NativeStyleId, _viewport?.NativeContext?.Closure);
        var lines = new List<string>();
        if (report.Findings is [var first, ..])
            lines.Add(MapEditorStrings.Resolve(first.Fault == MapRoofFault.Animated ? MapEditorStrings.RoofsAnimated : MapEditorStrings.RoofsMissing,
                report.Findings.Count, MapRoofFinding.Shown(first.PlacementId), MapRoofFinding.Shown(first.AssetId ?? "")));
        if (report.State == MapRoofCheckState.NoRenderPolicy) lines.Add(MapEditorStrings.Resolve(MapEditorStrings.RoofsNoPolicy));
        if (report.State == MapRoofCheckState.Failed) lines.Add(MapEditorStrings.Resolve(MapEditorStrings.RoofsUnchecked, report.Failure));
        return lines;
    }

    void DrawNotice(SpriteBatch batch, SpriteFont font, ChromeLayout layout)
    {
        var lines = NoticeLines();
        if (lines.Count == 0) return;
        var strip = new Rect(layout.Viewport.X, layout.Status.Y - StatusHeight * lines.Count, layout.Viewport.Width, StatusHeight * lines.Count);
        FillPanel(batch, strip, StatusBackground);
        for (int i = 0; i < lines.Count; i++)
            batch.DrawString(font, TruncateStatusLine(lines[i], strip.Width, s => font.Measure(s).X), new Vector2(MathF.Floor(strip.X + StatusTextInset),
                MathF.Floor(strip.Y + StatusHeight * i + (StatusHeight - font.LineHeight) * 0.5f)), NoticeText);
    }
}
