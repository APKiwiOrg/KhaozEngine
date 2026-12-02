using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>Immediate-context resource access shared by native staging operations and device-free tests.</summary>
    internal interface ID3D11StagingMemory
    {
        /// <summary>
        /// Map a staging BUFFER's whole range, answering the <c>HRESULT</c> and the pointer the runtime handed
        /// back. Direct3D 11 maps a buffer as one flat range with no subresource to choose and no pitch to
        /// report, which is why this is a different member from <see cref="MapTexture"/> rather than one with an
        /// ignored output.
        /// </summary>
        /// <param name="buffer">The native buffer, as <see cref="ID3D11BindableViews"/> hands one over.</param>
        /// <param name="mode">The seam mode, translated to a Direct3D map mode at the Windows boundary.</param>
        /// <param name="data">The mapped pointer, or <see cref="IntPtr.Zero"/> when the map failed.</param>
        int MapBuffer(object buffer, GpuMapMode mode, out IntPtr data);

        /// <summary>Release a staging buffer's mapping.</summary>
        void UnmapBuffer(object buffer);

        /// <summary>
        /// Map a staging BUFFER's whole range for reading with <c>D3D11_MAP_FLAG_DO_NOT_WAIT</c>, answering the
        /// <c>HRESULT</c> and the pointer. A resource the runtime still considers in use answers
        /// <c>DXGI_ERROR_WAS_STILL_DRAWING</c> (<see cref="D3D11StagingAccess.WasStillDrawing"/>) at once instead of
        /// blocking, which is the whole difference from <see cref="MapBuffer"/>: this is the map a non-blocking
        /// read takes, and the blocking one is never its fallback.
        /// </summary>
        /// <param name="buffer">The native buffer, as <see cref="ID3D11BindableViews"/> hands one over.</param>
        /// <param name="data">The mapped pointer, or <see cref="IntPtr.Zero"/> when the map did not succeed.</param>
        int TryMapBufferRead(object buffer, out IntPtr data);

        /// <summary>Map the requested texture subresource and report the HRESULT, pointer and native row pitch.</summary>
        int MapTexture(object texture, int subresource, GpuMapMode mode, out IntPtr data, out uint rowPitchBytes);

        /// <summary>Release the texture subresource's mapping.</summary>
        void UnmapTexture(object texture, int subresource);

        /// <summary>Copy the packed source into the mapped rows.</summary>
        void WriteTextureRows(D3D11MappedTextureRows rows, ReadOnlySpan<byte> data) => rows.Write(data);

        /// <summary>Upload packed rows to a non-staging texture subresource.</summary>
        void UpdateTextureSubresource(object texture, int subresource, byte[] data, uint x, uint y, uint width, uint height);
    }

    /// <summary>
    /// WHAT A STAGING MAP NEEDS FROM THE RESOURCE IT WAS HANDED, and the seam that keeps both of the map path's
    /// refusals device-free. The fourth internal capability seam in this package, after
    /// <see cref="ID3D11PipelineState"/>, <see cref="ID3D11RingBacked"/> and <see cref="ID3D11BindableViews"/>,
    /// and it exists for the reasons that one gives: every member is <c>object</c> or a primitive, so
    /// <see cref="D3D11StagingAccess"/> can decide WHETHER a resource may be mapped and WHICH native handle to
    /// name without itself naming a Direct3D type.
    /// <para>
    /// WITHOUT IT THE TWO REFUSALS WOULD MOVE TO THE WINDOWS SIDE, which is the wrong direction for this package.
    /// A cast straight to <see cref="D3D11Buffer"/> is a cast to a Windows-only type, so a device-free test could
    /// never reach past it, and the "was this created staging?" check would have to travel with it. Asking the
    /// resource instead means a foreign backend's buffer is refused by name here, on every platform, and the
    /// Windows-specific context calls stay behind the native memory adapter.
    /// </para>
    /// </summary>
    internal interface ID3D11MappableResource
    {
        /// <summary>The native resource a <c>Map</c> names (<c>ID3D11Buffer</c> or <c>ID3D11Texture2D</c>),
        /// object-typed. Never null: a resource this backend created always has one.</summary>
        object MapTarget { get; }

        /// <summary>
        /// Whether the declared usage gave this resource CPU access at all. False for a DEFAULT-usage resource,
        /// which Direct3D 11 refuses to map by handing back a null pointer that reads as an empty readback rather
        /// than as a failure.
        /// </summary>
        bool IsMappable { get; }
    }

    /// <summary>
    /// WHAT A NON-BLOCKING STAGING READ NEEDS FROM THE BUFFER BEYOND A MAP TARGET: whether it was created as a
    /// staging buffer, which device made it, and whether it is still alive. Device-free for the same reason as
    /// <see cref="ID3D11MappableResource"/>, so <see cref="D3D11CompletedReads"/> refuses a foreign, disposed or
    /// non-staging buffer by name on every platform before it polls a fence or names a native handle.
    /// </summary>
    internal interface ID3D11ReadableStaging : ID3D11MappableResource
    {
        /// <summary>Whether the description asked for <see cref="GpuBufferUsage.Staging"/>, which is the one usage
        /// this backend creates with CPU READ access. A dynamic buffer is mappable but write-only.</summary>
        bool IsStagingUsage { get; }

        /// <summary>The creating device's liveness token, compared by reference identity: it is the device's
        /// identity on this backend as it is on Metal.</summary>
        IDeviceLiveness Owner { get; }

        /// <summary>Whether the buffer has been disposed.</summary>
        bool IsDisposed { get; }
    }
}
