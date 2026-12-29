using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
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

    internal static Func<GltfExternalFileRequest, string?> ModelFileRule(string contentRoot) =>
        request => ResolveModelFile(contentRoot, request.Model, request.Path);

    internal static string? ResolveModelFile(string contentRoot, string model, string path)
    {
        string directory = Path.GetDirectoryName(model)!;
        string reference = Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');
        try { return TileContentPath.Resolve(contentRoot, directory, reference); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe) { return null; }
        catch (TileWorldException ex) when (ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException($"External glTF file '{path}' was not found.", path, ex.InnerException);
        }
    }

    internal static string MeshReadError(string reference, TileWorldException refusal) =>
        refusal.InnerException is FileNotFoundException or DirectoryNotFoundException
            ? $"mesh '{TileRefusalDetails.Preview(reference)}' was not found."
            : $"mesh '{TileRefusalDetails.Preview(reference)}' could not be read. {TileRefusalDetails.Reason(refusal.InnerException)}";

    private static TileWorldException WithOption(TileWorldException cause) =>
        new(TileWorldRefusal.WorldFilePathUnsafe,
            $"{TileRefusalDetails.Location(cause.SourceName)}: use a relative content path with forward slashes within the root. For sibling content, start ke-tileedit with --content-root <directory>.",
            cause)
        { SourceName = cause.SourceName, Field = cause.Field };
}

internal sealed class TileEditClearanceMesh(string contentRoot, string meshRoot,
    Func<GltfExternalFileRequest, string?> allow) : ITileMeshGeometry
{
    private readonly GltfTileMeshGeometry _meshes = new(meshRoot, allow);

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
