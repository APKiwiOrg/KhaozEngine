using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Internal.Animation;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Render3D.Animation
{
    /// <summary>Report only: what 200 characters cost in each engine and between a pose and the GPU. Run by name.
    /// KE_ANIMATION_SPEED_REPORT names a file to append to, KE_GPU_TESTS=1 adds the frame part.</summary>
    [Collection("AllocSensitive")]
    [Trait("Category", "Diagnostic")]
    public sealed class AnimationSpeedReport(ITestOutputHelper output)
    {
        const int Characters = 200, Frames = 100, Pairs = 10;
        const float Dt = 1f / 60f;

        [Fact]
        public void PosesOfTwoHundredCharacters()
        {
            if (!NativeAvailable()) return;
            bool verified = NativeClipUpload.VerifyLoadedTracks;
            try
            {
                bool instruction = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 || Fma.IsSupported;
                string form = NativeFrameMath.FusedTransforms == 0 ? "two step"
                    : instruction ? "fused by the instruction" : "fused by std::fma";
                Line($"processor {RuntimeInformation.ProcessArchitecture}, native form {form}, x64 FMA {Fma.IsSupported}, "
                    + $"logical processors {Environment.ProcessorCount}, {RuntimeInformation.OSDescription}");
                foreach (bool verify in new[] { false, true })
                {
                    NativeClipUpload.VerifyLoadedTracks = verify;
                    Compare(verify);
                }

                ComparedCallerClip();
            }
            finally
            {
                NativeClipUpload.VerifyLoadedTracks = verified;
            }
        }

        // Clips loaded here are uploaded under the switch as it stands now.
        static (Skeleton, IReadOnlyList<AnimationClip>, BoneMask) Rig()
        {
            Skeleton skeleton = GltfLoader.LoadSkinned(RepositoryRig.Path).Skeleton!;
            return (skeleton, GltfLoader.LoadAnimations(RepositoryRig.Path), BoneMask.Subtree(skeleton, HalfSubtree(skeleton), 1f));
        }

        void Compare(bool verify)
        {
            (Skeleton skeleton, IReadOnlyList<AnimationClip> clips, BoneMask mask) = Rig();
            var managed = new Crowd(skeleton, clips, mask, AnimationEngine.Managed);
            var native = new Crowd(skeleton, clips, mask, AnimationEngine.Native);
            using var batched = new BatchCrowd(skeleton, clips, mask);

            // The batch has to do the same work as the calls, or its number says nothing.
            var check = new Crowd(skeleton, clips, mask, AnimationEngine.Native);
            using var checkBatch = new BatchCrowd(skeleton, clips, mask);
            for (int f = 0; f < 3; f++) { check.Frame(Dt); checkBatch.Frame(Dt); }
            bool same = checkBatch.LastPalettesEqual(check);

            Warm(() => { managed.Frame(Dt); native.Frame(Dt); batched.Frame(Dt); });

            Line($"-- loaded-track check {(verify ? "on" : "off")}: {Characters} characters, {skeleton.BoneCount} joints, "
                + $"{Frames} frames a sample, {Pairs} pairs, batch palettes equal the per-object ones: {same}");
            var sides = new (string Name, Action Frame)[]
            {
                ("csharp", () => managed.Frame(Dt)), ("native", () => native.Frame(Dt)), ("batch", () => batched.Frame(Dt)),
            };
            var samples = sides.ToDictionary(s => s.Name, _ => new List<double>());
            long crossed = native.Crossings;
            for (int pair = 0; pair < Pairs; pair++)
            {
                for (int i = 0; i < sides.Length; i++)
                {
                    (string name, Action frame) = sides[(pair & 1) == 0 ? i : sides.Length - 1 - i];
                    string load = Load();
                    double ms = Time(frame);
                    samples[name].Add(ms);
                    Line($"pair {pair} {name,-6} ms/frame {ms:F3} load {load}");
                }
            }

            double perCharacter = (double)(native.Crossings - crossed) / ((long)Pairs * Frames * Characters);
            Line($"crossings per character per frame: per object {perCharacter:F3}, batch {2.0 / Characters:F3}");
            foreach ((string name, List<double> values) in samples)
                Line($"{name}: median {Median(values):F3} ms/frame, range {values.Min():F3} to {values.Max():F3}");
            foreach (string name in new[] { "native", "batch" })
            {
                List<double> ratios = samples[name].Zip(samples["csharp"], (n, c) => n / c).ToList();
                Line($"{name}/csharp per pair: median {Median(ratios):F3}, range {ratios.Min():F3} to {ratios.Max():F3}");
            }
        }

        void ComparedCallerClip()
        {
            NativeClipUpload.VerifyLoadedTracks = false;
            (Skeleton skeleton, IReadOnlyList<AnimationClip> clips, _) = Rig();
            AnimationClip loaded = clips[0];
            var built = new AnimationClip(loaded.Name, loaded.Duration, loaded.Tracks.Select(t => new JointTrack(t.TargetNode)
            {
                Translation = t.Translation is { } a ? new Vector3Track([.. a.Times], [.. a.Values], a.Mode) : null,
                Rotation = t.Rotation is { } b ? new QuaternionTrack([.. b.Times], [.. b.Values], b.Mode) : null,
                Scale = t.Scale is { } c ? new Vector3Track([.. c.Times], [.. c.Values], c.Mode) : null,
            }).ToArray());
            foreach (AnimationClip clip in new[] { built, loaded })
            {
                Warm(() => NativeClipUpload.Of(clip, skeleton));
                var samples = new List<double>();
                for (int sample = 0; sample < 10; sample++)
                {
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 2000; i++) NativeClipUpload.Of(clip, skeleton);
                    samples.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds / 2000);
                }

                Line($"check of one {(ReferenceEquals(clip, built) ? "caller-built" : "loaded")} clip ({clip.Tracks.Count} "
                    + $"tracks): median {Median(samples):F2} us, range {samples.Min():F2} to {samples.Max():F2}, load {Load()}");
            }
        }

        // Between a finished palette in C# and the GPU, then whole frames of the native renderer.
        [Fact]
        public void FrameCostsAfterThePose()
        {
            if (Environment.GetEnvironmentVariable("KE_GPU_TESTS") != "1" || !NativeAvailable()) return;
            SkinnedGltfMesh mesh = GltfLoader.LoadSkinned(RepositoryRig.Path);
            Skeleton skeleton = mesh.Skeleton!;
            var player = new AnimationPlayer(skeleton, AnimationEngine.Managed);
            player.Play(GltfLoader.LoadAnimations(RepositoryRig.Path)[1]);
            player.Update(0.4f);
            Matrix4x4[] palette = player.BonePalette();
            Matrix4x4[] inverseBind = mesh.InverseBind;

            var copy = new Matrix4x4[palette.Length];
            var slots = new List<Matrix4x4>();
            var block = new byte[Characters * palette.Length * 64];
            Part("palette copy to the caller", () => { for (int i = 0; i < Characters; i++) palette.CopyTo(copy, 0); });
            Part("compose with inverse bind into 128 matrix slots", () =>
            {
                for (int i = 0; i < Characters; i++) Scene3D.ComposeBonesIntoSlot(slots, i, palette, inverseBind);
            });
            Part("copy of the composed bones into the packet", () =>
            {
                Span<Matrix4x4> into = MemoryMarshal.Cast<byte, Matrix4x4>(block.AsSpan());
                Span<Matrix4x4> from = CollectionsMarshal.AsSpan(slots);
                for (int i = 0; i < Characters; i++)
                    from.Slice(i * SkinningMath.MaxBonesPerDraw, palette.Length).CopyTo(into[(i * palette.Length)..]);
            });
            // The packet digest hashes every block byte by byte, in native prepare on every frame.
            ulong digest = 0;
            Part($"packet digest of {block.Length} bone bytes (the same loop in C#)", () =>
            {
                ulong hash = 14695981039346656037UL;
                foreach (byte value in block) hash = unchecked((hash ^ value) * 1099511628211UL);
                digest ^= hash;
            });
            Line($"digest {digest:x}");

            using var gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice device = gpu.GpuDevice;
            Line($"device {device.Capabilities.DeviceName}");
            foreach (int characters in new[] { 0, Characters })
                Draw(device, mesh, palette, characters);
        }

        void Draw(IGpuDevice device, SkinnedGltfMesh mesh, Matrix4x4[] palette, int characters)
        {
            var size = GpuTextureDescription.Texture2D(640, 360, GpuPixelFormat.R8G8B8A8UNorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
            using var texture = device.Factory.CreateTexture(size);
            using var target = device.Factory.CreateFramebuffer(null, texture);
            using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
            using var commands = device.Factory.CreateCommandList();
            SkinnedMeshHandle handle = scene.LoadSkinnedMesh(mesh);
            var draw = new List<double>();
            var prepare = new List<double>();
            var record = new List<double>();
            var whole = new List<double>();
            for (int frame = 0; frame < 130; frame++)
            {
                long start = Stopwatch.GetTimestamp();
                scene.Begin();
                for (int i = 0; i < characters; i++)
                    scene.DrawSkinned(handle, palette, Matrix4x4.CreateTranslation(i % 20 - 10, 0f, -(i / 20)), Color.White);
                long drawn = Stopwatch.GetTimestamp();
                scene.PrepareFrame(640, 360);
                long prepared = Stopwatch.GetTimestamp();
                using (GpuRecording.Open(device, commands, nameof(AnimationSpeedReport)))
                    scene.RenderInternal(commands, 640, 360, target);
                device.Submit(commands);
                long recorded = Stopwatch.GetTimestamp();
                device.WaitForIdle();
                if (frame < 30) continue;
                draw.Add(Stopwatch.GetElapsedTime(start, drawn).TotalMilliseconds);
                prepare.Add(Stopwatch.GetElapsedTime(drawn, prepared).TotalMilliseconds);
                record.Add(Stopwatch.GetElapsedTime(prepared, recorded).TotalMilliseconds);
                whole.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }

            Line($"frame of {characters}: draw calls {Median(draw):F3} ms, prepare {Median(prepare):F3} ms, record and "
                + $"submit {Median(record):F3} ms, whole with the GPU wait {Median(whole):F3} ms, load {Load()}");
        }

        void Part(string name, Action once)
        {
            Warm(once);
            var samples = new List<double>();
            for (int sample = 0; sample < 10; sample++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 20; i++) once();
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds / 20);
            }

            Line($"{name}: median {Median(samples):F3} ms a frame, range {samples.Min():F3} to {samples.Max():F3}, load {Load()}");
        }

        // Long enough for the runtime to count the calls and recompile the hot methods while the work runs.
        static void Warm(Action once)
        {
            long start = Stopwatch.GetTimestamp();
            do once();
            while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1.5));
        }

        static double Time(Action frame)
        {
            long start = Stopwatch.GetTimestamp();
            for (int f = 0; f < Frames; f++) frame();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds / Frames;
        }

        static double Median(List<double> values)
        {
            double[] sorted = values.Order().ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }

        bool NativeAvailable()
        {
            if (NativeLibraryGate.Probe().Status == NativeProbeStatus.Ready) return true;
            Line("no native library: nothing measured");
            return false;
        }

        void Line(string text)
        {
            output.WriteLine(text);
            if (Environment.GetEnvironmentVariable("KE_ANIMATION_SPEED_REPORT") is { Length: > 0 } file)
                File.AppendAllText(file, text + Environment.NewLine);
        }

        static string Load()
        {
            if (OperatingSystem.IsLinux()) return File.ReadAllText("/proc/loadavg").Split(' ')[0];
            if (!OperatingSystem.IsMacOS()) return "n/a";
            var loads = new double[3];
            return GetLoadAverage(loads, 3) > 0 ? loads[0].ToString("F1", CultureInfo.InvariantCulture) : "n/a";
        }

        [DllImport("libSystem.dylib", EntryPoint = "getloadavg")]
        static extern int GetLoadAverage([Out] double[] loads, int count);

        // The node whose subtree is closest to half the rig, standing for an upper body.
        static int HalfSubtree(Skeleton skeleton) => Enumerable.Range(0, skeleton.NodeCount).MinBy(root =>
        {
            BoneMask subtree = BoneMask.Subtree(skeleton, root, 1f);
            int size = Enumerable.Range(0, skeleton.NodeCount).Count(n => subtree.Weight(n) > 0f);
            return Math.Abs(size - skeleton.NodeCount / 2);
        });

        /// <summary>Each character is a crossfading player and a stack over it with one masked action.</summary>
        sealed class Crowd
        {
            readonly AnimationPlayer[] _players = new AnimationPlayer[Characters];
            readonly LayeredAnimator[] _stacks = new LayeredAnimator[Characters];
            readonly JointPose[] _locals;

            public Matrix4x4[][] Palettes { get; }

            public Crowd(Skeleton skeleton, IReadOnlyList<AnimationClip> clips, BoneMask mask, AnimationEngine engine)
            {
                _locals = new JointPose[skeleton.NodeCount];
                Palettes = Enumerable.Range(0, Characters).Select(_ => new Matrix4x4[skeleton.BoneCount]).ToArray();
                for (int i = 0; i < Characters; i++)
                {
                    var player = new AnimationPlayer(skeleton, engine);
                    player.Play(clips[i % clips.Count]);
                    player.Update(0.01f * i);
                    // A crossfade that outlives the measurement.
                    player.Play(clips[(i + 1) % clips.Count], 1e6f);
                    var stack = new LayeredAnimator(skeleton, engine);
                    stack.PlayAction(clips[(i + 2) % clips.Count], mask, 0.05f, 0.05f, 1f, hold: true);
                    _players[i] = player;
                    _stacks[i] = stack;
                }
            }

            public long Crossings => _players.Sum(p => (long)p.NativeCrossings) + _stacks.Sum(s => (long)s.NativeCrossings);

            public void Frame(float dt)
            {
                for (int i = 0; i < Characters; i++)
                {
                    _players[i].Update(dt);
                    _players[i].GetLocalPoses(_locals);
                    _stacks[i].SetBaseLocals(_locals);
                    _stacks[i].Update(dt);
                    _stacks[i].GetBonePalette(Palettes[i]);
                }
            }
        }

        /// <summary>The same crowd as two batch calls a frame: every player, then every stack over its player.</summary>
        sealed unsafe class BatchCrowd : IDisposable
        {
            readonly khaoz_animation_step[] _players = new khaoz_animation_step[Characters];
            readonly khaoz_animation_step[] _stacks = new khaoz_animation_step[Characters];
            readonly khaoz_animation_layer[] _layers = new khaoz_animation_layer[Characters];
            readonly khaoz_animation_action[] _actions = new khaoz_animation_action[Characters];
            readonly uint[] _order = new uint[1];
            readonly JointPose[] _locals;
            readonly Matrix4x4[] _palette;
            readonly int _joints;

            public BatchCrowd(Skeleton skeleton, IReadOnlyList<AnimationClip> clips, BoneMask mask)
            {
                int nodes = skeleton.NodeCount;
                _joints = skeleton.BoneCount;
                _locals = new JointPose[Characters * nodes];
                _palette = new Matrix4x4[Characters * _joints];
                NativeSkeletonUpload upload = NativeSkeletonUpload.Of(skeleton);
                ulong maskToken = NativeMaskUpload.Of(mask).Token;
                for (int i = 0; i < Characters; i++)
                {
                    AnimationClip from = clips[i % clips.Count], to = clips[(i + 1) % clips.Count];
                    AnimationClip act = clips[(i + 2) % clips.Count];
                    _players[i] = Step(upload, khaoz_animation_source.KHAOZ_ANIMATION_SOURCE_PLAYER,
                        khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_LOCALS);
                    _players[i].first_local = (uint)(i * nodes);
                    _players[i].player = new khaoz_animation_player
                    {
                        to_clip = NativeClipUpload.Of(to, skeleton)!.Token,
                        from_clip = NativeClipUpload.Of(from, skeleton)!.Token,
                        to_duration = to.Duration,
                        from_duration = from.Duration,
                        from_time = AnimationSampler.Wrap(0.01f * i, from.Duration),
                        blend_duration = 1e6f,
                        flags = (uint)(khaoz_animation_player_flags.KHAOZ_ANIMATION_PLAYER_LOOPS
                            | khaoz_animation_player_flags.KHAOZ_ANIMATION_PLAYER_BLENDING),
                    };
                    _stacks[i] = Step(upload, khaoz_animation_source.KHAOZ_ANIMATION_SOURCE_STACK,
                        khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_PALETTE);
                    _stacks[i].first_base = (uint)(i * nodes);
                    _stacks[i].first_joint = (uint)(i * _joints);
                    _stacks[i].first_layer = (uint)i;
                    _stacks[i].layer_count = 1;
                    _stacks[i].order_count = 1;
                    _stacks[i].first_action = (uint)i;
                    _stacks[i].action_count = 1;
                    _layers[i] = new khaoz_animation_layer
                    {
                        clip = NativeClipUpload.Of(act, skeleton)!.Token,
                        mask = maskToken,
                        duration = act.Duration,
                        speed = 1f,
                        first_reference = KhaozNative.KHAOZ_ANIMATION_NONE,
                    };
                    _actions[i] = new khaoz_animation_action
                    {
                        phase = (uint)khaoz_animation_phase.KHAOZ_ANIMATION_PHASE_FADE_IN,
                        flags = (uint)khaoz_animation_action_flags.KHAOZ_ANIMATION_ACTION_HOLD,
                        play_duration = act.Duration,
                        fade_in = 0.05f,
                        fade_out = 0.05f,
                        fade_out_start = MathF.Max(0.05f, act.Duration - 0.05f),
                    };
                }
            }

            static khaoz_animation_step Step(NativeSkeletonUpload skeleton, khaoz_animation_source source,
                khaoz_animation_output outputs)
            {
                var desc = new khaoz_animation_animator_desc
                {
                    size = (uint)sizeof(khaoz_animation_animator_desc),
                    version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                    skeleton = skeleton.Token,
                    fused = NativeFrameMath.FusedTransforms,
                };
                khaoz_animation_refusal refusal;
                ulong animator;
                int status = KhaozNative.khaoz_animation_animator_create(&desc, &animator, &refusal);
                AnimationCall.ThrowIfFailed(status, refusal);
                return new khaoz_animation_step
                {
                    animator = animator,
                    operation = (uint)khaoz_animation_operation.KHAOZ_ANIMATION_ADVANCE,
                    outputs = (uint)outputs,
                    source = (uint)source,
                    speed_multiplier = 1f,
                    first_base = KhaozNative.KHAOZ_ANIMATION_NONE,
                };
            }

            public void Frame(float dt)
            {
                Run(_players, dt, stacks: false);
                Run(_stacks, dt, stacks: true);
            }

            void Run(khaoz_animation_step[] steps, float dt, bool stacks)
            {
                for (int i = 0; i < steps.Length; i++) steps[i].dt = dt;
                _order[0] = 0;
                fixed (khaoz_animation_step* first = steps)
                fixed (khaoz_animation_layer* layers = _layers)
                fixed (khaoz_animation_action* actions = _actions)
                fixed (uint* order = _order)
                fixed (JointPose* locals = _locals)
                fixed (Matrix4x4* palette = _palette)
                {
                    var batch = new khaoz_animation_batch
                    {
                        size = (uint)sizeof(khaoz_animation_batch),
                        version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                        steps = first,
                        step_count = (uint)steps.Length,
                        step_stride = (uint)sizeof(khaoz_animation_step),
                        layer_stride = (uint)sizeof(khaoz_animation_layer),
                        action_stride = (uint)sizeof(khaoz_animation_action),
                    };
                    if (stacks)
                    {
                        batch.layers = layers;
                        batch.layer_count = (uint)_layers.Length;
                        batch.order = order;
                        batch.order_count = 1;
                        batch.actions = actions;
                        batch.action_count = (uint)_actions.Length;
                        batch.poses = (khaoz_animation_pose*)locals;
                        batch.pose_count = (uint)_locals.Length;
                        batch.palette = (float*)palette;
                        batch.joint_capacity = (uint)_palette.Length;
                    }
                    else
                    {
                        batch.locals = (khaoz_animation_pose*)locals;
                        batch.local_capacity = (uint)_locals.Length;
                    }

                    khaoz_animation_refusal refusal;
                    int status = KhaozNative.khaoz_animation_step_batch(&batch, &refusal);
                    AnimationCall.ThrowIfFailed(status, refusal);
                }
            }

            public bool LastPalettesEqual(Crowd crowd) => Enumerable.Range(0, Characters).All(i =>
                MemoryMarshal.AsBytes(_palette.AsSpan(i * _joints, _joints))
                    .SequenceEqual(MemoryMarshal.AsBytes(crowd.Palettes[i].AsSpan())));

            public void Dispose()
            {
                foreach (khaoz_animation_step step in _players.Concat(_stacks))
                {
                    khaoz_animation_refusal refusal;
                    int status = KhaozNative.khaoz_animation_release(step.animator, &refusal);
                    AnimationCall.ThrowIfFailed(status, refusal);
                }
            }
        }
    }
}
