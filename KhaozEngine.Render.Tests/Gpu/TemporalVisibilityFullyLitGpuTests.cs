using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalVisibilityFullyLitGpuTests(ITestOutputHelper output) : TemporalResolveGpuFacts
{
    [GpuTheory]
    [InlineData(TemporalUpscale.Native, 0, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, 0, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Native, 1, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, 1, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Native, 2, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, 2, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Native, 0, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Quality, 0, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Native, 1, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Quality, 1, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Native, 2, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Quality, 2, TemporalHistoryDetail.Fine)]
    public void CertifiedScenesMatchTheCheckAndBothEntriesOnEveryHistoryByte(TemporalUpscale preset, int scene, TemporalHistoryDetail detail)
    {
        // Four independent histories must advance in lockstep. None can share the scene whose bytes it checks.
        var stages = new FrontStage[4];
        var fixtures = new TemporalFixture[4];
        var draws = new Action<Scene3D, int>[4];
        try
        {
            for (int i = 0; i < fixtures.Length; i++)
            {
                var stage = stages[i] = new FrontStage(320, 180, 4.5f);
                var fx = fixtures[i] = new TemporalFixture(320, 180, s =>
                {
                    stage.Setup(s, AntiAliasing.Temporal, preset);
                    s.Post.Temporal.HistoryDetail = detail;
                    s.Post.Quality.Shadows.Mode = ShadowMode.Off;
                    s.Post.Outline = scene == 2;
                }, RendererKind.Managed);
                if (i >= 2 && detail == TemporalHistoryDetail.Display)
                    TemporalTestResolve.Install(fx, TemporalTestResolve.ForceChecked);
                fx.Scene.TemporalResolveEntryForTests = i % 2 == 0 ? TemporalResolveEntry.Fused : TemporalResolveEntry.Split;
                draws[i] = scene == 0 ? TemporalResolveCostPerfGpuTests.BoxesScene(stage)
                    : TemporalResolveCostPerfGpuTests.FieldScene(stage);
            }
            output.WriteLine($"{fixtures[0].Device.Backend} {fixtures[0].Device.Capabilities.DeviceName}, {preset}, scene {scene}");
            var oracle = Oracle(fixtures[0].Device);
            for (int frame = 0; frame < 24; frame++)
            {
                for (int i = 0; i < fixtures.Length; i++)
                {
                    TemporalFixture fx = fixtures[i];
                    fx.Frames(1, draws[i]);
                    TemporalResolveRenderer renderer = fx.Scene.TemporalResolveRendererForTests!;
                    Assert.True(renderer.LastCurrentVisibilityFullyLit);
                    // Fine frames stay certified but never skip the decision: one program serves both states.
                    Assert.Equal(frame > 0 && detail == TemporalHistoryDetail.Display, renderer.LastVisibilityDecisionSkipped);
                    Assert.All(TemporalVisibilityHistoryGpuTests.Read(fx.Device, fx.Scene.ResolvedVisibilityTarget!),
                        b => Assert.Equal(255, b));
                }
                TemporalFullyLitHistoryOracle.Snapshot[] samples = Array.ConvertAll(fixtures,
                    TemporalFullyLitHistoryOracle.Snapshot.Read);
                oracle.Report(frame, "fused certified vs check", samples[0], samples[2]);
                oracle.Report(frame, "split certified vs check", samples[1], samples[3]);
                oracle.Report(frame, "certified fused vs split", samples[0], samples[1], entryComparison: true);
                if (detail == TemporalHistoryDetail.Fine)
                {
                    byte[][] fine = Array.ConvertAll(fixtures, fx => Bytes(fx.Device,
                        fx.Scene.TemporalHistory.DetailStore!.Color(fx.Scene.TemporalHistory.WriteIndex)));
                    Assert.NotEmpty(fine[0]);
                    string[] names = ["fused certified", "split certified", "fused check", "split check"];
                    // One compiled program serves all four fixtures, so every stored byte agrees on every device.
                    for (int i = 1; i < fine.Length; i++)
                    {
                        try
                        {
                            TemporalHistorySample.Exact(frame, $"{names[0]} vs {names[i]} fine store", fine[0], fine[i]);
                        }
                        catch (Xunit.Sdk.XunitException)
                        {
                            ReportFineProducers(frame, fixtures, samples, fine, i);
                            throw;
                        }
                        TemporalHistorySample.Exact(frame, $"{names[0]} vs {names[i]} colour", samples[0].Colour, samples[i].Colour);
                        TemporalHistorySample.Exact(frame, $"{names[0]} vs {names[i]} state", samples[0].State, samples[i].State);
                    }
                }
            }
            oracle.AssertComplete();
        }
        finally { foreach (TemporalFixture? fx in fixtures) fx?.Dispose(); }
    }

    [GpuTheory]
    [InlineData(TemporalUpscale.Native, 0, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Native, 0, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Quality, 0, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, 0, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Native, 1, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Native, 1, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Quality, 1, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, 1, TemporalHistoryDetail.Fine)]
    public void DebugViewsAndCountReevaluationMatchTheForcedCheck(TemporalUpscale preset, int choice, TemporalHistoryDetail detail)
    {
        var a = new FrontStage(160, 90, 4.5f);
        var b = new FrontStage(160, 90, 4.5f);
        using var checkedContext = GpuDeviceContext.CreateHeadless();
        var trace = new TemporalSubmittedPrograms();
        using var selected = new TemporalFixture(160, 90, s => a.Setup(s, AntiAliasing.Temporal, preset),
            RendererKind.Managed);
        using var checkedFx = new TemporalFixture(160, 90, s => b.Setup(s, AntiAliasing.Temporal, preset),
            trace.Record(checkedContext.GpuDevice), renderer: RendererKind.Managed);
        selected.Scene.Post.Temporal.HistoryDetail = checkedFx.Scene.Post.Temporal.HistoryDetail = detail;
        if (detail == TemporalHistoryDetail.Display)
        {
            TemporalTestResolve.Install(checkedFx, TemporalTestResolve.ForceChecked);
            checkedFx.RecordSteps();
        }
        selected.Scene.TemporalResolveEntryForTests = checkedFx.Scene.TemporalResolveEntryForTests = (TemporalResolveEntry)choice;
        var drawA = TemporalResolveCostPerfGpuTests.FieldScene(a);
        var drawB = TemporalResolveCostPerfGpuTests.FieldScene(b);
        var oracle = Oracle(selected.Device);
        // Frames 0 to 5 cycle History, Disocclusion and Reactive. Shimmer, whose score reads the shadow gate only in
        // the checked program, takes the rest. The record steps 1 / PhaseCount a frame, 1/18 at Quality, so shadows
        // stay off for one jitter cycle first and the field shimmers at every preset. Shadows then go on and off over
        // two frames, where both fixtures run the check and the visibility moves. On the last frame the selected
        // fixture skips the decision and runs the program without the gate. The visibility is fully lit there and on
        // the frame before, so the gate finds no change and both images still agree. WARP's separately compiled
        // Shimmer images use the history oracle's software colour bound. Every other image remains byte-exact.
        // The warm-up frames skip the decision the same way.
        int shadowsOn = 6 + TemporalJitter.PhaseCount(TemporalSettings.DisplayOverInternal(preset));
        int last = shadowsOn + 2;
        SceneDebugView[] cycle = [SceneDebugView.History, SceneDebugView.Disocclusion, SceneDebugView.Reactive];
        for (int frame = 0; frame <= last; frame++)
        {
            selected.Scene.Post.Quality.Shadows.Mode = checkedFx.Scene.Post.Quality.Shadows.Mode
                = frame == 3 || frame == shadowsOn ? ShadowMode.ShadowMap : ShadowMode.Off;
            selected.Scene.DebugView = checkedFx.Scene.DebugView = frame < 6 ? cycle[frame % 3] : SceneDebugView.Shimmer;
            selected.Scene.RequestTemporalCounts();
            checkedFx.Scene.RequestTemporalCounts();
            byte[] selectedImage = selected.Frame(drawA), checkedImage = checkedFx.Frame(drawB);
            if (selected.Scene.DebugView == SceneDebugView.Shimmer && TemporalDeviceClass.IsWarp(selected.Device))
            {
                Assert.Equal(selectedImage.Length, checkedImage.Length);
                var difference = new TemporalFullyLitHistoryOracle.Difference();
                for (int i = 0; i < selectedImage.Length; i++)
                    difference.Add(selectedImage[i] / 255f, checkedImage[i] / 255f, selectedImage[i], checkedImage[i],
                        $"f{frame} ({i / 4 % 160},{i / 4 / 160}) c{i % 4}", half: false);
                output.WriteLine($"frame {frame} WARP Shimmer debug image: {difference}");
                Assert.True(TemporalSoftwareCompileDivergenceRule.Allows(difference.Worst, difference.Count,
                    difference.Compared), $"frame {frame}: Shimmer debug image exceeds the software colour bound: {difference}");
            }
            else TemporalHistorySample.Exact(frame, "debug image", selectedImage, checkedImage);
            if (frame == last)
            {
                if (detail == TemporalHistoryDetail.Display)
                    RequireForcedCheckedDraws(checkedFx, trace, preset, (TemporalResolveEntry)choice);
                // Two blank Shimmer images would also agree, so both must mark the field's shimmering texels.
                int selectedTinted = TintedPixels(selectedImage), checkedTinted = TintedPixels(checkedImage);
                output.WriteLine($"frame {frame} shimmer tinted pixels: selected {selectedTinted}, checked {checkedTinted}");
                Assert.True(selectedTinted > 0, "the selected fixture's Shimmer view must tint the field");
                Assert.True(checkedTinted > 0, "the checked fixture's Shimmer view must tint the field");
            }
            oracle.Report(frame, "debug and counts", TemporalFullyLitHistoryOracle.Snapshot.Read(selected),
                TemporalFullyLitHistoryOracle.Snapshot.Read(checkedFx));
            Assert.Equal(detail == TemporalHistoryDetail.Display
                && (frame is 1 or 2 or 5 || frame >= 6 && frame != shadowsOn && frame != shadowsOn + 1),
                selected.Scene.TemporalResolveRendererForTests!.LastVisibilityDecisionSkipped);
            Assert.Equal(selected.Scene.LastTemporalDiagnostics.DisoccludedPixels, checkedFx.Scene.LastTemporalDiagnostics.DisoccludedPixels);
            Assert.Equal(selected.Scene.LastTemporalDiagnostics.ReactivePixels, checkedFx.Scene.LastTemporalDiagnostics.ReactivePixels);
            Assert.Equal(selected.Scene.LastTemporalDiagnostics.ClippedPixels, checkedFx.Scene.LastTemporalDiagnostics.ClippedPixels);
        }
        oracle.AssertComplete();
        Assert.True(selected.Scene.TemporalCountReadbacksForTests > 0);
        Assert.True(selected.Scene.TemporalDebugViewBuiltForTests);

        static int TintedPixels(byte[] rgba)
        {
            int tinted = 0;
            for (int y = 0; y < 90; y++)
                for (int x = 0; x < 160; x++)
                    if (ShimmerViewTint.BlueExcess(rgba, 160, x, y) >= ShimmerViewTint.Tinted) tinted++;
            return tinted;
        }
    }

    static void RequireForcedCheckedDraws(TemporalFixture fixture, TemporalSubmittedPrograms trace,
        TemporalUpscale preset, TemporalResolveEntry entry)
    {
        var renderer = fixture.Scene.TemporalResolveRendererForTests!;
        Assert.True(renderer.LastVisibilityDecisionSkipped);
        string resolve = entry == TemporalResolveEntry.Fused ? "temporal.resolve"
            : preset == TemporalUpscale.Native ? "temporal.accumulate-display" : "temporal.accumulate";
        foreach (string id in new[] { resolve, "temporal.debug", "temporal.probe" })
        {
            var bound = trace.RequireDraw(fixture, id, "checked");
            Assert.Equal(id.StartsWith("temporal.accumulate", StringComparison.Ordinal) ? 15 : 12, bound.Resources.Length);
            Assert.Same(fixture.Scene.ResolvedVisibilityTarget, bound.Resources[^3]);
            Assert.Same(renderer.VisibilityHistory.Texture(fixture.Scene.TemporalHistory.ReadIndex), bound.Resources[^2]);
            Assert.IsAssignableFrom<IGpuBuffer>(bound.Resources[^1]);
        }
        if (entry == TemporalResolveEntry.Fused)
            trace.RequireDraw(fixture, "temporal.depth-store", "");
        else
            trace.RequireDraw(fixture, "temporal.prepare", "");
    }

    [GpuTheory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void OnlyTheOwnedFallbackCanCertifyAnAllWhiteSyntheticResolve(int choice, bool fallback)
    {
        using var rig = new Rig();
        using GpuRetireQueue retired = GpuRetireQueue.Create(rig.Device);
        rig.Renderer.SelectEntry((TemporalResolveEntry)choice, retired);
        using IGpuTexture signal = rig.Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            N, N, GpuPixelFormat.R8UNorm, GpuTextureUsage.Sampled));
        rig.Fill(Grey((x, _) => Ramp(x)), Grey((x, _) => Ramp(x)), Motion((_, _) => Vector2.Zero));
        for (int frame = 0; frame < 3; frame++)
        {
            var bytes = new byte[N * N];
            if (frame < 2 || fallback) Array.Fill(bytes, byte.MaxValue);
            rig.Device.UpdateTexture(signal, bytes, 0, 0, N, N);
            rig.BeginFrame();
            rig.Resolve(Uniforms(frame > 0), fallback ? null : signal);
            Assert.Equal(bytes, TemporalVisibilityHistoryGpuTests.Read(rig.Device,
                rig.Renderer.VisibilityHistory.Texture(rig.History.WriteIndex)));
            Assert.Equal(fallback, rig.Renderer.LastCurrentVisibilityFullyLit);
            Assert.Equal(fallback && frame > 0, rig.Renderer.LastVisibilityDecisionSkipped);
            rig.History.MarkValidAfterFrame();
        }
    }

    void ReportFineProducers(int frame, TemporalFixture[] fixtures, TemporalFullyLitHistoryOracle.Snapshot[] samples,
        byte[][] fine, int divergent)
    {
        TemporalFixture left = fixtures[0], right = fixtures[divergent];
        TemporalHistory leftHistory = left.Scene.TemporalHistory, rightHistory = right.Scene.TemporalHistory;
        TemporalDetailStore leftFine = leftHistory.DetailStore!, rightFine = rightHistory.DetailStore!;
        IGpuTexture atlas = leftFine.Color(leftHistory.WriteIndex);
        int atlasTexelBytes = TexelBytes(atlas.Format);
        int first = 0;
        while (fine[0][first] == fine[divergent][first]) first++;
        int texel = first / atlasTexelBytes;
        int x = texel % (int)atlas.Width, y = texel / (int)atlas.Width;
        int childIndex = (x & 1) + 2 * (y & 1);
        IGpuTexture copySource = leftFine.ChildForTests(childIndex);
        int childTexelBytes = TexelBytes(copySource.Format);
        int childOffset = childTexelBytes * (y / 2 * (int)copySource.Width + x / 2);
        output.WriteLine($"fine-producer frame={frame} target=atlas ({x},{y}) byte={first}, copy-source=child{childIndex}");
        Pair("atlas", fine[0], fine[divergent]);
        AtlasAgain(0, leftFine.Color(leftHistory.WriteIndex), divergent);
        AtlasAgain(divergent, rightFine.Color(rightHistory.WriteIndex), 0);
        Pair("display colour", samples[0].Colour, samples[divergent].Colour);
        Pair("display state", samples[0].State, samples[divergent].State);
        Pair("depth store", samples[0].Depth, samples[divergent].Depth);
        Pair("visibility store", samples[0].Visibility, samples[divergent].Visibility);
        output.WriteLine($"fine-producer frame={frame} atlas slots fixture0={leftHistory.ReadIndex}/{leftHistory.WriteIndex}"
            + $" fixture{divergent}={rightHistory.ReadIndex}/{rightHistory.WriteIndex} (read/write)");
        if (frame > 0)
            Pair("previous atlas", Bytes(left.Device, leftFine.Color(leftHistory.ReadIndex)),
                Bytes(right.Device, rightFine.Color(rightHistory.ReadIndex)));
        Pair("classification", Bytes(left.Device, leftFine.ClassificationForTests),
            Bytes(right.Device, rightFine.ClassificationForTests));
        for (int child = 0; child < 4; child++)
        {
            byte[] a = Bytes(left.Device, leftFine.ChildForTests(child));
            byte[] b = Bytes(right.Device, rightFine.ChildForTests(child));
            Pair($"resolve child{child}", a, b);
            if (child != childIndex) continue;
            Sample(0, a);
            Sample(divergent, b);
        }

        void Pair(string plane, byte[] a, byte[] b)
        {
            int count = 0, firstByte = -1;
            for (int j = 0; j < a.Length; j++)
            {
                if (a[j] == b[j]) continue;
                if (firstByte < 0) firstByte = j;
                count++;
            }
            output.WriteLine($"fine-producer frame={frame} plane={plane} fixture0/fixture{divergent}"
                + $" differs={count}/{a.Length} first={firstByte}");
        }

        void AtlasAgain(int fixture, IGpuTexture texture, int other) => output.WriteLine(
            $"fine-producer frame={frame} fixture{fixture} atlas against fixture{other}, " + TextureSecondRead.Describe(
                fine[fixture], Bytes(fixtures[fixture].Device, texture), fine[other], atlasTexelBytes, ..));

        void Sample(int fixture, byte[] child)
        {
            string childValue = Convert.ToHexString(child.AsSpan(childOffset, childTexelBytes));
            string atlasValue = Convert.ToHexString(fine[fixture].AsSpan(texel * atlasTexelBytes, atlasTexelBytes));
            output.WriteLine($"fine-producer frame={frame} fixture{fixture} child{childIndex}={childValue} atlas={atlasValue}");
        }
    }

    TemporalFullyLitHistoryOracle Oracle(IGpuDevice device) => TemporalFullyLitHistoryOracle.For(output, device);

    static int TexelBytes(GpuPixelFormat format) => format switch
    {
        GpuPixelFormat.R16G16B16A16Float => 8,
        GpuPixelFormat.R16G16Float or GpuPixelFormat.R32Float => 4,
        GpuPixelFormat.R8UNorm => 1,
        _ => throw new InvalidOperationException($"Unexpected history format {format}"),
    };

    internal static byte[] Bytes(IGpuDevice device, IGpuTexture source)
    {
        int stride = TexelBytes(source.Format);
        using IGpuTexture staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            source.Width, source.Height, source.Format, GpuTextureUsage.Staging));
        using IGpuCommandList commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(TemporalVisibilityFullyLitGpuTests))) commands.CopyTexture(source, staging);
        device.Submit(commands);
        device.WaitForIdle();
        int rowBytes = checked((int)source.Width * stride);
        var bytes = new byte[checked(rowBytes * (int)source.Height)];
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            for (int y = 0; y < source.Height; y++)
                Marshal.Copy(map.Data + checked(y * (int)map.RowPitch), bytes, y * rowBytes, rowBytes);
        }
        finally { device.Unmap(staging); }
        return bytes;
    }
}
