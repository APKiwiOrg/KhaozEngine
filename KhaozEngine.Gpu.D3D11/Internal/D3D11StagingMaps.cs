using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>
    /// WHAT IS CURRENTLY MAPPED, AND THE ARITHMETIC A MAP ANSWERS WITH, with no device under either. The seam's
    /// <c>IGpuDevice.Map</c> and <c>Unmap</c> pair is the readback path (<c>GpuReadback</c> wraps the whole
    /// staging-copy-map-unmap sequence), and everything about it that can be wrong without a GPU lives here: which
    /// subresource a map names, what <see cref="MappedData.RowPitch"/> and <see cref="MappedData.SizeInBytes"/>
    /// mean for a texture versus a buffer, and the two refusals a caller can earn.
    /// <para>
    /// THE TWO REFUSALS ARE WORTH HAVING RATHER THAN LEAVING TO THE RUNTIME. Direct3D 11 answers a second
    /// <c>Map</c> of an already-mapped subresource with a failed HRESULT and a debug-layer message, and an
    /// <c>Unmap</c> of something that was never mapped with nothing at all. Both are ordering mistakes in the
    /// CALLER, and both are silent in a release build, so a readback that quietly returns the previous frame's
    /// pixels is the shape they take in the field. Refusing by name here makes each one a named exception on every
    /// platform and a plain <c>[Fact]</c> on this machine.
    /// </para>
    /// <para>
    /// A BUFFER'S ROW PITCH IS ITS SIZE, which is what the seam already documents (<c>IGpuDevice.Map</c>: "RowPitch
    /// is meaningless for a buffer, it equals the size"). It is answered that way rather than as zero because
    /// <c>GpuReadback.ReadBuffer</c> and the Veldrid path both read it, and a zero would turn a stride into a
    /// division by nothing.
    /// </para>
    /// <para>
    /// Map bookkeeping supports admission checks before an attempt to take the immediate-context lock.
    /// </para>
    /// </summary>
    internal sealed class D3D11StagingMaps
    {
        readonly object _gate = new();
        readonly Dictionary<object, GpuMapMode> _open = new(ReferenceEqualityComparer.Instance);

        /// <summary>How many mappings are open right now. Zero at every frame boundary in a correct consumer, and
        /// the number a leak check reads.</summary>
        internal int OpenCount
        {
            get { lock (_gate) return _open.Count; }
        }

        /// <summary>Whether <paramref name="resource"/> is mapped right now.</summary>
        internal bool IsMapped(object resource)
        {
            lock (_gate) return _open.ContainsKey(resource);
        }

        /// <summary>
        /// Take the bookkeeping for a map of <paramref name="resource"/>, refusing a second one. Called INSIDE the
        /// submit lock and BEFORE the native <c>Map</c>, so a refusal costs no driver call at all.
        /// </summary>
        internal void Open(object resource, GpuMapMode mode)
        {
            ArgumentNullException.ThrowIfNull(resource);

            lock (_gate)
            {
                RequireUnmapped(resource, mode);
                _open.Add(resource, mode);
            }
        }

        internal void RequireUnmapped(object resource, GpuMapMode mode)
        {
            lock (_gate)
                if (_open.TryGetValue(resource, out GpuMapMode existing))
                    throw new GpuStagingMapStateException(GpuStagingMapRefusal.AlreadyMapped,
                        $"The native Direct3D 11 staging resource is already mapped for {existing}.")
                    {
                        Backend = GpuBackendKind.Direct3D11Native,
                        ExistingMode = existing,
                        RequestedMode = mode,
                    };
        }

        /// <summary>
        /// Release the bookkeeping for a map, refusing an unmap of something that was never mapped. Called INSIDE
        /// the submit lock and BEFORE the native <c>Unmap</c>, for the same reason.
        /// </summary>
        internal void Close(object resource)
        {
            ArgumentNullException.ThrowIfNull(resource);

            lock (_gate)
                if (_open.Remove(resource)) return;

            throw new GpuStagingMapStateException(GpuStagingMapRefusal.NotMapped,
                "This staging resource is not mapped on the native Direct3D 11 backend, so there is nothing to "
                + "unmap. Direct3D 11 ignores the call silently, which is how an unbalanced pair turns into a "
                + "readback that returns the previous contents rather than into a failure anyone sees.")
            {
                Backend = GpuBackendKind.Direct3D11Native,
            };
        }

        /// <summary>
        /// FORGET EVERY OPEN MAPPING, for device teardown and for the device-loss latch. Neither can unmap
        /// anything: after the device is gone the mappings do not exist, and re-issuing an <c>Unmap</c> against a
        /// dead device is exactly the release-against-freed-memory that decision X3's liveness token exists to
        /// stop. Answering how many were open is what lets teardown say so.
        /// </summary>
        internal int Forget()
        {
            lock (_gate)
            {
                int open = _open.Count;
                _open.Clear();
                return open;
            }
        }

        /// <summary>
        /// THE MAPPED WINDOW FOR A TEXTURE: the pointer the runtime handed back, the row pitch it chose, and the
        /// total size that pitch implies for the subresource's rows.
        /// <para>
        /// THE SIZE IS PITCH TIMES HEIGHT rather than the texture's own byte count, and the difference is the whole
        /// reason <see cref="MappedData.RowPitch"/> is on the seam at all. Direct3D 11 pads each row of a mapped
        /// staging texture up to its own alignment, so a 300-pixel-wide RGBA texture is commonly handed back at a
        /// 1280-byte pitch rather than 1200, and a reader that walked it as packed rows would skew the image by
        /// four pixels per row. <c>GpuReadback</c> already unpacks by pitch, which is what makes that correct.
        /// </para>
        /// </summary>
        internal static MappedData ForTexture(IntPtr data, uint rowPitchBytes, uint height)
            => new(data, rowPitchBytes, checked(rowPitchBytes * Math.Max(height, 1u)));

        /// <summary>
        /// THE MAPPED WINDOW FOR A BUFFER: a flat byte range, with the row pitch answering the size. See the type
        /// remarks for why it is the size rather than zero.
        /// </summary>
        internal static MappedData ForBuffer(IntPtr data, uint sizeInBytes) => new(data, sizeInBytes, sizeInBytes);

        /// <summary>Base mip and layer for the public staging map.</summary>
        internal const int Subresource = 0;

        /// <summary>The site name the device-loss latch records for this path. A constant rather than a literal at
        /// the call, so the string in a telemetry session header and the string a test asserts are one thing.
        /// </summary>
        internal const string MapSite = "a staging Map";

        /// <summary>The site name for the OTHER map on this backend: the constant-buffer ring's
        /// <c>MAP_WRITE_NO_OVERWRITE</c> (https://github.com/APKiwiOrg/KhaozEngine/issues/500). A second constant
        /// rather than a literal for the same reason as the first, and a distinct one because which of the two
        /// maps first saw a removal is the only ordering information a post-mortem gets.</summary>
        internal const string RingMapSite = "a uniform-ring Map";

        /// <summary>Interpret a native Map result and deliver any first-loss notification.</summary>
        internal static void RequireMapped(int hresult, D3D11DeviceLossLatch? loss, string site = MapSite)
        {
            D3D11DeviceLossLatch.Notification notification = default;
            try
            {
                RequireMappedWithNotification(hresult, loss, out notification, site);
            }
            finally
            {
                notification.Deliver();
            }
        }

        /// <summary>Interpret a native Map result and leave loss notification to the caller.</summary>
        internal static void RequireMappedWithNotification(int hresult, D3D11DeviceLossLatch? loss,
            out D3D11DeviceLossLatch.Notification notification, string site = MapSite)
        {
            notification = default;
            if (!D3D11DeviceLossCodes.IsFailure(hresult)) return;

            bool lost = loss is not null && loss.Capture(hresult, site, out notification);

            throw new D3D11MapResultException(D3D11MapResultRefusal.MapFailed,
                $"Mapping a resource on the native Direct3D 11 backend failed at {site} with "
                + $"{D3D11DeviceLossCodes.Token(hresult)}. "
                + (lost
                    ? "The device has been LOST, and the reason is in this session's telemetry header. Nothing "
                    + "further on this device will succeed."
                    : "The mapped pointer a failed map hands back is null, so this throws rather than letting a "
                    + "reader walk it and report an empty readback."), hresult)
            {
                Site = site,
                ResultToken = D3D11DeviceLossCodes.Token(hresult),
                DeviceLost = lost,
            };
        }
    }
}
