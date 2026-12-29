using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Render3D;

internal sealed unsafe class NativeGltfDocument : SafeHandle
{
    readonly ReadOnlyMemory<byte> model;
    readonly string identity;
    readonly string? entryId;
    readonly MemoryHandle modelPin;
    ReadOnlyMemory<byte>[] external = [];
    string[] paths = [];
    MemoryHandle[] externalPins = [];

    NativeGltfDocument(ReadOnlyMemory<byte> model, string identity, string? entryId) : base(0, ownsHandle: true)
    {
        this.model = model;
        this.identity = identity;
        this.entryId = entryId;
        modelPin = model.Pin();
    }

    public override bool IsInvalid => handle == 0;

    internal static NativeGltfDocument OpenPath(string path, string? entryId = null,
        Func<GltfExternalFileRequest, string?>? allow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string modelPath = System.IO.Path.GetFullPath(path);
        var bytes = GltfExternalFiles.Read(modelPath, path, KHAOZ_GLTF_MAX_FILE_BYTES);
        return Open(bytes, path, entryId, modelPath, allow);
    }

    internal static NativeGltfDocument OpenBytes(ReadOnlyMemory<byte> bytes, string identity,
        bool requireEmbeddedImages = false) => OpenOwned(Snapshot(bytes, identity), identity, requireEmbeddedImages);

    internal static byte[] Snapshot(ReadOnlyMemory<byte> bytes, string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        if (bytes.Length > KHAOZ_GLTF_MAX_FILE_BYTES)
            throw NativeGltfRefusals.Limit(identity, (uint)bytes.Length, KHAOZ_GLTF_MAX_FILE_BYTES);
        return bytes.ToArray();
    }

    internal static NativeGltfDocument OpenOwned(byte[] bytes, string identity, bool requireEmbeddedImages = false)
    {
        if (requireEmbeddedImages)
        {
            try { GltfByteImagePolicy.Validate(bytes, identity); }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw NativeGltfRefusals.Malformed(identity, error);
            }
        }
        return Open(bytes, identity);
    }

    static NativeGltfDocument Open(ReadOnlyMemory<byte> bytes, string identity, string? entryId = null,
        string? modelPath = null, Func<GltfExternalFileRequest, string?>? allow = null)
    {
        var document = new NativeGltfDocument(bytes, identity, entryId);
        try
        {
            khaoz_gltf_open_desc descriptor = new()
            {
                size = (uint)sizeof(khaoz_gltf_open_desc),
                version = KHAOZ_GLTF_DESCRIPTOR_VERSION,
                file = new() { bytes = (byte*)document.modelPin.Pointer, length = (uint)bytes.Length },
                flags = (uint)khaoz_gltf_open_flags.KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL
                    | (modelPath is null ? 0u : (uint)khaoz_gltf_open_flags.KHAOZ_GLTF_OPEN_FILES),
            };
            ulong token;
            khaoz_gltf_refusal refusal;
            GltfDecodeAdmission.EnterModelDecode();
            int status;
            try { status = khaoz_gltf_open(&descriptor, &token, &refusal); }
            catch (NativeLibraryUnavailableException ex)
            { throw ModelReaderUnavailable(NativeImageBackend.Failure(ex)); }
            catch (EntryPointNotFoundException)
            { throw ModelReaderUnavailable(NativeImageBackend.MissingExport()); }
            string? refusedPath = status == (int)KHAOZ_ERROR_INVALID_ARGUMENT && allow is not null
                ? GltfExternalPathDiagnostic.Read(bytes, refusal) : null;
            document.Check(status, refusal, refusedPath: refusedPath);
            document.SetHandle(unchecked((nint)token));
            if (modelPath is not null) document.LoadExternal(modelPath, allow);
            return document;
        }
        catch
        {
            if (document.IsInvalid) document.modelPin.Dispose();
            document.Dispose();
            throw;
        }
    }

    static ImageDecodeException ModelReaderUnavailable(NativeImageBackendFailure failure) =>
        new(ImageDecodeStatus.BackendUnavailable,
            $"Native glTF model reader unavailable ({failure.Status}) for {failure.RuntimeIdentifier}.", failure);

    void LoadExternal(string modelPath, Func<GltfExternalFileRequest, string?>? allow)
    {
        using var lease = Borrow();
        khaoz_gltf_request_counts counts;
        khaoz_gltf_refusal refusal;
        int status = khaoz_gltf_requests(lease.Token, null, 0, null, 0, &counts, &refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
        {
            Check(status, refusal);
            return;
        }
        var rows = new khaoz_gltf_request[counts.requests];
        var text = new byte[counts.text_bytes];
        fixed (khaoz_gltf_request* row = rows)
        fixed (byte* bytes = text)
            Check(khaoz_gltf_requests(lease.Token, row, counts.requests, bytes, counts.text_bytes, &counts, &refusal), refusal);

        external = new ReadOnlyMemory<byte>[rows.Length];
        externalPins = new MemoryHandle[rows.Length];
        paths = new string[rows.Length];
        var files = new khaoz_gltf_file[rows.Length];
        uint total = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var request = rows[i];
            string uri = DecodeText(text, request.uri);
            var (identityPath, openPath) = GltfExternalFiles.Resolve(identity, modelPath, DecodeText(text, request.path), uri, request.levels_up, allow);
            paths[i] = identityPath;
            external[i] = GltfExternalFiles.Read(openPath, identity, KHAOZ_GLTF_MAX_FILE_BYTES, KHAOZ_GLTF_MAX_EXTERNAL_BYTES, total);
            externalPins[i] = external[i].Pin();
            files[i] = new() { bytes = (byte*)externalPins[i].Pointer, length = (uint)external[i].Length };
            total += (uint)external[i].Length;
        }
        fixed (khaoz_gltf_file* file = files)
            Check(khaoz_gltf_load(lease.Token, file, (uint)files.Length, &refusal), refusal);
    }

    internal NativeGltfSurfaces ReadSurfaces()
    {
        using var lease = Borrow();
        khaoz_gltf_surface_counts counts;
        khaoz_gltf_refusal refusal;
        int status = khaoz_gltf_surfaces(lease.Token, null, 0, null, 0, &counts, &refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
        {
            Check(status, refusal);
            return new(this, [], [], counts.single_material);
        }
        var images = new khaoz_gltf_image[counts.images];
        var materials = new khaoz_gltf_material[counts.materials];
        fixed (khaoz_gltf_image* image = images)
        fixed (khaoz_gltf_material* material = materials)
            Check(khaoz_gltf_surfaces(lease.Token, image, counts.images, material, counts.materials, &counts, &refusal), refusal);
        return new(this, images, materials, counts.single_material);
    }

    internal khaoz_gltf_counts Build(khaoz_gltf_kind kind, ReadOnlySpan<khaoz_gltf_vec4> colors)
    {
        using var lease = Borrow();
        khaoz_gltf_counts counts;
        khaoz_gltf_refusal refusal;
        fixed (khaoz_gltf_vec4* color = colors)
        {
            khaoz_gltf_build_desc descriptor = new()
            {
                size = (uint)sizeof(khaoz_gltf_build_desc),
                version = KHAOZ_GLTF_DESCRIPTOR_VERSION,
                kinds = (uint)kind,
                fused = NativeFrameMath.FusedTransforms,
                sse_inverse = Sse.IsSupported ? 1u : 0u,
                base_color_count = (uint)colors.Length,
                base_colors = color,
            };
            Check(khaoz_gltf_build(lease.Token, &descriptor, &counts, &refusal), refusal, kind);
        }
        return counts;
    }

    internal void Read(khaoz_gltf_buffers buffers)
    {
        using var lease = Borrow();
        buffers.size = (uint)sizeof(khaoz_gltf_buffers);
        buffers.version = KHAOZ_GLTF_DESCRIPTOR_VERSION;
        khaoz_gltf_refusal refusal;
        Check(khaoz_gltf_read(lease.Token, &buffers, &refusal), refusal);
    }

    internal ReadOnlySpan<byte> ImageBytes(in khaoz_gltf_image image)
    {
        int offset = checked((int)image.offset);
        int length = checked((int)image.length);
        return (khaoz_gltf_image_source)image.source switch
        {
            khaoz_gltf_image_source.KHAOZ_GLTF_IMAGE_SOURCE_MODEL => model.Span.Slice(offset, length),
            khaoz_gltf_image_source.KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL => external[image.file].Span.Slice(offset, length),
            khaoz_gltf_image_source.KHAOZ_GLTF_IMAGE_SOURCE_OWNED => new(image.owned + offset, length),
            _ => default,
        };
    }

    internal string Identity => identity;

    internal string ExternalPath(uint file) => paths[file];

    internal static string DecodeText(byte[] text, khaoz_gltf_range range) =>
        Encoding.UTF8.GetString(text, (int)range.first, (int)range.count);

    void Check(int status, in khaoz_gltf_refusal refusal, khaoz_gltf_kind kind = default, string? refusedPath = null) =>
        NativeGltfRefusals.Check(status, refusal, identity, entryId, kind, refusedPath);

    internal Lease Borrow() => new(this);

    internal readonly ref struct Lease
    {
        readonly NativeGltfDocument owner;

        internal Lease(NativeGltfDocument owner)
        {
            bool added = false;
            owner.DangerousAddRef(ref added);
            this.owner = owner;
        }

        internal ulong Token => unchecked((ulong)owner.handle);

        public void Dispose() => owner.DangerousRelease();
    }

    protected override bool ReleaseHandle()
    {
        khaoz_gltf_refusal refusal;
        int status = khaoz_gltf_release(unchecked((ulong)handle), &refusal);
        if (status is not ((int)KHAOZ_OK) and not ((int)KHAOZ_ERROR_STALE_HANDLE)) return false;
        foreach (var pin in externalPins) pin.Dispose();
        modelPin.Dispose();
        return true;
    }
}
