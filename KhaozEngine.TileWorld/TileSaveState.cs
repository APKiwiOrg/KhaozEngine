using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileFolderId(ulong Volume, ulong Low, ulong High)
{
    internal TileFolderId(khaoz_tiles_folder_id folder) : this(folder.volume, folder.file_id_low, folder.file_id_high) { }
}

internal sealed class TileSavedManifest(
    khaoz_tiles_file_revision revision, TileManifestRows? rows, TileFileHandle? file = null, ulong at = 0)
{
    internal khaoz_tiles_file_revision Revision { get; } = revision;
    internal TileManifestRows? Rows { get; } = rows;
    internal TileFileHandle? File { get; } = file;
    internal ulong At { get; } = at;

    internal string? Hash
    {
        get
        {
            var value = Revision;
            return value.state == (uint)khaoz_tiles_file_revision_state.KHAOZ_TILES_REVISION_PRESENT
                ? Convert.ToHexStringLower(value.digest.bytes) : null;
        }
    }
}

internal sealed record TileSaveBaseline(TileSavedManifest Known, TileSavedManifest? Attempted = null);

internal readonly record struct TileSaveDestination(string Directory, string Path, TileFolderId Folder,
    TileSaveBaseline? Baseline, bool AtHome, bool ReplacedFolder, bool Force, bool Replace);

internal sealed class TileSaveState
{
    private readonly ImmutableDictionary<string, TileFolderId> _paths;
    private readonly ImmutableDictionary<TileFolderId, TileSaveBaseline> _folders;

    private TileSaveState(TileFolderId? home, ulong savedAt, ImmutableDictionary<string, TileFolderId> paths,
        ImmutableDictionary<TileFolderId, TileSaveBaseline> folders) =>
        (Home, SavedAt, _paths, _folders) = (home, savedAt, paths, folders);

    internal static TileSaveState Empty { get; } = new(null, 0,
        ImmutableDictionary.Create<string, TileFolderId>(StringComparer.Ordinal),
        ImmutableDictionary<TileFolderId, TileSaveBaseline>.Empty);

    internal TileFolderId? Home { get; }
    internal ulong SavedAt { get; }
    internal TileSaveBaseline? HomeBaseline => Home is { } home ? _folders[home] : null;

    internal static TileSaveState Opened(string absoluteDirectory, TileFolderId folder, TileSavedManifest manifest) =>
        new(folder, manifest.At, Empty._paths.Add(Key(absoluteDirectory), folder),
            Empty._folders.Add(folder, new(manifest)));

    internal TileSaveDestination Destination(string directory, string absoluteDirectory, TileFolderId folder,
        bool force, bool replace)
    {
        string path = Key(absoluteDirectory);
        TileFolderId expected = _paths.GetValueOrDefault(path, folder);
        bool atHome = Home is null || Home == expected || Home == folder;
        return new(directory, path, folder, _folders.GetValueOrDefault(expected), atHome, expected != folder, force, replace);
    }

    internal (TileSaveState Committed, TileSaveState Uncertain) Prepare(
        TileSaveDestination destination, TileSavedManifest previous, TileSavedManifest next)
    {
        var paths = _paths.SetItem(destination.Path, destination.Folder);
        var committed = new TileSaveState(destination.AtHome ? destination.Folder : Home,
            destination.AtHome ? next.At : SavedAt, paths, _folders.SetItem(destination.Folder, new(next)));
        var uncertain = new TileSaveState(destination.AtHome && Home.HasValue ? destination.Folder : Home, SavedAt, paths,
            _folders.SetItem(destination.Folder, new(previous, next)));
        return (committed, uncertain);
    }

    private static string Key(string absoluteDirectory) => Path.TrimEndingDirectorySeparator(absoluteDirectory);
}
