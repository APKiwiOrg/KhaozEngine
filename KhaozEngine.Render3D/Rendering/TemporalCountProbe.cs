using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>Draws the bundled 32 by 18 count probe on request for staging readback.</summary>
    internal sealed class TemporalCountProbe : IDisposable
    {
        internal const int GridWidth = 32, GridHeight = 18, SamplesPerCell = 16;
        internal const int TotalSamples = GridWidth * GridHeight * SamplesPerCell;

        readonly IGpuDevice _gd;
        readonly IGpuTexture _target, _staging;
        readonly IGpuFramebuffer _framebuffer;
        readonly TemporalVisibilityPipelinePair? _programs;
        readonly IGpuShaderSet? _detailShaders;
        readonly IGpuPipeline? _detailPipeline;
        readonly byte[] _row = new byte[GridWidth * 4];
        bool _recorded;

        public TemporalCountProbe(IGpuDevice gd, IGpuResourceLayout resolveLayout, IGpuResourceLayout fullyLitLayout,
            IGpuResourceLayout? detailLayout = null,
            TemporalProgramResolver? programResolver = null, GpuRetireQueue? retired = null)
        {
            _gd = gd;
            IGpuResourceFactory f = gd.Factory;
            using var construction = new ResourceConstruction(gd.WaitForIdle,
                (resource, canRelease) => ResourceRetirement.Free(resource, canRelease ? null : retired));
            var outputs = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
            if (detailLayout is null)
                _programs = construction.Own(new TemporalPrograms(gd, programResolver).CreatePair(
                    TemporalProgramRole.Probe,
                    [resolveLayout], [fullyLitLayout], outputs));
            else
            {
                _detailShaders = construction.Own(new TemporalPrograms(gd, programResolver)
                    .CreateDetail(TemporalProgramRole.DetailProbe));
                _detailPipeline = construction.Own(TemporalResolveRenderer.Fullscreen(f, _detailShaders,
                    [resolveLayout, detailLayout], outputs));
            }
            _target = construction.Own(f.CreateTexture(GpuTextureDescription.Texture2D(GridWidth, GridHeight,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)));
            _framebuffer = construction.Own(f.CreateFramebuffer(null, _target));
            _staging = construction.Own(f.CreateTexture(GpuTextureDescription.Texture2D(GridWidth, GridHeight,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging)));
            construction.Commit();
        }

        internal bool UsesVisibility(bool certified) => _programs?.Select(certified).UsesVisibility ?? true;

        /// <summary>How many times the grid has been mapped for reading. For tests.</summary>
        internal int Readbacks { get; private set; }

        /// <summary>Record the probe over this frame's resolve set and copy the grid into the staging
        /// texture.</summary>
        public void Record(IGpuCommandList cl, IGpuResourceSet resolveSet, bool withoutVisibility = false,
            IGpuResourceSet? detailSet = null)
        {
            cl.SetFramebuffer(_framebuffer);
            cl.SetPipeline(_detailPipeline ?? _programs!.Select(withoutVisibility).Pipeline);
            cl.SetGraphicsResourceSet(0, resolveSet);
            if (detailSet is not null) cl.SetGraphicsResourceSet(1, detailSet);
            cl.Draw(3);
            cl.CopyTexture(_target, _staging);
            _recorded = true;
        }

        /// <summary>Sum the last recorded grid, in samples out of <see cref="TotalSamples"/>. Maps the staging copy,
        /// which drains the device on Metal and Vulkan, so call it outside any recording and only on request. False
        /// when nothing was recorded since the last harvest.</summary>
        public bool TryHarvest(out int disoccluded, out int reactive, out int clipped)
        {
            disoccluded = reactive = clipped = 0;
            if (!_recorded) return false;
            _recorded = false;
            Readbacks++;
            MappedData map = _gd.Map(_staging, GpuMapMode.Read);
            try
            {
                for (int y = 0; y < GridHeight; y++)
                {
                    Marshal.Copy(IntPtr.Add(map.Data, y * (int)map.RowPitch), _row, 0, _row.Length);
                    for (int x = 0; x < GridWidth; x++)
                    {
                        disoccluded += Samples(_row[x * 4]);
                        reactive += Samples(_row[x * 4 + 1]);
                        clipped += Samples(_row[x * 4 + 2]);
                    }
                }
            }
            finally
            {
                _gd.Unmap(_staging);
            }
            return true;
        }

        /// <summary>Invert the probe's k / 16 in an 8-bit channel, exactly for every k from 0 to 16.</summary>
        internal static int Samples(byte stored) => (stored * SamplesPerCell + 127) / 255;

        public void Dispose()
        {
            _programs?.Dispose();
            _detailPipeline?.Dispose();
            _detailShaders?.Dispose();
            _framebuffer.Dispose();
            _staging.Dispose();
            _target.Dispose();
        }
    }
}
