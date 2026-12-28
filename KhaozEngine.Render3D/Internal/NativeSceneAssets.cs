using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal enum NativeResourceGap
{
    None,
    ManagedRenderer,
    StaleMesh,
    Texture,
}

internal readonly record struct NativeMeshResource(ulong Token, NativeResourceGap Gap, bool ExtendedMaterial = false);

internal sealed partial class NativeSceneAssets(NativeRendererHandle renderer)
{
    readonly Dictionary<int, TextureAsset> _textures = new();
    readonly Dictionary<MeshHandle, MeshAsset> _meshes = new();

    sealed class TextureAsset(ulong token, uint levels)
    {
        internal ulong Token { get; } = token;
        internal uint Levels { get; } = levels;
        internal int References { get; set; }
        internal bool Unloaded { get; set; }
        internal SceneUploadLease? Lease { get; set; }
    }

    readonly record struct MeshAsset(ulong Mesh, ulong Material, TextureAsset?[] Textures, NativeResourceGap Gap,
        bool ExtendedMaterial = false, bool WaterDomain = false);

    // Ground is the slot of a ground material, or null for a mesh with maps.
    internal readonly record struct MeshUpload(GroundUploadStreams Streams, ushort[]? Indices16, GpuIndexFormat Format,
        Scene3D.SurfaceMaps Maps, NativeResourceGap Gap, GroundSlot? Ground = null, TileGroundProgram Program = default,
        NativeStagedMesh? Staged = null)
    {
        internal bool BindsMaterial => Maps.Albedo.IsValid || UsesExtendedMaterial(Maps);
    }

    internal static bool UsesExtendedMaterial(in Scene3D.SurfaceMaps maps) => maps.Normal.IsValid || maps.Roughness.IsValid ||
        maps.Emissive.IsValid || maps.EmissiveFactor != Vector3.Zero;

    internal static uint TextureKey(int slot) => checked((uint)slot + 1);

    internal void LoadTexture(int slot, byte[] rgba, int width, int height, uint levels)
    {
        _textures.EnsureCapacity(_textures.Count + 1);
        ulong token = renderer.CreateTexture(TextureKey(slot), rgba.AsSpan(0, checked(width * height * 4)), width, height, levels);
        try { _textures.Add(slot, new TextureAsset(token, levels)); }
        catch { renderer.ReleaseAsset(token); throw; }
    }

    internal int LiveTextureCount => _textures.Count;

    internal ulong TextureToken(int slot) => _textures.TryGetValue(slot, out var texture) ? texture.Token : 0;

    internal uint TextureLevels(int slot) => _textures.TryGetValue(slot, out var texture) ? texture.Levels : 0;

    internal void Publish(MeshHandle handle, in MeshUpload upload, float alphaCutoff, GpuRetireQueue retired)
    {
        _meshes.EnsureCapacity(_meshes.Count + 1);
        _meshes.Add(handle, BuildMesh(handle, in upload, alphaCutoff, retired));
    }

    MeshAsset BuildMesh(MeshHandle handle, in MeshUpload upload, float alphaCutoff, GpuRetireQueue retired)
    {
        if (upload.Gap != NativeResourceGap.None) return new(0, 0, [], upload.Gap);
        if (upload.Ground is { } ground) return BuildGroundMesh(handle, in upload, ground);
        bool extended = UsesExtendedMaterial(upload.Maps);
        if (!TryResolveMaps(upload.Maps, out var textures)) return new(0, 0, [], NativeResourceGap.Texture, extended);
        if (upload.Staged is { } staged)
            return PublishStaged(staged, MeshKey(handle), textures, upload.Maps.EmissiveFactor, alphaCutoff, retired) with
            { ExtendedMaterial = extended };
        ulong material = CreateMaterial(textures, upload.Maps.EmissiveFactor, alphaCutoff);
        try
        {
            ulong mesh = renderer.CreateMesh(MeshKey(handle), material, upload.Streams.Vertices, upload.Streams.OutlineNormals,
                upload.Format, IndexBytes(in upload));
            KeepTextures(textures);
            return new(mesh, material, textures, NativeResourceGap.None, extended);
        }
        catch
        {
            retired.Retire(new AssetRetirement(renderer, material));
            throw;
        }
    }

    static ReadOnlySpan<byte> IndexBytes(in MeshUpload upload) => upload.Indices16 is null
        ? MemoryMarshal.AsBytes(upload.Streams.Indices.AsSpan())
        : MemoryMarshal.AsBytes(upload.Indices16.AsSpan());

    bool TryResolveMaps(in Scene3D.SurfaceMaps maps, out TextureAsset?[] textures)
    {
        textures = [];
        TextureAsset? albedo = null, normal = null, roughness = null, emissive = null;
        if ((maps.Albedo.IsValid && !_textures.TryGetValue(maps.Albedo.ListIndex, out albedo)) ||
            (maps.Normal.IsValid && !_textures.TryGetValue(maps.Normal.ListIndex, out normal)) ||
            (maps.Roughness.IsValid && !_textures.TryGetValue(maps.Roughness.ListIndex, out roughness)) ||
            (maps.Emissive.IsValid && !_textures.TryGetValue(maps.Emissive.ListIndex, out emissive)))
            return false;
        if ((albedo ?? normal ?? roughness ?? emissive) is not null)
            textures = [albedo, normal, roughness, emissive];
        return true;
    }

    ulong CreateMaterial(TextureAsset?[] textures, Vector3 emissiveFactor, float alphaCutoff) => textures.Length == 0
        ? renderer.CreateMaterial(0, alphaCutoff, factor: emissiveFactor)
        : renderer.CreateMaterial(textures[0]?.Token ?? 0, alphaCutoff, textures[1]?.Token ?? 0,
            textures[2]?.Token ?? 0, textures[3]?.Token ?? 0, emissiveFactor);

    static void KeepTextures(TextureAsset?[] textures)
    {
        foreach (var texture in textures)
            if (texture is not null) texture.References++;
    }

    void DropTextures(TextureAsset?[] textures, GpuRetireQueue retire)
    {
        foreach (var texture in textures)
            if (texture is not null && --texture.References == 0 && texture.Unloaded)
                retire.Retire(new TextureRetirement(renderer, texture));
    }

    static bool HasUnloadedTexture(TextureAsset?[] textures)
    {
        foreach (var texture in textures)
            if (texture is { Unloaded: true }) return true;
        return false;
    }

    internal NativeMeshResource MeshResource(MeshHandle handle)
    {
        if (!_meshes.TryGetValue(handle, out var resource)) return new(0, NativeResourceGap.StaleMesh);
        return HasUnloadedTexture(resource.Textures)
            ? new(0, NativeResourceGap.Texture, resource.ExtendedMaterial)
            : new(resource.Mesh, resource.Gap, resource.ExtendedMaterial);
    }

    internal void UnpublishMesh(MeshHandle handle)
    {
        if (_meshes.TryGetValue(handle, out var asset) && asset.Mesh != 0)
            renderer.UnpublishMesh(asset.Mesh);
    }

    internal void RetireMesh(MeshHandle handle, GpuRetireQueue retire)
    {
        if (!_meshes.Remove(handle, out var asset) || asset.Mesh == 0) return;
        retire.Retire(new AssetRetirement(renderer, asset.Mesh, asset.Material));
        DropTextures(asset.Textures, retire);
    }

    /// <summary>Unloads the texture of a slot if this renderer holds it, and settles the lease once it is destroyed.</summary>
    internal bool RetireTexture(int slot, GpuRetireQueue retire, SceneUploadLease? lease = null)
    {
        if (!_textures.TryGetValue(slot, out var texture)) return false;
        renderer.UnpublishTexture(texture.Token);
        _textures.Remove(slot);
        texture.Unloaded = true;
        texture.Lease = lease;
        if (texture.References == 0)
            retire.Retire(new TextureRetirement(renderer, texture));
        return true;
    }

    internal void ApplyAnisotropy(int effective, GpuRetireQueue retire)
    {
        ulong old = renderer.SetMaterialAnisotropy(effective);
        if (old != 0) retire.Retire(new AssetRetirement(renderer, old));
    }

    readonly record struct GradeLook(ColorGradeLut? Look, ulong Key, ulong Token, Exception? Failure);

    GradeLook _recordedGrade, _preparedGrade;

    internal Exception? ColorGradeFailure => _recordedGrade.Failure;

    // The recorded look keeps its atlas and failure until another view records, as the managed post chain does at render.
    internal void PrepareGradeLook(ulong key, ColorGradeLut? look, GpuRetireQueue retire)
    {
        bool repeated = key == _preparedGrade.Key && ReferenceEquals(look, _preparedGrade.Look);
        // Managed first builds a look while rendering, so a build failure that no record published is tried again.
        if (repeated && (_preparedGrade.Failure is null || _preparedGrade == _recordedGrade)) return;
        if (_preparedGrade.Token != _recordedGrade.Token) RetireGradeLook(_preparedGrade.Token, retire);
        // Equal samples share one key, so another look object with the recorded samples keeps the recorded atlas.
        if (key == _recordedGrade.Key && (ReferenceEquals(look, _recordedGrade.Look) || _recordedGrade.Token != 0))
        {
            _preparedGrade = _recordedGrade with { Look = look };
            return;
        }
        _preparedGrade = new(look, key, 0, null);
        if (look is null) return;
        try
        {
            ulong token = renderer.CreateGradeLook(key, ColorGradeTonemap.PackAtlas(look.Samples));
            _preparedGrade = _preparedGrade with { Token = token };
        }
        catch (Exception error)
        {
            _preparedGrade = _preparedGrade with { Failure = error };
            _unreported.Add(GradeFailure(error));
        }
    }

    internal void CommitGradeLook(GpuRetireQueue retire)
    {
        if (_recordedGrade.Token != _preparedGrade.Token) RetireGradeLook(_recordedGrade.Token, retire);
        _recordedGrade = _preparedGrade;
    }

    internal void ObserveGradeFailure(GpuRetireQueue retire)
    {
        ulong token = _recordedGrade.Token;
        if (token == 0 || renderer.ReadRecordedGradeFailure() is not { } failure) return;
        _preparedGrade = _recordedGrade = _recordedGrade with { Token = 0, Failure = failure };
        RetireGradeLook(token, retire);
        Report(GradeFailure(failure));
    }

    void RetireGradeLook(ulong token, GpuRetireQueue retire)
    {
        if (token == 0) return;
        renderer.UnpublishGradeLook(token);
        retire.Retire(new AssetRetirement(renderer, token));
    }

    static string GradeFailure(Exception failure) => $"Could not prepare the colour grade. {failure.Message}";

    internal bool ReadGradeAtlas(Span<byte> destination)
    {
        if (_preparedGrade.Token == 0) return false;
        renderer.ReadGradeAtlas(_preparedGrade.Token, destination);
        return true;
    }

    internal void Clear()
    {
        TakeUnsettledLeases();
        _meshes.Clear();
        _grounds.Clear();
        _skins.Clear();
        _textures.Clear();
        _recordedGrade = _preparedGrade = default;
        ClearOptics();
        _bathymetry.Clear();
        _spectrum.Clear();
        _interiorField.Clear();
    }

    sealed class AssetRetirement(NativeRendererHandle owner, ulong token, ulong material = 0) : IDisposable
    {
        public void Dispose()
        {
            owner.ReleaseAsset(token);
            owner.ReleaseAsset(material);
        }
    }
}
