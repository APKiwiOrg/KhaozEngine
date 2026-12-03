using System;
using System.Threading;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>Staging maps and CPU transfers through the immediate context.</summary>
    internal sealed partial class D3D11StagingAccess
    {
        readonly ID3D11StagingMemory _memory;
        readonly object _submitLock;
        readonly D3D11DeviceLossLatch? _loss;

        /// <summary>Create staging access using the device's immediate-context lock.</summary>
        internal D3D11StagingAccess(ID3D11StagingMemory memory, object submitLock,
            D3D11DeviceLossLatch? loss = null)
        {
            _memory = memory ?? throw new ArgumentNullException(nameof(memory));
            _submitLock = submitLock ?? throw new ArgumentNullException(nameof(submitLock));
            _loss = loss;
        }

        /// <summary>The open-mapping registry, which is where both refusals live and what a leak check reads.
        /// </summary>
        internal D3D11StagingMaps Maps { get; } = new();

        /// <summary>
        /// Map a staging BUFFER. <see cref="MappedData.RowPitch"/> is the size, per the seam, and the window is
        /// the whole buffer: Direct3D 11 maps a buffer as one flat range with no subresource to choose.
        /// </summary>
        internal MappedData Map(IGpuBuffer staging, GpuMapMode mode)
        {
            ID3D11MappableResource buffer = RequireBuffer(staging);
            RequireMappable(buffer.IsMappable, "buffer");

            D3D11DeviceLossLatch.Notification notification = default;
            try
            {
                lock (_submitLock)
                {
                    Maps.Open(staging, mode);
                    try
                    {
                        int hresult = _memory.MapBuffer(buffer.MapTarget, mode, out IntPtr data);
                        D3D11StagingMaps.RequireMappedWithNotification(hresult, _loss, out notification);
                        return D3D11StagingMaps.ForBuffer(data, staging.SizeInBytes);
                    }
                    catch
                    {
                        Maps.Close(staging);
                        throw;
                    }
                }
            }
            finally
            {
                notification.Deliver();
            }
        }

        /// <summary>Release a staging buffer's mapping.</summary>
        internal void Unmap(IGpuBuffer staging)
        {
            ID3D11MappableResource buffer = RequireBuffer(staging);

            lock (_submitLock)
            {
                Maps.Close(staging);
                _memory.UnmapBuffer(buffer.MapTarget);
            }
        }

        /// <summary><c>DXGI_ERROR_WAS_STILL_DRAWING</c>: what a <c>DO_NOT_WAIT</c> map answers while the runtime
        /// still counts the resource as in use. The one failed HRESULT a non-blocking read treats as "not yet".
        /// </summary>
        internal const int WasStillDrawing = unchecked((int)0x887A000A);

        /// <summary>
        /// COPY <paramref name="destination"/>'s length of bytes out of a staging BUFFER at
        /// <paramref name="offsetBytes"/> WITHOUT WAITING, answering false with the destination untouched when the
        /// immediate context is busy on another thread or the runtime still counts the buffer as in use.
        /// <para>
        /// THE LOCK IS TRIED, NEVER WAITED FOR, and it is held across the copy and the unmap, which is the one
        /// deliberate difference from <see cref="Map(IGpuBuffer, GpuMapMode)"/>. The synchronous pair releases the
        /// lock between map and unmap because the caller's walk of the pointer is unbounded. Here the copy is a
        /// bounded memcpy inside this method and the map never outlives it, so taking the lock once keeps a
        /// concurrent submit from finding a half-open mapping. <see cref="Monitor.TryEnter(object)"/> is
        /// re-entrant, so a caller that already took the lock to poll a fence under it (see
        /// <see cref="D3D11CompletedReads"/>) always gets it here.
        /// </para>
        /// <para>
        /// The caller has established that the copy into this buffer completed. This member does not know which
        /// fence that was, and <c>DO_NOT_WAIT</c> is what keeps a caller who got that wrong from blocking.
        /// </para>
        /// </summary>
        internal bool TryReadBuffer(IGpuBuffer staging, uint offsetBytes, Span<byte> destination)
        {
            ID3D11ReadableStaging buffer = RequireReadable(staging, offsetBytes, destination.Length);

            Maps.RequireUnmapped(staging, GpuMapMode.Read);
            if (!Monitor.TryEnter(_submitLock)) return false;
            try
            {
                Maps.RequireUnmapped(staging, GpuMapMode.Read);
                int hresult = _memory.TryMapBufferRead(buffer.MapTarget, out IntPtr data);
                if (hresult == WasStillDrawing) return false;

                D3D11StagingMaps.RequireMapped(hresult, _loss);
                try
                {
                    GpuReadWindow.CopyOut(data, offsetBytes, destination);
                }
                finally
                {
                    _memory.UnmapBuffer(buffer.MapTarget);
                }

                return true;
            }
            finally
            {
                Monitor.Exit(_submitLock);
            }
        }

        /// <summary>
        /// The staging buffer <paramref name="staging"/> is, refused by name unless it is a live
        /// <see cref="GpuBufferUsage.Staging"/> buffer of this backend and the window of
        /// <paramref name="count"/> bytes at <paramref name="offsetBytes"/> is four-byte aligned and inside it.
        /// Device-free, and checked before any lock, poll or native call. Ownership is the caller's, because only
        /// the caller knows which device it is.
        /// </summary>
        internal static ID3D11ReadableStaging RequireReadable(IGpuBuffer? staging, uint offsetBytes, int count)
        {
            ArgumentNullException.ThrowIfNull(staging);

            if (staging is not ID3D11ReadableStaging buffer)
            {
                throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.ForeignBackend,
                    $"A {staging.GetType().Name} was handed to the native Direct3D 11 backend as a staging buffer to "
                    + "read. A buffer this backend created carries the ID3D11Buffer a map names, and a buffer from "
                    + "another backend carries another backend's.", nameof(staging))
                {
                    ExpectedBackend = GpuBackendKind.Direct3D11Native,
                    ExpectedType = typeof(ID3D11ReadableStaging),
                    Context = "staging read",
                    ActualType = staging.GetType(),
                    ResourceKind = "buffer",
                };
            }

            ObjectDisposedException.ThrowIf(buffer.IsDisposed, staging);

            if (!buffer.IsStagingUsage)
            {
                throw new GpuStagingMapArgumentException(GpuStagingMapRefusal.StagingUsageRequired,
                    "This buffer was not created with GpuBufferUsage.Staging, so it has no CPU read access on "
                    + "Direct3D 11. Record a CopyBuffer into a staging buffer and read that.", nameof(staging))
                {
                    Backend = GpuBackendKind.Direct3D11Native,
                    ResourceKind = "buffer",
                    RequiredBufferUsage = GpuBufferUsage.Staging,
                };
            }

            GpuReadWindow.Require(staging.SizeInBytes, offsetBytes, count);
            return buffer;
        }

        /// <summary>Map the base subresource of a staging texture.</summary>
        internal MappedData Map(IGpuTexture staging, GpuMapMode mode)
        {
            ID3D11MappableResource texture = RequireTexture(staging);
            RequireMappable(texture.IsMappable, "texture");

            D3D11DeviceLossLatch.Notification notification = default;
            try
            {
                lock (_submitLock)
                {
                    object target = texture.MapTarget;
                    Maps.Open(staging, mode);
                    bool mapped = false;
                    try
                    {
                        var (data, rowPitch) = MapTexture(target, D3D11StagingMaps.Subresource, mode, out notification);
                        mapped = true;
                        return D3D11StagingMaps.ForTexture(data, rowPitch, staging.Height);
                    }
                    catch
                    {
                        Maps.Close(staging);
                        if (mapped) _memory.UnmapTexture(target, D3D11StagingMaps.Subresource);
                        throw;
                    }
                }
            }
            finally
            {
                notification.Deliver();
            }
        }

        (IntPtr Data, uint RowPitch) MapTexture(object target, int subresource, GpuMapMode mode,
            out D3D11DeviceLossLatch.Notification notification)
        {
            int hresult = _memory.MapTexture(target, subresource, mode, out IntPtr data, out uint pitch);
            D3D11StagingMaps.RequireMappedWithNotification(hresult, _loss, out notification);
            return (data, pitch);
        }

        /// <summary>Release the caller's mapping of a staging texture.</summary>
        internal void Unmap(IGpuTexture staging)
        {
            ID3D11MappableResource texture = RequireTexture(staging);
            lock (_submitLock)
            {
                Maps.Close(staging);
                _memory.UnmapTexture(texture.MapTarget, D3D11StagingMaps.Subresource);
            }
        }

        // THE CAST IS TO THE CAPABILITY SEAM, NOT TO D3D11Buffer, and that is what keeps this refusal device-free.
        // A cast to the concrete type would be a cast to a Windows-only one, so no test off Windows could reach
        // past it and the whole map path would be Windows residue again. The message is unchanged: what a caller
        // got wrong is handing this backend another backend's buffer.
        static ID3D11MappableResource RequireBuffer(IGpuBuffer? staging)
            => staging as ID3D11MappableResource
                ?? throw new GpuResourceOwnershipArgumentException(staging is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
                    $"A {(staging is null ? "null" : staging.GetType().Name)} was handed to the native Direct3D 11 "
                    + "backend as a staging buffer. A buffer this backend created carries the ID3D11Buffer a map "
                    + "names, and a buffer from another backend carries another backend's.", nameof(staging))
                {
                    ExpectedBackend = GpuBackendKind.Direct3D11Native,
                    ExpectedType = typeof(ID3D11MappableResource),
                    Context = "staging map",
                    ActualType = staging?.GetType(),
                    ResourceKind = "buffer",
                };

        static ID3D11MappableResource RequireTexture(IGpuTexture? staging)
            => staging as ID3D11MappableResource
                ?? throw new GpuResourceOwnershipArgumentException(staging is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
                    $"A {(staging is null ? "null" : staging.GetType().Name)} was handed to the native Direct3D 11 "
                    + "backend as a staging texture. A texture this backend created carries the ID3D11Texture2D a "
                    + "map names, and a texture from another backend carries another backend's.", nameof(staging))
                {
                    ExpectedBackend = GpuBackendKind.Direct3D11Native,
                    ExpectedType = typeof(ID3D11MappableResource),
                    Context = "staging map",
                    ActualType = staging?.GetType(),
                    ResourceKind = "texture",
                };

        // A DEFAULT-usage resource has no CPU access flags at all, so Direct3D 11 fails the map and hands back a
        // null pointer, and a caller that read through it would walk unmapped memory. Refused by name instead, and
        // the refusal names the usage bit rather than the D3D flag, because the usage bit is what the caller
        // passed. Dynamic and the ring's dynamic buffers are accepted because they genuinely are mappable, which
        // keeps this a refusal of the impossible rather than a divergence from the incumbent.
        static void RequireMappable(bool mappable, string what)
        {
            if (mappable) return;

            throw new GpuStagingMapArgumentException(GpuStagingMapRefusal.StagingUsageRequired,
                $"This {what} was not created with GpuBufferUsage.Staging (or GpuTextureUsage.Staging), so it has "
                + "no CPU access and cannot be mapped. Direct3D 11 fails the map and hands back a null pointer, "
                + "which reads as an empty readback rather than as a failure. Copy into a staging resource of its "
                + "own first, which is what GpuReadback does.", paramName: null)
            {
                Backend = GpuBackendKind.Direct3D11Native,
                ResourceKind = what,
                RequiredBufferUsage = what == "buffer" ? GpuBufferUsage.Staging : null,
                RequiredTextureUsage = what == "texture" ? GpuTextureUsage.Staging : null,
            };
        }
    }
}
