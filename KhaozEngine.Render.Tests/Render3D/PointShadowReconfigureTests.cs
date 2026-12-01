using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>
/// WHEN the point-shadow atlas is allocated, reshaped and released, device-free. Every one of those is frame
/// BOUNDARY work, so the observable here is a one-frame delay: the frame that first asks for a map renders
/// without one and the next frame carries it.
/// <para>
/// That delay is the whole point rather than a wart. An allocation is two textures, a framebuffer, four pipelines
/// and a rebuild of every material set in the scene, and the rebuild carries a <c>WaitForIdle</c>. Doing it with
/// the frame's command list open stalls the device mid-recording and swaps the sets the model pass is about to
/// bind. The cascade atlas has taken exactly this route since it grew a live reconfigure, and these tests are
/// that file's tests one feature over.
/// </para>
/// </summary>
public sealed class PointShadowReconfigureTests
{
    [Fact]
    public void TheFirstRequestRendersUnshadowedAndTheFrameAfterItCarriesTheAtlas()
    {
        using var rig = new ReconfigureRig();

        // Nothing has asked, so nothing is allocated. This is the state a game that never uses point shadows
        // stays in for its whole life.
        Assert.Null(rig.Scene.PointShadowTexture);
        Assert.False(rig.Scene.ResolvedPointShadows.Enabled);

        rig.RenderFrame(LightShadow.Static(1));

        // The frame recorded what it wanted and rendered without it. No atlas, no light carrying a map.
        Assert.Null(rig.Scene.PointShadowTexture);
        Assert.False(rig.Scene.ResolvedPointShadows.Enabled);
        Assert.Equal(0, rig.Scene.PointShadowedLights);
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.RenderFrame(LightShadow.Static(1));

        Assert.NotNull(rig.Scene.PointShadowTexture);
        Assert.Equal(new PointShadowResolution(true, 256, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
    }

    [Fact]
    public void AFrameThatAsksForNothingAllocatesNothingHoweverManyOfThemThereAre()
    {
        using var rig = new ReconfigureRig();

        for (int i = 0; i < 4; i++) rig.RenderFrame(LightShadow.None);

        Assert.Null(rig.Scene.PointShadowTexture);
        Assert.False(rig.Scene.ResolvedPointShadows.Enabled);
        Assert.False(rig.Scene.ResolvedPointShadows.Degraded);
        Assert.Equal("", rig.Scene.ResolvedPointShadows.Reason);
    }

    [Fact]
    public void MutatingTheSettingsInPlaceIsPickedUpAtTheNextBoundary()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        IGpuTexture? first = rig.Scene.PointShadowTexture;

        rig.Settings.PointShadows.FaceResolution = 128;
        rig.RenderFrame(LightShadow.Static(1));

        // The field is the documented way to tune this, so it has to reach the atlas without a request call.
        Assert.Equal(new PointShadowResolution(true, 128, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.NotSame(first, rig.Scene.PointShadowTexture);
        // A new texture means the old rows went with it, so the light re-renders rather than sampling a row that
        // no longer exists.
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    [Fact]
    public void ARequestedBudgetIsClonedAndAppliedAtTheNextBoundaryAndNotBefore()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        var requested = new PointShadowSettings { FaceResolution = 128, MaxShadowedLights = 4 };

        rig.Scene.RequestPointShadowSettings(requested);

        Assert.Equal(new PointShadowResolution(true, 256, 8, false, null), rig.Scene.ResolvedPointShadows);

        // Mutating the caller's object after the call must not reach the scene, which is what the clone buys.
        requested.FaceResolution = 1024;
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Equal(new PointShadowResolution(true, 128, 5, false, null), rig.Scene.ResolvedPointShadows);
        Assert.NotSame(requested, rig.Settings.PointShadows);
    }

    [Fact]
    public void DisablingReleasesTheAtlasAndEnablingBringsItBack()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        Assert.NotNull(rig.Scene.PointShadowTexture);

        rig.Scene.RequestPointShadowSettings(new PointShadowSettings { Enabled = false });
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Null(rig.Scene.PointShadowTexture);
        Assert.Equal(new PointShadowResolution(false, 0, 0, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(0, rig.Scene.PointShadowedLights);

        // And back on: one frame to ask, one to have it, exactly as the first time.
        rig.Scene.RequestPointShadowSettings(new PointShadowSettings());
        rig.RenderFrame(LightShadow.Static(1));
        Assert.Null(rig.Scene.PointShadowTexture);
        rig.RenderFrame(LightShadow.Static(1));
        Assert.NotNull(rig.Scene.PointShadowTexture);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// A game's quality menu calls <see cref="Scene3D.RequestShadowMapDetail"/> and nothing else, so the point
    /// atlas has to ride it. Without this the point half of a shadow setting would need a restart, which is the
    /// same bug the cascade half already had and fixed.
    /// </summary>
    [Fact]
    public void RequestShadowMapDetailCarriesThePointProfile()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));

        rig.Scene.RequestShadowMapDetail(ShadowMapDetail.High);
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Equal(new PointShadowResolution(true, 384, 12, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.Scene.RequestShadowMapDetail(ShadowMapDetail.Low);
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Null(rig.Scene.PointShadowTexture);
        Assert.False(rig.Scene.ResolvedPointShadows.Enabled);
        Assert.Equal(0, rig.Scene.PointShadowedLights);

        rig.Scene.RequestShadowMapDetail(ShadowMapDetail.Default);
        rig.RenderFrame(LightShadow.Static(1));
        rig.RenderFrame(LightShadow.Static(1));
        Assert.Equal(new PointShadowResolution(true, 256, 8, false, null), rig.Scene.ResolvedPointShadows);
    }

    /// <summary>
    /// THE REFUSAL IS ANSWERED ONCE. A device that cannot allocate the wanted layout is not going to start being
    /// able to, so retrying every boundary costs two textures, four pipelines and the whole transaction a frame
    /// forever, for the same answer and with nothing on screen saying so. The previous layout carries on
    /// rendering, the resolution says it is degraded and why, and the log says it once.
    /// </summary>
    [Fact]
    public void ARefusedLayoutKeepsThePreviousOneAndIsNotRetried()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        IGpuTexture? live = rig.Scene.PointShadowTexture;

        rig.FailTheNextResourceSetCreate();
        rig.Scene.RequestPointShadowSettings(new PointShadowSettings { FaceResolution = 512 });
        rig.RenderFrame(LightShadow.Static(1));

        PointShadowResolution refused = rig.Scene.ResolvedPointShadows;
        Assert.True(refused.Degraded);
        Assert.Contains("512", refused.Reason, StringComparison.Ordinal);
        Assert.Contains("256", refused.Reason, StringComparison.Ordinal);
        // The scene kept what it had, so the light it was already shadowing is still shadowed.
        Assert.Same(live, rig.Scene.PointShadowTexture);
        Assert.True(refused.Enabled);
        Assert.Equal(256, refused.FaceResolution);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
        Assert.Single(rig.Logger.Errors);

        int textures = rig.TextureCount;
        rig.RenderFrame(LightShadow.Static(1));
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Equal(textures, rig.TextureCount);
        Assert.Equal(refused, rig.Scene.ResolvedPointShadows);
        Assert.Single(rig.Logger.Errors);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// A RESHAPE WHOSE REBIND FAILS KEEPS THE PREVIOUS ATLAS, ALLOCATED AND BOUND. The two halves of a reshape
    /// can each be refused, and an allocation refusal was always safe because it never touched the live pair. A
    /// rebind refusal was not: the live pair had already been freed to make room for the new one, so the failure
    /// landed with every receiver set naming a texture that no longer existed and no fallback that could be built
    /// under the same pressure that caused the failure. The order now matches the cascade replacement's, which
    /// builds, binds and only then retires, so this case is the allocation case again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReshapeWhoseRebindFailsKeepsThePreviousAtlasBoundAndShadowing(bool refuseCleanup)
    {
        using var rig = new ReconfigureRig();
        var texture = rig.Scene.LoadTexture([255, 255, 255, 255], 1, 1);
        rig.Scene.LoadMesh(MeshPrimitives.Box(1f), texture);
        rig.RenderTwoFrames(LightShadow.Static(1));
        var live = (FakeTexture)rig.Scene.PointShadowTexture!;
        int texturesBefore = rig.TextureCount;
        int setsBefore = rig.Factory.ResourceSets.Count;
        int pipelinesBefore = rig.Factory.Pipelines.Count;
        bool setupPending = false;
        bool? setupPendingAtRelease = null;
        rig.Device.OnWaitForIdle = () => setupPending = false;
        rig.Factory.ResourceSetCreationFailure = description =>
        {
            if (rig.Factory.Textures.ElementAtOrDefault(texturesBefore) is not { } candidate
                || !description.Resources.Contains(candidate)) return null;
            var receivers = rig.Factory.ResourceSets.Skip(setsBefore)
                .Where(set => set.Resources.Contains(candidate)).ToArray();
            if (receivers.Length < 2) return null;
            setupPending = true;
            candidate.OnDispose = () => setupPendingAtRelease = setupPending;
            if (refuseCleanup)
                receivers[0].OnDispose = () => throw new InvalidOperationException("refused receiver disposal");
            return new InvalidOperationException("refused receiver allocation");
        };
        rig.Settings.PointShadows.FaceResolution = 384;
        rig.RenderFrame(LightShadow.Static(1));

        // The receivers never moved, and what they name is still allocated.
        Assert.Same(live, rig.Scene.BoundPointShadowTexture);
        Assert.Same(live, rig.Scene.PointShadowTexture);
        Assert.False(live.Disposed);
        Assert.False(setupPendingAtRelease);
        Assert.NotEmpty(rig.Factory.Pipelines.Skip(pipelinesBefore));
        Assert.All(rig.Factory.Pipelines.Skip(pipelinesBefore), pipeline => Assert.True(pipeline.Disposed));
        var rejectedSets = rig.Factory.ResourceSets.Skip(setsBefore).ToArray();
        var failedReceiver = refuseCleanup ? Assert.Single(rejectedSets, set => set.OnDispose is not null) : null;
        if (failedReceiver is not null) Assert.False(failedReceiver.Disposed);
        Assert.All(rejectedSets.Where(set => !ReferenceEquals(set, failedReceiver)), set => Assert.True(set.Disposed));

        // The attempt's own atlas pair went back whole, because nothing in the scene ever pointed at it.
        Assert.Equal(texturesBefore + 2, rig.TextureCount);
        for (int i = texturesBefore; i < rig.TextureCount; i++) Assert.True(rig.Factory.Textures[i].Disposed);

        PointShadowResolution refused = rig.Scene.ResolvedPointShadows;
        Assert.True(refused.Enabled);
        Assert.Equal(256, refused.FaceResolution);
        Assert.Equal(8, refused.MaxShadowedLights);
        Assert.True(refused.Degraded);
        Assert.NotEqual("", refused.Reason);
        Assert.Contains("384", refused.Reason, StringComparison.Ordinal);
        Assert.Contains("256", refused.Reason, StringComparison.Ordinal);
        Assert.Single(rig.Logger.Errors);

        // And the light it was already shadowing is still shadowed, on this frame and on the next.
        Assert.Equal(1, rig.Scene.PointShadowedLights);
        int texturesAfterRefusal = rig.TextureCount;
        rig.RenderFrame(LightShadow.Static(1));
        Assert.Equal(1, rig.Scene.PointShadowedLights);
        Assert.Equal(texturesAfterRefusal, rig.TextureCount);
        Assert.Equal(refused, rig.Scene.ResolvedPointShadows);
    }

    /// <summary>A refused REBIND latches exactly as a refused allocation does, for the same reason: the whole
    /// transaction costs two textures, four pipelines and a stall, and a device that could not serve it is not
    /// going to start. A different layout is a different question and is attempted for real.</summary>
    [Fact]
    public void ARefusedRebindIsNotRetriedAndADifferentLayoutStillIs()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        rig.FailTheRebindAfterTheAllocation();
        rig.Settings.PointShadows.FaceResolution = 384;
        rig.RenderFrame(LightShadow.Static(1));
        Assert.True(rig.Scene.ResolvedPointShadows.Degraded);

        PointShadowResolution refused = rig.Scene.ResolvedPointShadows;
        int textures = rig.TextureCount;
        rig.RenderFrame(LightShadow.Static(1));
        rig.RenderFrame(LightShadow.Static(1));

        // Not one texture allocated on either frame, which is the whole attempt not being made again.
        Assert.Equal(textures, rig.TextureCount);
        Assert.Equal(refused, rig.Scene.ResolvedPointShadows);
        Assert.Single(rig.Logger.Errors);

        rig.StopFailing();
        rig.Settings.PointShadows.FaceResolution = 128;
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Equal(new PointShadowResolution(true, 128, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Same(rig.Scene.PointShadowTexture, rig.Scene.BoundPointShadowTexture);
        Assert.Equal(0, rig.Factory.LiveSetsNamingAFreedTexture);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// A CASCADE RECONFIGURE AFTER A REFUSED REBIND COPIES NOTHING DEAD FORWARD. The cascade replacement rebuilds
    /// every receiver set from the renderer's own point-atlas handle, so that handle naming a freed texture does
    /// not stay one generation of sets deep: the next unrelated quality change spreads it into a whole fresh
    /// generation, and those sets are the ones the frame binds.
    /// </summary>
    [Fact]
    public void ACascadeReconfigureAfterARefusedRebindBindsNothingThatWasFreed()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        var live = (FakeTexture)rig.Scene.PointShadowTexture!;
        rig.FailTheRebindAfterTheAllocation();
        rig.Settings.PointShadows.FaceResolution = 384;
        rig.RenderFrame(LightShadow.Static(1));
        Assert.True(rig.Scene.ResolvedPointShadows.Degraded);

        rig.StopFailing();
        rig.Scene.RequestShadowMapLayout(1024, rig.Settings.ShadowCascadeCount);
        rig.RenderFrame(LightShadow.Static(1));

        // One error in the log, the point refusal, so the cascade half went through rather than failing too.
        Assert.Single(rig.Logger.Errors);
        Assert.Equal(0, rig.Factory.LiveSetsNamingAFreedTexture);
        Assert.Same(live, rig.Scene.BoundPointShadowTexture);
        Assert.False(live.Disposed);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    [Fact]
    public void ADifferentLayoutAfterARefusalIsAttemptedForReal()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        rig.FailTheNextResourceSetCreate();
        rig.Scene.RequestPointShadowSettings(new PointShadowSettings { FaceResolution = 512 });
        rig.RenderFrame(LightShadow.Static(1));
        Assert.True(rig.Scene.ResolvedPointShadows.Degraded);

        rig.StopFailing();
        rig.Scene.RequestPointShadowSettings(new PointShadowSettings { FaceResolution = 128 });
        rig.RenderFrame(LightShadow.Static(1));

        Assert.Equal(new PointShadowResolution(true, 128, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(1, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// A LIGHT ARRIVING COSTS ONE REBUILD, WHOEVER ASKS FIRST. Static requests are offered rows by stable key, so a
    /// newcomer with the earliest key asks before every incumbent, and a cache that handed it a row on that first
    /// ask would evict a light that was about to re-ask. Each displaced incumbent then evicts
    /// the next, and a walk through a town with more lanterns than rows re-renders half the atlas every time the
    /// nearest light changes.
    /// <para>
    /// The rebuild budget is opened to the whole atlas here on purpose: with the shipped budget of two the
    /// cascade would be capped at two rebuilds and read as ordinary work. The assertion is ONE.
    /// </para>
    /// </summary>
    [Fact]
    public void AnArrivingLightTakesTheVacatedRowAndRebuildsNothingElse()
    {
        using var rig = new ReconfigureRig();
        rig.Settings.PointShadows.MaxStaticRebuildsPerFrame = 8;
        Vector3 eye = rig.Scene.Camera.Eye;
        const long Newcomer = -1;

        // Eight lights on one line away from the eye, nearest first, so their queue order is their rank order.
        void Incumbents(Scene3D scene, int skip)
        {
            scene.Draw(rig.Mesh, Matrix4x4.Identity);
            for (int light = 0; light < 8; light++)
            {
                if (light == skip) continue;
                scene.AddLight(eye + new Vector3(0f, 0f, 10f + light), Color.White, 4f, 1f,
                    LightShadow.Static(light));
            }
        }

        rig.RenderFrame(s => Incumbents(s, -1));   // asks for the atlas
        rig.RenderFrame(s => Incumbents(s, -1));   // and fills every row of it
        Assert.Equal(8, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        rig.RenderFrame(s => Incumbents(s, -1));
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(8, rig.Scene.PointShadowedLights);

        // Light 3 stops being queued and the newcomer has the earliest key, so it asks for a row first.
        rig.RenderFrame(s =>
        {
            s.AddLight(eye + new Vector3(0f, 0f, 5f), Color.White, 4f, 1f, LightShadow.Static(Newcomer));
            Incumbents(s, skip: 3);
        });

        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(8, rig.Scene.PointShadowedLights);
        Assert.Equal(8, rig.Scene.LastShadowPassDiagnostics.PointSlotsInUse);
    }

    /// <summary>
    /// A DYNAMIC LIGHT PAST THE BUDGET SAMPLES NOTHING, BECAUSE ITS ROW IS NOT ITS OWN. A dynamic light carries no
    /// key, so the scene keys it by its place in the light queue, and that number belongs to somebody else the
    /// moment one of them expires and the rest shift down. Eight of them with a dynamic budget of four: the four
    /// nearest are drawn, the other four are not, and a row kept from an earlier frame would let one of those four
    /// match a row another light drew and cast that light's shadow from its own position, indefinitely.
    /// <para>
    /// The lights MOVE between the two frames, which is the whole reason they are dynamic, so the four nearest are
    /// a different four and the inherited keys land on lights the budget cannot reach.
    /// </para>
    /// </summary>
    [Fact]
    public void ADynamicLightPastTheBudgetPublishesNoSlotAfterTheQueueShifts()
    {
        using var rig = new ReconfigureRig();
        Vector3 eye = rig.Scene.Camera.Eye;
        Assert.Equal(4, rig.Settings.PointShadows.MaxDynamicLightsPerFrame);

        void Queue(Scene3D scene, Func<int, float> distance, int count)
        {
            scene.Draw(rig.Mesh, Matrix4x4.Identity);
            for (int i = 0; i < count; i++)
                scene.AddLight(eye + new Vector3(0f, 0f, distance(i)), Color.White, 4f, 1f, LightShadow.Dynamic);
        }

        // Eight dynamics, nearest first, so the four the budget draws are queue indices 0 to 3.
        rig.RenderFrame(s => Queue(s, i => 10f + i, 8));
        rig.RenderFrame(s => Queue(s, i => 10f + i, 8));

        Assert.Equal(4, rig.Scene.LastShadowPassDiagnostics.PointDynamicRenders);
        Assert.Equal(4, rig.Scene.PointShadowedLights);

        // One expires and the rest shift down a place, having moved: the four nearest are now queue indices 3 to
        // 6, so keys 0, 1 and 2 are held by lights the budget will not draw and whose rows another light filled.
        rig.RenderFrame(s => Queue(s, i => i < 3 ? 40f + i : 10f + i, 7));

        Assert.Equal(4, rig.Scene.LastShadowPassDiagnostics.PointDynamicRenders);
        Assert.Equal(4, rig.Scene.PointShadowedLights);
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
    }

    /// <summary>
    /// A NEW TEXTURE OF THE SAME SHAPE IS STILL A NEW TEXTURE. Changing only the face size keeps the row count,
    /// so the slot cache survives the reshape with its owners intact, and nothing about the OWNERS says the rows
    /// they point at were freed with the texture under them. An R32F allocation reads as zero, which the compare
    /// takes as fully occluded, so a static light left reading its old row goes black rather than merely stale.
    /// <para>
    /// The rebuild budget is one and two lights are shadowed, so only one of them can be re-drawn on the frame the
    /// reshape lands. The other must report NO slot until its turn comes: a count of two here is a light sampling
    /// a texture nothing has drawn into.
    /// </para>
    /// </summary>
    [Fact]
    public void AReshapedAtlasOfTheSameRowCountLeavesEveryRowUndrawn()
    {
        using var rig = new ReconfigureRig();
        rig.Settings.PointShadows.MaxStaticRebuildsPerFrame = 1;
        Vector3 eye = rig.Scene.Camera.Eye;

        void Pair(Scene3D scene)
        {
            scene.Draw(rig.Mesh, Matrix4x4.Identity);
            scene.AddLight(eye + new Vector3(0f, 0f, 10f), Color.White, 4f, 1f, LightShadow.Static(1));
            scene.AddLight(eye + new Vector3(0f, 0f, 20f), Color.White, 4f, 1f, LightShadow.Static(2));
        }

        for (int i = 0; i < 4; i++) rig.RenderFrame(Pair);
        Assert.Equal(new PointShadowResolution(true, 256, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(2, rig.Scene.PointShadowedLights);
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        // The same eight rows at a bigger face, which is a whole new texture and a whole new set of empty rows.
        rig.Settings.PointShadows.FaceResolution = 384;
        rig.RenderFrame(Pair);

        Assert.Equal(new PointShadowResolution(true, 384, 8, false, null), rig.Scene.ResolvedPointShadows);
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(1, rig.Scene.PointShadowedLights);

        rig.RenderFrame(Pair);

        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(2, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// A LIGHT THAT IS DIRTY EVERY FRAME MUST NOT STARVE THE OTHERS. One static light has a rigid caster inside it
    /// whose matrix changes every frame, which makes its signature change every frame, and the rebuild budget is
    /// ONE. Ranking the dirty rows in request order would hand that one light the whole budget for ever, and the
    /// other two would sit on rows nothing had drawn into, publishing no slot and lighting nothing, for the whole
    /// life of the scene.
    /// <para>
    /// The ranking is stalest first with a never-drawn row sorting ahead of every drawn one, so the always-dirty
    /// light takes its turn and then goes to the back. Three lights and a budget of one means three frames.
    /// </para>
    /// </summary>
    [Fact]
    public void AnAlwaysDirtyStaticLightDoesNotStarveTheOthersOfTheRebuildBudget()
    {
        using var rig = new ReconfigureRig();
        rig.Settings.PointShadows.MaxStaticRebuildsPerFrame = 1;
        Vector3 eye = rig.Scene.Camera.Eye;
        Vector3 jittering = eye + new Vector3(0f, 0f, 10f);

        void Lights(Scene3D scene, int frame)
        {
            // The caster stands inside the nearest light and nowhere near the other two, and it moves a hair every
            // frame, which is a changed matrix and so a changed signature.
            scene.Draw(rig.Mesh, Matrix4x4.CreateTranslation(jittering + new Vector3(frame * 0.001f, 0f, 0f)));
            scene.AddLight(jittering, Color.White, 6f, 1f, LightShadow.Static(1));
            scene.AddLight(eye + new Vector3(0f, 0f, 30f), Color.White, 6f, 1f, LightShadow.Static(2));
            scene.AddLight(eye + new Vector3(0f, 0f, 50f), Color.White, 6f, 1f, LightShadow.Static(3));
        }

        int frame = 0;
        rig.RenderFrame(s => Lights(s, frame++));   // asks for the atlas, renders unshadowed
        var shadowed = new int[4];
        for (int i = 0; i < 4; i++)
        {
            rig.RenderFrame(s => Lights(s, frame++));
            shadowed[i] = rig.Scene.PointShadowedLights;
            Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        }

        // One light a frame, in a bounded three, and then the always-dirty one takes its turn again without
        // costing anybody theirs.
        Assert.Equal(new[] { 1, 2, 3, 3 }, shadowed);

        // Still one rebuild a frame after that, which is the jittering caster keeping its own light dirty: a zero
        // here would say the caster had stopped moving and the case had stopped testing anything.
        rig.RenderFrame(s => Lights(s, frame++));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(3, rig.Scene.PointShadowedLights);
    }

    /// <summary>
    /// THE NEAR RADIUS IS PART OF THE CACHED ROW'S IDENTITY. It changes which casters are drawn into the map, so a
    /// row rendered at one clearance is not the map the same key asks for at another, and a cache that compared
    /// only the key, the position and the radius would hand the light back the old picture for ever. It sits in
    /// the per-light signature beside the quantised position and radius, so a change dirties the row and costs
    /// exactly one rebuild, and a frame that asks for the same clearance again costs none.
    /// </summary>
    [Fact]
    public void ChangingTheNearRadiusOnOneKeyRebuildsThatRowAndNothingElseDoes()
    {
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.RenderFrame(LightShadow.Static(1));
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.RenderFrame(LightShadow.Static(1, 0.4f));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(1, rig.Scene.PointShadowedLights);

        // Asked for again unchanged, it is the cached row it always was.
        rig.RenderFrame(LightShadow.Static(1, 0.4f));
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        // And back down again is a change like any other.
        rig.RenderFrame(LightShadow.Static(1, 0.2f));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
    }

    /// <summary>
    /// THE EXCLUSION BOX IS PART OF THE CACHED ROW'S IDENTITY, for the near radius's reason one shape over: it
    /// changes which casters are drawn into the map and which fragments of them are stored, so a row rendered at
    /// one box is not the map the same key asks for at another. It sits in the per-light signature beside the
    /// quantised position, radius and near radius, so a change dirties the row and costs exactly one rebuild, and
    /// a frame that asks for the same box again costs none.
    /// </summary>
    [Fact]
    public void ChangingTheExclusionBoxOnOneKeyRebuildsThatRowAndNothingElseDoes()
    {
        var min = new Vector3(-0.2f, 1.8f, -0.2f);
        var max = new Vector3(0.2f, 2.2f, 0.2f);
        using var rig = new ReconfigureRig();
        rig.RenderTwoFrames(LightShadow.Static(1));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.RenderFrame(LightShadow.Static(1));
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        rig.RenderFrame(LightShadow.Static(1, min, max));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(1, rig.Scene.PointShadowedLights);

        // Asked for again unchanged, it is the cached row it always was.
        rig.RenderFrame(LightShadow.Static(1, min, max));
        Assert.Equal(0, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);

        // A box of another size on the same key is a change like any other, and so is taking it away.
        rig.RenderFrame(LightShadow.Static(1, min, max * 2f));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        rig.RenderFrame(LightShadow.Static(1));
        Assert.Equal(1, rig.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
    }

    /// <summary>
    /// AN INSTANCE WHOLLY INSIDE THE BOX IS NOT DRAWN AT ALL. The fragment discard would answer it anyway, but six
    /// faces of an instance that can contribute nothing is work the pass should not be doing, so the caster cull
    /// drops it on the CPU. One span across six faces is six caster draws, and a dropped instance is none.
    /// </summary>
    [Fact]
    public void AnInstanceWhollyInsideTheExclusionBoxIsNotDrawnAtAll()
    {
        using var kept = new ReconfigureRig();
        kept.RenderTwoFrames(LightShadow.Static(1));
        Assert.Equal(6, kept.Scene.LastShadowPassDiagnostics.PointFaceDrawCalls);

        // The rig's one caster is a unit box at the origin, so its world sphere reaches 0.87 m: a box two metres
        // across swallows the sphere and every fragment with it.
        using var dropped = new ReconfigureRig();
        dropped.RenderTwoFrames(LightShadow.Static(1, new Vector3(-1f), new Vector3(1f)));
        Assert.Equal(1, dropped.Scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        Assert.Equal(0, dropped.Scene.LastShadowPassDiagnostics.PointFaceDrawCalls);
    }

    [Fact]
    public void ARequestAfterDisposalThrows()
    {
        using var rig = new ReconfigureRig();
        rig.DisposeScene();

        Assert.Throws<ObjectDisposedException>(() =>
            rig.Scene.RequestPointShadowSettings(new PointShadowSettings()));
    }

    [Fact]
    public void ANullRequestThrows()
    {
        using var rig = new ReconfigureRig();

        Assert.Throws<ArgumentNullException>(() => rig.Scene.RequestPointShadowSettings(null!));
    }

    /// <summary>A scene over the fake device that can render whole frames, with one triangle in it and one point
    /// light over it. Device-free: nothing here reads a texel, it all reads which resources exist.</summary>
    sealed class ReconfigureRig : IDisposable
    {
        static readonly Vector3 LightAt = new(0f, 2f, 0f);
        readonly IGpuTexture _targetTexture;
        readonly IGpuFramebuffer _target;
        readonly MeshHandle _mesh;
        bool _sceneDisposed;

        internal ReconfigureRig()
        {
            Device = new FakeGpuDevice();
            Factory = (FakeGpuResourceFactory)Device.Factory;
            _targetTexture = Factory.CreateTexture(GpuTextureDescription.Texture2D(
                16, 16, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            _target = Factory.CreateFramebuffer(null, _targetTexture);
            // The key light's own atlas is not what any of this measures, and leaving it off keeps a detail
            // request's cascade half from allocating beside the point half.
            Settings = new ShadowSettings { Mode = ShadowMode.Off };
            Logger = new RecordingLogger();
            Scene = new Scene3D(Device, _target.Outputs, Settings, Logger);
            _mesh = Scene.LoadMesh(MeshPrimitives.Box(1f));
        }

        internal FakeGpuDevice Device { get; }
        internal FakeGpuResourceFactory Factory { get; }
        internal ShadowSettings Settings { get; }
        internal RecordingLogger Logger { get; }
        internal Scene3D Scene { get; }
        internal int TextureCount => Factory.Textures.Count;

        /// <summary>The box the one-light frames draw, for a case that wants to place its own copies of it.</summary>
        internal MeshHandle Mesh => _mesh;

        internal void RenderFrame(LightShadow shadow) => RenderFrame(scene =>
        {
            scene.Draw(_mesh, Matrix4x4.Identity);
            scene.AddLight(LightAt, Color.White, 10f, 1f, shadow);
        });

        /// <summary>Render one whole frame of whatever <paramref name="describe"/> queues, for the cases that need
        /// more than the one light and one box the overload above draws.</summary>
        internal void RenderFrame(Action<Scene3D> describe)
        {
            Scene.Begin();
            describe(Scene);
            Scene.PrepareFrame();
            using IGpuCommandList commands = Factory.CreateCommandList();
            commands.Begin();
            Scene.RenderInternal(commands, 16, 16, _target);
            commands.End();
        }

        /// <summary>The two frames it takes to go from a first request to a live atlas: one to ask, one to have
        /// it. Every case that starts from "already shadowing" opens with this.</summary>
        internal void RenderTwoFrames(LightShadow shadow)
        {
            RenderFrame(shadow);
            RenderFrame(shadow);
        }

        // Sticky until something creates a set successfully, which is what a device that cannot serve this layout
        // behaves like. The pass's slot ring is the last thing its constructor builds, so the refusal lands after
        // the atlas textures and all four pipelines exist.
        internal void FailTheNextResourceSetCreate() => Factory.ThrowOnResourceSetCreate = Factory.ResourceSets.Count + 1;

        /// <summary>Let the next allocation through and refuse the REBIND behind it. The pass's slot ring is the
        /// one set an allocation builds, so the second create of a reshape is the first receiver set, and the
        /// refusal is sticky from there: the fallback rebind a failure used to attempt would have been refused
        /// too, which is the pressure this reproduces.</summary>
        internal void FailTheRebindAfterTheAllocation() =>
            Factory.ThrowOnResourceSetCreate = Factory.ResourceSets.Count + 2;

        internal void StopFailing() => Factory.ThrowOnResourceSetCreate = 0;

        internal void DisposeScene()
        {
            if (_sceneDisposed) return;
            Scene.Dispose();
            _sceneDisposed = true;
        }

        public void Dispose()
        {
            DisposeScene();
            _target.Dispose();
            _targetTexture.Dispose();
            Device.Dispose();
        }
    }
}
