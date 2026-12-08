using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Terrain;

internal sealed class TerrainNativeView
{
    private readonly object _writer = new();
    private readonly TerrainNativeConfiguration _config;
    private volatile PublishedState _state;
    private TerrainNativeConfiguration.NativeConfiguration? _documentConfig;
    private TerrainSculpt? _documentSculpt;

    private sealed record PublishedState(TerrainNativeConfiguration.Publication Configuration,
        TerrainSculpt? Sculpt, TerrainSculpt? NativeSculpt, TerrainVersionHandle Version);

    internal TerrainNativeView(TerrainConfig config, TerrainSculpt? sculpt)
    {
        _config = new(config);
        Handle = TerrainDocumentHandle.Create();
        try
        {
            TerrainSculpt? initial = NonemptySculpt(sculpt);
            TerrainSculpt? native = initial?.HasUninitializedTiles == true ? null : initial;
            _state = CreateState(null, _config.Capture(null), initial, native);
        }
        catch
        {
            Handle.Dispose();
            throw;
        }
    }

    internal TerrainDocumentHandle Handle { get; }

    internal void SetSculpt(TerrainSculpt? sculpt, Action? beforePublication = null, Action? afterNativePublication = null)
    {
        TerrainSculpt? next = NonemptySculpt(sculpt);
        if (ReferenceEquals(_state.Sculpt, next))
            return;

        lock (_writer)
        {
            PublishedState previous = _state;
            if (ReferenceEquals(previous.Sculpt, next))
                return;

            beforePublication?.Invoke();
            // Keep the last valid native version when a legacy tile must fail on managed lookup.
            TerrainSculpt? native = next?.HasUninitializedTiles == true ? previous.NativeSculpt : next;
            Publish(previous, CreateState(previous, previous.Configuration, next, native, afterNativePublication));
        }
    }

    internal TerrainNativeRead Read()
    {
        while (true)
        {
            PublishedState state = Prepare();
            if (state.Version.TryBorrow(out var version))
                return new(version, state.Configuration.Features, state.Sculpt,
                    state.Configuration.HasExtensions || !ReferenceEquals(state.Sculpt, state.NativeSculpt));
        }
    }

    internal khaoz_terrain_field_sample Sample(float x, float z, khaoz_terrain_field_channels channels)
    {
        using var read = Read();
        return read.Sample(x, z, channels);
    }

    private PublishedState Prepare()
    {
        PublishedState state = _state;
        if (_config.IsCurrent(state.Configuration))
            return state;

        lock (_writer)
        {
            state = _state;
            var configuration = _config.Capture(state.Configuration);
            if (ReferenceEquals(configuration, state.Configuration))
                return state;

            return Publish(state, CreateState(state, configuration, state.Sculpt, state.NativeSculpt));
        }
    }

    private PublishedState CreateState(PublishedState? previous, TerrainNativeConfiguration.Publication config,
        TerrainSculpt? sculpt, TerrainSculpt? native, Action? afterNativePublication = null)
    {
        bool updateConfig = !ReferenceEquals(_documentConfig, config.Native);
        bool updateSculpt = !ReferenceEquals(_documentSculpt, native);
        if (previous is not null && !updateConfig && !updateSculpt &&
            ReferenceEquals(previous.Configuration.Native, config.Native) && ReferenceEquals(previous.NativeSculpt, native))
        {
            afterNativePublication?.Invoke();
            return new(config, sculpt, native, previous.Version);
        }

        var version = new TerrainVersionHandle();
        var next = new PublishedState(config, sculpt, native, version);
        try
        {
            using var document = Handle.Borrow();
            // Track successful document edits even if acquiring their lease later fails.
            if (updateConfig)
            {
                config.Native.Publish(document.Token);
                _documentConfig = config.Native;
            }
            if (updateSculpt)
            {
                TerrainNativeSculptPatch.Publish(document.Token, _documentSculpt, native);
                _documentSculpt = native;
            }
            afterNativePublication?.Invoke();
            version.Capture(document.Token);
            return next;
        }
        catch
        {
            version.Dispose();
            throw;
        }
    }

    private PublishedState Publish(PublishedState previous, PublishedState next)
    {
        _state = next;
        if (!ReferenceEquals(previous.Version, next.Version))
            previous.Version.Dispose();
        return next;
    }

    private static TerrainSculpt? NonemptySculpt(TerrainSculpt? sculpt) => sculpt is { IsEmpty: false } ? sculpt : null;

    internal static khaoz_terrain_vec3 ToNative(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    internal static Vector3 ToManaged(khaoz_terrain_vec3 value) => new(value.x, value.y, value.z);

    internal static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"Native terrain operation returned {(khaoz_status_code)status}.");
    }
}
