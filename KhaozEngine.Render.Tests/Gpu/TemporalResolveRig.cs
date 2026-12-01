using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// One headless device, a <see cref="TemporalResolveRenderer"/> and its <see cref="TemporalHistory"/>, with the
    /// scene inputs the resolve reads uploaded per frame, for the temporal resolve's GPU facts. Every texel starts at
    /// one scene depth, and <see cref="FillDepth"/> replaces it for a scene with more than one surface. Optional outline
    /// settings run the production edge pass over both colour inputs and a synthetic right-hand normal edge. An optional
    /// fragment source rewrite reaches every program the renderer compiles, for oracles that run frozen rules.
    /// </summary>
    internal class TemporalResolveRig : IDisposable
    {
        readonly GpuDeviceContext? _gpu;
        readonly IGpuDevice _gd;
        TemporalResolveRenderer _renderer;
        readonly TemporalHistory _history = new();
        IGpuTexture _scene, _opaque, _depth, _motion;
        int _width, _height;
        readonly RenderResources? _outlineTargets;
        readonly PixelPostProcess? _outlinePost;
        readonly PixelPostProcessSettings? _outlineSettings;
        readonly GpuRetireQueue? _outlineRetired;
        long _frame;

        public TemporalResolveRig(int internalWidth, int internalHeight, int displayWidth, int displayHeight, float sceneNdc,
            PixelPostProcessSettings? outlineSettings = null, Func<string, string>? fragmentSource = null,
            TemporalHistoryDetail detail = TemporalHistoryDetail.Display, IGpuDevice? device = null,
            Func<IGpuDevice, TemporalProgramResolver>? programs = null, TemporalSubmittedPrograms? submittedPrograms = null)
        {
            _width = internalWidth;
            _height = internalHeight;
            _gd = device ?? (_gpu = GpuDeviceContext.CreateHeadless()).GpuDevice;
            if (submittedPrograms is not null) _gd = submittedPrograms.Record(_gd, recordSets: false);
            _renderer = new TemporalResolveRenderer(_gd, fragmentSource ?? DetailRewrite(detail),
                programResolverForTests: programs?.Invoke(_gd));
            _history.EnsureTargets(_gd, displayWidth, displayHeight, internalWidth, internalHeight, detail: detail);
            _scene = Input(GpuPixelFormat.R16G16B16A16Float);
            _opaque = Input(GpuPixelFormat.R16G16B16A16Float);
            _depth = Input(GpuPixelFormat.R32Float);
            _motion = Input(GpuPixelFormat.R16G16Float);
            var ndc = new float[internalWidth * internalHeight];
            Array.Fill(ndc, sceneNdc);
            TemporalTextureIo.Upload(_gd, _depth, ndc);
            if (outlineSettings is not null)
            {
                _outlineSettings = outlineSettings;
                _outlineTargets = new RenderResources(_gd, internalWidth, internalHeight, hdrColor: true);
                _outlinePost = new PixelPostProcess(_gd, _outlineTargets.PingAFB.Outputs, _outlineTargets.PingAFB.Outputs);
                _outlineRetired = GpuRetireQueue.Create(_gd);
                TemporalTextureIo.Upload(_gd, _outlineTargets.DepthColorTex, ndc);
                // A normal edge on the right leaves the left-hand visibility probe and its colour footprint alone.
                var normals = new byte[internalWidth * internalHeight * 4];
                for (int i = 0; i < internalWidth * internalHeight; i++)
                {
                    bool right = i % internalWidth >= internalWidth * 3 / 4;
                    normals[i * 4] = right ? (byte)255 : (byte)128;
                    normals[i * 4 + 1] = 128;
                    normals[i * 4 + 2] = right ? (byte)128 : (byte)255;
                    normals[i * 4 + 3] = 255;
                }
                _gd.UpdateTexture(_outlineTargets.NormalTex, normals, 0, 0, (uint)internalWidth, (uint)internalHeight);
            }
        }

        /// <summary>Start another synthetic capture on this device. Inputs and history are cold at its first uniform.</summary>
        internal void ResetCapture(int width, int height, int displayWidth, int displayHeight, float ndc,
            TemporalHistoryDetail detail, Func<string, string>? fragmentSource, bool changePrograms)
        {
            if (_outlineTargets is not null) throw new InvalidOperationException("An outlined rig cannot change inputs.");
            _gd.WaitForIdle();
            _gd.Present();
            if (changePrograms)
            {
                _renderer.Dispose();
                // The history owns the fine pass compiled against the preceding renderer and gate.
                _history.ReleaseTargets();
                _renderer = new TemporalResolveRenderer(_gd, fragmentSource ?? DetailRewrite(detail));
            }
            if (_width != width || _height != height)
            {
                _scene.Dispose(); _opaque.Dispose(); _depth.Dispose(); _motion.Dispose();
                _width = width; _height = height;
                _scene = Input(GpuPixelFormat.R16G16B16A16Float);
                _opaque = Input(GpuPixelFormat.R16G16B16A16Float);
                _depth = Input(GpuPixelFormat.R32Float);
                _motion = Input(GpuPixelFormat.R16G16Float);
            }
            _history.EnsureTargets(_gd, displayWidth, displayHeight, width, height, detail: detail);
            _history.Invalidate(TemporalResetReason.CameraCutRequested);
            var depths = new float[width * height];
            Array.Fill(depths, ndc);
            FillDepth(depths);
        }

        static Func<string, string>? DetailRewrite(TemporalHistoryDetail detail)
        {
            TemporalDetailGate gate = TemporalDetailGateVariants.Selected;
            return detail == TemporalHistoryDetail.Fine && gate != TemporalDetailGate.Production
                ? source => TemporalDetailGateVariants.Rewrite(source, gate) : null;
        }

        internal IGpuDevice Device => _gd;
        internal TemporalHistory History => _history;
        internal TemporalResolveRenderer Renderer => _renderer;
        internal bool OutlineBuilt => _outlinePost?.TemporalOutlineBuilt ?? false;

        IGpuTexture Input(GpuPixelFormat format) => _gd.Factory.CreateTexture(
            GpuTextureDescription.Texture2D((uint)_width, (uint)_height, format, GpuTextureUsage.Sampled));

        /// <summary>Choose this frame's pair, as the scene does once per frame index.</summary>
        public void BeginFrame() => _history.BeginResolve(_frame++);

        /// <summary>Move the history to a new display size at the same internal size, as a resize with a fixed render
        /// size does. The scene inputs and their generation stay, so only the history's target generation tells the
        /// renderer its sets are stale. True when the targets were recreated.</summary>
        public bool ResizeDisplay(int displayWidth, int displayHeight)
            => _history.EnsureTargets(_gd, displayWidth, displayHeight, _width, _height);

        public void Fill(float[] scene, float[] opaque, float[] motion)
        {
            TemporalTextureIo.Upload(_gd, _outlineTargets?.ColorTex ?? _scene, scene);
            TemporalTextureIo.Upload(_gd, _opaque, opaque);
            TemporalTextureIo.Upload(_gd, _motion, motion);
        }

        /// <summary>This frame's NDC depth per internal texel, rows top to bottom.</summary>
        public void FillDepth(float[] ndc)
        {
            TemporalTextureIo.Upload(_gd, _depth, ndc);
            if (_outlineTargets is not null) TemporalTextureIo.Upload(_gd, _outlineTargets.DepthColorTex, ndc);
        }

        public void FillHistory(float[] color, float[] state, float previousDepth)
            => FillHistory(color, state, (_, _) => previousDepth);

        public void FillHistory(float[] color, float[] state, Func<int, int, float> previousDepth)
        {
            TemporalTextureIo.Upload(_gd, _history.Color(_history.ReadIndex), color);
            if (_history.DetailStore is { } detail)
            {
                int width = _history.DisplayWidth, height = _history.DisplayHeight;
                var fine = new float[color.Length * 4];
                for (int y = 0; y < 2 * height; y++)
                    for (int x = 0; x < 2 * width; x++)
                        Array.Copy(color, ((y / 2) * width + x / 2) * 4, fine, (y * 2 * width + x) * 4, 4);
                TemporalTextureIo.Upload(_gd, detail.Color(_history.ReadIndex), fine);
            }
            TemporalTextureIo.Upload(_gd, _history.Confidence(_history.ReadIndex), state);
            var depth = new float[_width * _height];
            for (int y = 0; y < _height; y++)
                for (int x = 0; x < _width; x++)
                    depth[y * _width + x] = previousDepth(x, y);
            TemporalTextureIo.Upload(_gd, _history.PreviousDepth(_history.ReadIndex), depth);
        }

        /// <summary>Record and run one resolve and depth store. The store takes the resolve's own depth
        /// parameters, which is what <see cref="TemporalResolveMath.BuildDepthStore"/> gives for the same
        /// projection. <paramref name="afterResolve"/> records into the same recording after the resolve, as a debug
        /// view draws over the set and uniforms the resolve bound.</summary>
        public void Resolve(in TemporalResolveUniforms uniforms, IGpuTexture? visibility = null,
            Action<IGpuCommandList>? afterResolve = null, List<RecordingGpuCommandList.Step>? submittedSteps = null)
        {
            _renderer.BindInputs(new TemporalResolveInputs(_outlineTargets?.PingA ?? _scene,
                _outlineTargets?.PingB ?? _opaque, _depth, _motion, visibility), _history);
            using IGpuCommandList native = _gd.Factory.CreateCommandList();
            IGpuCommandList cl = submittedSteps is null ? native : new RecordingGpuCommandList(native) { Steps = submittedSteps };
            using (GpuRecording.Open(_gd, cl, nameof(TemporalResolveRig)))
            {
                _renderer.PrepareUniforms(cl, uniforms, new TemporalDepthStoreUniforms { CurrentDepth = uniforms.CurrentDepth });
                if (_outlinePost is not null)
                {
                    var depth = uniforms.CurrentDepth;
                    _outlinePost.PrepareUniforms(cl, _outlineTargets!, _outlineSettings!,
                        new CameraDepth(depth.X > 0.5f, depth.Y, depth.Z), runFxaa: false, distortionActive: false);
                    _outlinePost.RunTemporalOutline(cl, _outlineTargets!, _opaque, _outlineRetired!);
                }
                _renderer.Run(cl, _history);
                _history.DetailStore?.Update(cl, _history.WriteIndex);
                afterResolve?.Invoke(cl);
            }
            _gd.Submit(native);
            _gd.WaitForIdle();
            Assert.NotNull(_renderer.CurrentSet);
        }

        public float[] ReadColor() => TemporalTextureIo.Read(_gd, _history.Color(_history.WriteIndex));
        public float[] ReadState() => TemporalTextureIo.Read(_gd, _history.Confidence(_history.WriteIndex));
        public float[] ReadPreviousDepth() => TemporalTextureIo.Read(_gd, _history.PreviousDepth(_history.WriteIndex));

        public void Dispose()
        {
            _renderer.Dispose();
            _outlinePost?.Dispose();
            _outlineRetired?.Dispose();
            _outlineTargets?.Dispose();
            _history.ReleaseTargets();
            _scene.Dispose();
            _opaque.Dispose();
            _depth.Dispose();
            _motion.Dispose();
            _gpu?.Dispose();
        }
    }
}
