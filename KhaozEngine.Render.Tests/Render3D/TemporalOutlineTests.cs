using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>Headless contracts for the edge outline ahead of the temporal resolve.</summary>
    public sealed class TemporalOutlineTests
    {
        [Theory]
        [InlineData("edge", false)]
        [InlineData("edgeTemporal", true)]
        public void Both_outline_programs_take_their_edge_test_from_the_shared_module(string program, bool temporal)
            => AssertSharedEdgeFeedsOutput(SourceSweep.Render3DSource($"Shaders/post/{program}.slang"), temporal);

        static void AssertSharedEdgeFeedsOutput(string source, bool temporal)
        {
            Assert.Matches(@"(?m)^\s*import\s+khaoz\.edge\s*;", source);
            Assert.Single(Regex.Matches(source, @"\bedgeWeight\s*\("));
            Assert.DoesNotMatch(@"\bfloat\s+linearizeDepth\s*\(", source);

            string fragment = FragmentBody(source);
            Assert.Single(Regex.Matches(fragment, @"\breturn\b"));
            Match assignment = Regex.Match(fragment, @"\bfloat\s+(?<weight>\w+)\s*=\s*edgeWeight\s*\([^;]*\)\s*;");
            Assert.True(assignment.Success, "The fragment must assign the shared edge weight.");

            string weight = Regex.Escape(assignment.Groups["weight"].Value);
            string blend = $@"float4\s*\(\s*lerp\s*\([^,;()]+,[^,;()]+,\s*{weight}\s*\)\s*,[^,;()]+\)";
            string output = fragment[(assignment.Index + assignment.Length)..];
            if (!temporal)
            {
                Assert.True(Regex.IsMatch(output, $@"\A\s*return\s+{blend}\s*;\s*\z"),
                    "The chain fragment must return a blend using the shared edge weight.");
                return;
            }

            Match targets = Regex.Match(output, $@"\A\s*\w+\s+(?<targets>\w+)\s*;\s*"
                + $@"(?:\k<targets>\s*\.\s*(?<field>\w+)\s*=\s*{blend}\s*;\s*){{2}}"
                + @"return\s+\k<targets>\s*;\s*\z");
            Assert.True(targets.Success, "The temporal fragment must return both blends using the shared edge weight.");
            Assert.Equal(new[] { "opaque", "scene" }, targets.Groups["field"].Captures
                .Select(field => field.Value).Order(StringComparer.Ordinal));
        }

        static string FragmentBody(string source)
        {
            Match opening = Regex.Match(source, @"\[\s*shader\s*\(\s*""fragment""\s*\)\s*\][^{;]*\{");
            Assert.True(opening.Success, "The shader must declare a fragment.");
            int start = opening.Index + opening.Length;
            int depth = 1;
            for (int i = start; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) return source[start..i];
            }
            throw new InvalidOperationException("The fragment body has no closing brace.");
        }

        [Theory]
        [InlineData(true, true, true)]
        [InlineData(false, true, false)]
        [InlineData(true, false, false)]
        public void TheOutlineRunsAheadOfTheResolveOnlyUnderTemporalAntiAliasing(bool outline, bool temporal, bool ahead)
        {
            var s = new PixelPostProcessSettings { Outline = outline };
            s.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal : AntiAliasing.Fxaa;
            Assert.Equal(ahead, PixelPostProcess.TemporalOutlineRuns(s));
            s.Pixelated = true;   // Pixelated refuses temporal anti-aliasing, so the chain keeps the outline
            Assert.False(PixelPostProcess.TemporalOutlineRuns(s));
        }

        [Fact]
        public void OnlyTheDisplayChainAfterTheResolveDropsItsOwnOutline()
        {
            using var device = new FakeGpuDevice();
            using var internalTargets = new RenderResources(device, 96, 64, hdrColor: true);
            using var displayTargets = new TemporalPostTargets(device);
            var s = new PixelPostProcessSettings { Outline = true };
            s.Quality.AntiAliasing = AntiAliasing.Temporal;
            Assert.False(PixelPostProcess.OutlineRunsInChain(s, displayTargets));
            // A later render inside a resolving frame runs the internal chain without a resolve, so it keeps it.
            Assert.True(PixelPostProcess.OutlineRunsInChain(s, internalTargets));

            s.Quality.AntiAliasing = AntiAliasing.Fxaa;
            Assert.True(PixelPostProcess.OutlineRunsInChain(s, internalTargets));
            s.Outline = false;
            Assert.False(PixelPostProcess.OutlineRunsInChain(s, internalTargets));
        }

        /// <summary>The pass is built on the first resolving frame with the outline on, as one draw into both internal
        /// pings through one pipeline with two colour outputs, and released again on the first resolving frame without
        /// the outline and on the first frame without the resolve.</summary>
        [Fact]
        public void TheSceneBuildsThePassOnlyWhileItRunsAndReleasesItAfter()
        {
            using var rig = new HeadlessSceneRig();
            Scene3D scene = rig.Scene;
            scene.Post.Outline = true;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
            rig.Frame(96, 64);
            rig.Frame(96, 64);
            Assert.False(scene.TemporalOutlineBuiltForTests);

            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            rig.Frame(96, 64);
            Assert.True(scene.TemporalOutlineBuiltForTests);
            int withOutline = scene.LastFrameStats.DrawCalls;
            FakeGraphicsPipelineRequest pipeline = Assert.Single(rig.Factory.GraphicsPipelines,
                p => p.ProgramId == PostProgramIds.EdgeTemporal);
            Assert.Equal(2, pipeline.Description.Outputs.Colour.Length);

            scene.Post.Outline = false;   // a resolving frame without the outline lets the pass go
            rig.Frame(96, 64);
            Assert.True(scene.ResolvedLastRenderForTests);
            Assert.False(scene.TemporalOutlineBuiltForTests);
            Assert.Equal(1, PixelPostProcess.TemporalOutlineDrawCalls);
            Assert.Equal(PixelPostProcess.TemporalOutlineDrawCalls, withOutline - scene.LastFrameStats.DrawCalls);

            scene.Post.Outline = true;
            rig.Frame(96, 64);
            Assert.True(scene.TemporalOutlineBuiltForTests);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;   // so does a frame without the resolve
            rig.Frame(96, 64);
            Assert.False(scene.ResolvedLastRenderForTests);
            Assert.False(scene.TemporalOutlineBuiltForTests);
        }

        /// <summary>Releasing the pass retires its objects rather than dropping them: the framebuffer over the two
        /// internal pings and the set it reads outlive the release until the retire queue frees them some frames later,
        /// and then they are disposed. Clearing the fields alone would leave both alive for ever.</summary>
        [Fact]
        public void ReleasingThePassRetiresItsFramebufferAndSet()
        {
            using var rig = new HeadlessSceneRig();
            Scene3D scene = rig.Scene;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            rig.Frame(96, 64);
            rig.Frame(96, 64);
            Assert.False(scene.InternalPingsAllocatedForTests);

            // The outline turns on: the internal pings and the pass are made on this frame.
            int framebuffers = rig.Factory.Framebuffers.Count, sets = rig.Factory.ResourceSets.Count;
            scene.Post.Outline = true;
            rig.Frame(96, 64);
            Assert.True(scene.TemporalOutlineBuiltForTests);
            List<FakeFramebuffer> made = rig.Factory.Framebuffers.GetRange(framebuffers,
                rig.Factory.Framebuffers.Count - framebuffers);
            // The pings each get a framebuffer of their own, and the pass's writes the two of them.
            IGpuTexture[] pings = made.Where(f => f.Colour.Length == 1).Select(f => f.Colour[0]).ToArray();
            Assert.Equal(2, pings.Length);
            FakeFramebuffer targets = Assert.Single(made, f => f.Colour.Length == 2
                && ReferenceEquals(f.Colour[0], pings[0]) && ReferenceEquals(f.Colour[1], pings[1]));
            // Its set is the one of six bindings that ends with a texture, the opaque copy, and names no ping.
            FakeResourceSet set = Assert.Single(rig.Factory.ResourceSets.Skip(sets), r => r.Resources.Length == 6
                && r.Resources[5] is IGpuTexture && !r.Resources.Any(x => pings.Contains(x)));

            scene.Post.Outline = false;
            rig.Frame(96, 64);
            Assert.False(scene.TemporalOutlineBuiltForTests);
            Assert.False(targets.Disposed || set.Disposed, "the release destroyed what the last frame may still read");
            for (int i = 0; i < GpuRetireQueue.DefaultFrameDelay + 1; i++) rig.Frame(96, 64);
            Assert.True(targets.Disposed, "the pass's framebuffer was never freed");
            Assert.True(set.Disposed, "the pass's set was never freed");
        }

        /// <summary>Under the resolve the internal ping pair is free of the post chain, which runs on the display
        /// targets, so the outline ahead of the resolve writes it. The pair is held only while the outline runs there,
        /// and turning the outline off lets it go again.</summary>
        [Fact]
        public void TheResolveHoldsTheInternalPingsOnlyWhileTheOutlineRunsAheadOfIt()
        {
            using var rig = new HeadlessSceneRig();
            Scene3D scene = rig.Scene;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            rig.Frame(96, 64);
            rig.Frame(96, 64);
            Assert.True(scene.ResolvedLastRenderForTests);
            Assert.False(scene.InternalPingsAllocatedForTests);

            scene.Post.Outline = true;
            rig.Frame(96, 64);
            Assert.True(scene.ResolvedLastRenderForTests);
            Assert.True(scene.InternalPingsAllocatedForTests, "the outline ahead of the resolve has no target to write");

            scene.Post.Outline = false;
            rig.Frame(96, 64);
            Assert.False(scene.InternalPingsAllocatedForTests);
        }
    }
}
