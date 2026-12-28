using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;

namespace KhaozEngine.TileEdit;

internal static class TileEditContentPaths
{
    internal static IReadOnlyList<string> Catalogs(string directory, string root, IReadOnlyList<string> references)
    {
        try { return TileWorldFiles.ResolveCatalogs(directory, root, references); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe) { throw WithOption(ex); }
    }

    internal static string Resolve(string contentRoot, string directory, string reference)
    {
        try { return TileContentPath.Resolve(contentRoot, directory, reference); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe) { throw WithOption(ex); }
    }

    internal static string MeshReadError(string reference, TileWorldException refusal) =>
        refusal.InnerException is FileNotFoundException or DirectoryNotFoundException
            ? $"mesh '{TileRefusalDetails.Preview(reference)}' was not found."
            : $"mesh '{TileRefusalDetails.Preview(reference)}' could not be read. {TileRefusalDetails.Preview(refusal.InnerException?.Message)}";

    private static TileWorldException WithOption(TileWorldException cause) =>
        new(TileWorldRefusal.WorldFilePathUnsafe,
            $"{TileRefusalDetails.Preview(cause.SourceName)}: use a relative content path with forward slashes within the root. For sibling content, start ke-tileedit with --content-root <directory>.",
            cause)
        { SourceName = cause.SourceName, Field = cause.Field };
}

internal sealed class TileEditClearanceMesh(string contentRoot, string meshRoot) : ITileMeshGeometry
{
    private readonly GltfTileMeshGeometry _meshes = new(meshRoot);

    public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
    {
        try { return _meshes.TryLoad(TileEditContentPaths.Resolve(contentRoot, meshRoot, meshRef), out mesh, out error); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe)
        {
            mesh = null;
            error = ex.Message;
            return false;
        }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.CatalogReadFailed)
        {
            mesh = null;
            error = TileEditContentPaths.MeshReadError(meshRef, ex);
            return false;
        }
    }
}
