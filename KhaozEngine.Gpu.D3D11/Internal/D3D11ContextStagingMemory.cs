using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>Native mapping and texture uploads through a borrowed immediate context.</summary>
    internal sealed class D3D11ContextStagingMemory : ID3D11StagingMemory
    {
        readonly ID3D11DeviceContext _context;

        /// <summary>Build the map mechanism for one device. The context is borrowed, never disposed here.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        internal D3D11ContextStagingMemory(ID3D11DeviceContext context)
            => _context = context ?? throw new ArgumentNullException(nameof(context));

        /// <inheritdoc/>
        public int MapBuffer(object buffer, GpuMapMode mode, out IntPtr data)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("staging map");

            return MapWindows(buffer, D3D11StagingMaps.Subresource, mode, doNotWait: false, out data, out _);
        }

        /// <inheritdoc/>
        public void UnmapBuffer(object buffer)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("staging map");

            UnmapWindows(buffer, D3D11StagingMaps.Subresource);
        }

        /// <inheritdoc/>
        public int TryMapBufferRead(object buffer, out IntPtr data)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("staging map");

            return MapWindows(buffer, D3D11StagingMaps.Subresource, GpuMapMode.Read, doNotWait: true, out data, out _);
        }

        /// <inheritdoc/>
        public int MapTexture(object texture, int subresource, GpuMapMode mode, out IntPtr data, out uint rowPitchBytes)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("staging map");

            return MapWindows(texture, subresource, mode, doNotWait: false, out data, out rowPitchBytes);
        }

        /// <inheritdoc/>
        public void UnmapTexture(object texture, int subresource)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("staging map");

            UnmapWindows(texture, subresource);
        }

        /// <inheritdoc/>
        public void UpdateTextureSubresource(object texture, int subresource, byte[] data, uint x, uint y,
            uint width, uint height)
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) throw D3D11PlatformGuard.NotOnThisPlatform("texture upload");

            UpdateTextureWindows(texture, subresource, data, x, y, width, height);
        }

        /// <summary>The staging map mode. WRITE_DISCARD needs a dynamic resource, so a write maps plain WRITE.</summary>
        // Windows-only by attribute, since the Vortice return type would load the interop assembly from any caller,
        // which the package's load-path guard forbids.
        [SupportedOSPlatform("windows")]
        internal static MapMode ToMapMode(GpuMapMode mode) => mode switch
        {
            GpuMapMode.Read => MapMode.Read,
            GpuMapMode.Write => MapMode.Write,
            GpuMapMode.ReadWrite => MapMode.ReadWrite,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode,
                "Unmapped GpuMapMode in a native Direct3D 11 staging map."),
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        int MapWindows(object resource, int subresource, GpuMapMode mode, bool doNotWait,
            out IntPtr data, out uint rowPitchBytes)
        {
            // Keep Vortice structs local to the Windows body so device-free hosts can load this assembly.
            var result = _context.Map(RequireResource(resource), subresource, ToMapMode(mode),
                doNotWait ? MapFlags.DoNotWait : MapFlags.None, out MappedSubresource mapped);

            if (D3D11DeviceLossCodes.IsFailure(result.Code))
            {
                data = IntPtr.Zero;
                rowPitchBytes = 0u;
                return result.Code;
            }

            data = mapped.DataPointer;
            rowPitchBytes = (uint)mapped.RowPitch;
            return result.Code;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        void UnmapWindows(object resource, int subresource)
            => _context.Unmap(RequireResource(resource), subresource);

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        void UpdateTextureWindows(object texture, int subresource, byte[] data, uint x, uint y, uint width, uint height)
        {
            int rowPitch = data.Length / (int)height;
            var region = new Box((int)x, (int)y, 0, (int)(x + width), (int)(y + height), 1);
            _context.UpdateSubresource<byte>(data, RequireResource(texture), subresource, rowPitch, data.Length, region);
        }

        // The one cast, at the Windows boundary. A resource this backend created answers ID3D11MappableResource
        // with its own native handle, so anything failing here is a wiring mistake inside the package rather than
        // a caller's, and it says so in those terms.
        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        static ID3D11Resource RequireResource(object resource)
            => resource as ID3D11Resource
                ?? throw new GpuResourceOwnershipArgumentException(resource is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
                    $"A {(resource is null ? "null" : resource.GetType().Name)} reached the native Direct3D 11 "
                    + "staging map as a map target. ID3D11MappableResource.MapTarget answers the ID3D11Resource a "
                    + "Map names, so this is a wiring mistake in the backend rather than in the caller.",
                    nameof(resource))
                {
                    ExpectedBackend = GpuBackendKind.Direct3D11Native,
                    ExpectedType = typeof(ID3D11Resource),
                    Context = "staging map",
                    ActualType = resource?.GetType(),
                    ResourceKind = "map target",
                };
    }
}
