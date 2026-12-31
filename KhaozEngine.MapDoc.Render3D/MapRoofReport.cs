using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>The bad roof names of a whole map. <see cref="Unchecked"/> says what was not checked and why, or is null.</summary>
public sealed record MapRoofReport(IReadOnlyList<MapRoofFinding> Findings, string? Unchecked)
{
    public const string NoPolicy = "Animated objects were not checked, because no render policy is set.";

    /// <summary>Checks a native document. Only the render policy of <paramref name="host"/> knows which assets are animated.</summary>
    public static MapRoofReport Of(MapDocument document, string documentPath, IMapNativeRenderHost? host, string styleId = "")
    {
        ArgumentNullException.ThrowIfNull(document); ArgumentNullException.ThrowIfNull(documentPath);
        if (document.BuildingIntent is not { Roofs.Count: > 0 } && document.Prefabs?.Instances.Any(i => !i.Removed) != true) return new([], null);
        string missed = NoPolicy;
        if (host is not null)
            try
            {
                var context = host.Resolve(document, documentPath, styleId);
                return new(MapRoofCheck.Find(context.Source, context.RenderPolicy.AnimatedAssets), null);
            }
            catch (Exception error) when (Expected(error)) { missed = "Animated objects were not checked. " + error.Message; }
        try
        {
            var form = MapDocumentFile.DetectForm(documentPath);
            var closure = MapAssetClosure.Load(document.NativeAssets, new MapStorageGuardedAssetSource(Path.GetFullPath(documentPath), form));
            using var documents = form == MapDocumentForm.Tiled && document.Tiles?.IsPartial == true
                ? MapDocumentSource.OpenTiled(documentPath) : MapDocumentSource.FromDocument(document);
            var captured = MapSceneSource.Capture(documents, closure);
            return captured.Source is { } source ? new(MapRoofCheck.Find(source, null), missed)
                : new([], "Roof names were not checked, because the map cannot be captured: " + captured.Status);
        }
        catch (Exception error) when (Expected(error)) { return new([], "Roof names were not checked. " + error.Message); }
    }

    static bool Expected(Exception error) => error is MapDocumentException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException;
}
