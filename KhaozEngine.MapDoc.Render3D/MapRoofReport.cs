using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Whether the roof names of a map were compared with its animated assets, and why not.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MapRoofCheckState>))]
public enum MapRoofCheckState { Checked, NoRenderPolicy, Failed }

/// <summary>The bad roof names of a whole map, and what was not checked. Two reports are equal only with the same list of findings.</summary>
public sealed record MapRoofReport(MapRoofCheckState State, IReadOnlyList<MapRoofFinding> Findings, string? Unchecked)
{
    /// <summary>What went wrong when the state is <see cref="MapRoofCheckState.Failed"/>, or null.</summary>
    public string? Failure { get; init; }

    public const string NoPolicy = "Animated objects were not checked, because no render policy is set.";
    internal const int MostMessages = 100;

    /// <summary>A sentence for each finding, at most a hundred, and one that says how many more there are.</summary>
    public IReadOnlyList<string> Messages() =>
        [.. Findings.Take(MostMessages).Select(f => f.Message), .. Findings.Count > MostMessages ? [$"{Findings.Count - MostMessages} more roof names are bad."] : Array.Empty<string>()];

    /// <summary>Checks a native document and never throws for it or for the host. <paramref name="verified"/> saves reading the resources again.</summary>
    public static MapRoofReport Of(MapDocument document, string documentPath, IMapNativeRenderHost? host, string styleId = "", MapAssetClosure? verified = null)
    {
        ArgumentNullException.ThrowIfNull(document); ArgumentNullException.ThrowIfNull(documentPath);
        if (document.BuildingIntent is not { Roofs.Count: > 0 } && !MapRoofCheck.Standing(document).Any()) return new(MapRoofCheckState.Checked, [], null);
        try
        {
            var assets = verified is not null && Holds(verified, document) ? verified
                : MapAssetClosure.Load(document.NativeAssets, new MapStorageGuardedAssetSource(Path.GetFullPath(documentPath), MapDocumentFile.DetectForm(documentPath)));
            var objects = MapRoofCheck.Named(document, assets);
            // Without a standing object there is no asset to compare, so nothing the game says can matter.
            if (objects.Values.All(asset => asset is null)) return new(MapRoofCheckState.Checked, MapRoofCheck.Find(document, assets, objects, null), null);
            var policy = Policy(document, documentPath, host, styleId, out string? failure);
            var findings = MapRoofCheck.Find(document, assets, objects, policy?.AnimatedAssets);
            return policy is not null ? new(MapRoofCheckState.Checked, findings, null)
                : failure is null ? new(MapRoofCheckState.NoRenderPolicy, findings, NoPolicy)
                : new(MapRoofCheckState.Failed, findings, "Animated objects were not checked. " + failure) { Failure = failure };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return new(MapRoofCheckState.Failed, [], "Roof names were not checked. " + error.Message) { Failure = error.Message }; }
    }

    /// <summary>The host is code of the game and can refuse with anything.</summary>
    static MapRenderPolicy? Policy(MapDocument document, string documentPath, IMapNativeRenderHost? host, string styleId, out string? failure)
    {
        failure = null;
        try { return host?.ResolvePolicy(document, documentPath, styleId); }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.Message; return null; }
    }

    static bool Holds(MapAssetClosure closure, MapDocument document) =>
        closure.Roots.SequenceEqual(document.NativeAssets.OrderBy(asset => asset.Id, StringComparer.Ordinal));
}
