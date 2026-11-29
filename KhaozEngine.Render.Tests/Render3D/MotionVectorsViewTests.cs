using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class MotionVectorsViewTests
{
    [Fact]
    public void TheViewIsBuiltOnlyWhenSelectedAndDrawsIntoTheFinalTarget()
    {
        using var harness = new MotionTestScene();
        var factory = (FakeGpuResourceFactory)harness.Device.Factory;
        MeshHandle box = harness.Scene.LoadMesh(MeshPrimitives.Box(1f));

        harness.Scene.ForceTemporalForTests = true;
        harness.Scene.Begin();
        harness.Scene.Draw(box, Matrix4x4.Identity);
        harness.Render();
        Assert.False(harness.Scene.MotionVectorsViewBuiltForTests);
        harness.Scene.ForceTemporalForTests = false;

        harness.Scene.DebugView = SceneDebugView.MotionVectors;
        harness.Scene.Begin();
        harness.Scene.Draw(box, Matrix4x4.Identity);
        harness.Render();

        Assert.True(harness.Scene.MotionVectorsViewBuiltForTests);
        FakeGraphicsPipelineRequest view = Assert.Single(factory.GraphicsPipelines,
            p => p.ProgramId == PostProgramIds.MotionVectorsView);
        Assert.Equal(harness.Target.Outputs.Colour, view.Description.Outputs.Colour);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AViewSelectedAfterTheFramesFirstRenderWaitsForTheNextFrame(bool temporalFrame)
    {
        // The frame fixes its debug view at its first render, beside its temporal state. A frame that was not temporal
        // has no motion target to sample, and a temporal one keeps drawing what its first render chose.
        using var harness = new MotionTestScene();
        MeshHandle box = harness.Scene.LoadMesh(MeshPrimitives.Box(1f));
        harness.Scene.ForceTemporalForTests = temporalFrame;
        harness.Scene.Begin();
        harness.Scene.Draw(box, Matrix4x4.Identity);
        harness.Render();

        harness.Scene.DebugView = SceneDebugView.MotionVectors;
        Assert.Null(Record.Exception(harness.Render));   // a second render of the same frame
        Assert.False(harness.Scene.MotionVectorsViewBuiltForTests);

        harness.Scene.Begin();
        harness.Scene.Draw(box, Matrix4x4.Identity);
        harness.Render();
        Assert.True(harness.Scene.MotionVectorsViewBuiltForTests);
    }

    /// <summary>A frame that does not draw the view drops it, so its resource set never outlives the motion target it
    /// samples, whether temporal rendering turns off with it or stays on for another requester.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFrameWithoutTheViewDropsIt(bool temporalStaysOn)
    {
        using var harness = new MotionTestScene();
        var factory = (FakeGpuResourceFactory)harness.Device.Factory;
        MeshHandle box = harness.Scene.LoadMesh(MeshPrimitives.Box(1f));
        void Frame()
        {
            harness.Scene.Begin();
            harness.Scene.Draw(box, Matrix4x4.Identity);
            harness.Render();
        }

        harness.Scene.ForceTemporalForTests = temporalStaysOn;
        harness.Scene.DebugView = SceneDebugView.MotionVectors;
        Frame();
        Frame();
        Assert.True(harness.Scene.MotionVectorsViewBuiltForTests);
        FakeTexture motion = Assert.Single(factory.Textures, t => !t.Disposed && t.Format == MotionMath.Format
            && factory.ResourceSets.Any(s => s.Resources.Contains(t)));
        FakeResourceSet[] viewSets = factory.ResourceSets.Where(s => s.Resources.Contains(motion)).ToArray();
        Assert.NotEmpty(viewSets);

        harness.Scene.DebugView = SceneDebugView.None;
        Frame();
        Assert.False(harness.Scene.MotionVectorsViewBuiltForTests);
        Assert.False(motion.Disposed);
        // The view goes to the scene's retire queue, because the last frame's commands may still read it.
        for (int i = 0; i <= GpuRetireQueue.DefaultFrameDelay; i++) Frame();
        Assert.All(viewSets, s => Assert.True(s.Disposed));
        Assert.Equal(!temporalStaysOn, motion.Disposed);
    }

    [Fact]
    public void TheShaderUsesTheViewThresholdsAndTestsOnlyUForBackground()
    {
        AssertBackgroundRule(SourceSweep.Render3DSource("Shaders/post/motionVectorsView.slang"));

        Assert.True(MotionMath.IsBackground(new Vector2(MotionMath.BackgroundThreshold + 1f, 0f)));
        Assert.True(MotionMath.IsBackground(new Vector2(-MotionMath.BackgroundThreshold - 1f, 0f)));
        Assert.False(MotionMath.IsBackground(new Vector2(0f, MotionMath.Sentinel)));
        Assert.False(MotionMath.IsBackground(new Vector2(MotionMath.BackgroundThreshold, 0f)));
    }

    static void AssertBackgroundRule(string source)
    {
        string[] lines = source.Split('\n');
        string background = AssertThreshold("BackgroundThreshold", MotionMath.BackgroundThreshold);
        AssertThreshold("FullBrightnessPixels", MotionVectorsView.FullBrightnessPixels);
        AssertThreshold("StillPixels", MotionVectorsView.StillPixels);
        // One use of the threshold and of its literal keeps a second channel cutoff out of the fragment.
        string test = Assert.Single(lines, line => Regex.IsMatch(line, @"\bBackgroundThreshold\b")
            && !line.Contains("static const", StringComparison.Ordinal));
        Assert.Equal("if (abs(motion.x) > BackgroundThreshold || magnitude < StillPixels)", test.Trim());
        Assert.Single(lines, line => line.Contains(background, StringComparison.Ordinal));

        string AssertThreshold(string name, float expected)
        {
            var pattern = new Regex($@"^\s*static\s+const\s+float\s+{name}\s*=\s*(\S+)\s*;\s*$");
            Match match = Assert.Single(lines.Select(line => pattern.Match(line)), m => m.Success);
            Assert.Equal(expected, float.Parse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture));
            return match.Groups[1].Value;
        }
    }
}
