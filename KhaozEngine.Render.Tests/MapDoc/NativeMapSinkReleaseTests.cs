using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Collection("NativeDeviceLifecycle")]
public sealed class NativeMapSinkReleaseTests
{
    [Fact]
    public void Release_RefusesEveryReferenceOfTheHandleAndDrawsTheOthers()
    {
        using var host = new NativeUploadTestScene();
        var sink = new MapScene3DSink(host.Scene);
        MapPreparedResource first = Light("lamp", 1), second = Light("lamp", 2), other = Light("other", 1);
        sink.Declare([first, second, other], new Dictionary<MapResourceReference, MapRenderHandle>());
        var shared = Publish(sink, first);
        var kept = Publish(sink, other);
        sink.AcceptReferences([first.Reference, second.Reference, other.Reference]);
        Assert.Equal(3, Lights(host, sink, first, second, other));

        sink.Release(shared);

        Refused(sink, first);
        Refused(sink, second);
        Assert.Equal(1, Lights(host, sink, other));
        sink.Release(kept);
        Refused(sink, other);
    }

    [Fact]
    public void ReleaseOfAReplacedHandle_KeepsTheReferenceOnItsNewHandle()
    {
        using var host = new NativeUploadTestScene();
        var sink = new MapScene3DSink(host.Scene);
        var resource = Light("lamp", 1);
        var old = Publish(sink, resource);
        var current = Publish(sink, resource);

        sink.Release(old);

        Assert.Equal(1, Lights(host, sink, resource));
        sink.Release(current);
        Refused(sink, resource);
    }

    [Fact]
    public void ReleaseFromACancelledProposal_KeepsTheAcceptedReferenceOfAReusedHandle()
    {
        using var host = new NativeUploadTestScene();
        var sink = new MapScene3DSink(host.Scene);
        MapPreparedResource accepted = Light("lamp", 1), proposed = Light("lamp", 2), added = Light("added", 2);
        var reused = Publish(sink, accepted);
        sink.AcceptReferences([accepted.Reference]);
        sink.Declare([proposed, added], new Dictionary<MapResourceReference, MapRenderHandle> { [proposed.Reference] = reused });
        var created = Publish(sink, added);
        Assert.Equal(3, Lights(host, sink, accepted, proposed, added));

        sink.AcceptReferences([accepted.Reference]);
        sink.Release(created);

        Refused(sink, proposed);
        Refused(sink, added);
        Assert.Equal(1, Lights(host, sink, accepted));
        sink.Release(reused);
        Refused(sink, accepted);
    }

    [Fact]
    public void ReferencePublishedAgainAfterItsRelease_NeedsANewAcceptance()
    {
        using var host = new NativeUploadTestScene();
        var sink = new MapScene3DSink(host.Scene);
        var resource = Light("lamp", 1);
        var released = Publish(sink, resource);
        sink.AcceptReferences([resource.Reference]);
        sink.Release(released);
        var pending = Publish(sink, resource);
        sink.Register(resource);

        sink.Declare([], new Dictionary<MapResourceReference, MapRenderHandle>());

        Refused(sink, resource);
        sink.Release(pending);
    }

    [Fact]
    public void RemovedWindow_ReleasesItsHandlesAndTheOtherWindowStillDraws()
    {
        using var host = new NativeUploadTestScene();
        using var fixture = ResidencyFixture.Placement();
        fixture.Document.Placements = [new() { Id = "left", AssetId = "prop-a", Kind = "cosmetic", NumericId = 1, X = 0, Y = 0 },
            new() { Id = "right", AssetId = "prop-a", Kind = "cosmetic", NumericId = 2, X = 62, Y = 0 }];
        var right = ResidencyFixture.Window(60, 64);
        var scheduler = new ResidencyScheduler();
        var sink = new MapScene3DSink(host.Scene);
        using var residency = new MapRenderResidency(fixture.State(ResidencyFixture.Window(-2, 2), right), sink, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var before = ResidencyFixture.Draw(residency).Draws;
        var removed = before.Where(draw => Belongs(draw, "left")).Select(draw => Handle(residency, draw)).Distinct().ToArray();
        Assert.NotEmpty(removed);

        residency.SetWindows([right]);
        ResidencyFixture.Complete(residency, scheduler);

        Assert.All(removed, handle => Assert.Throws<ArgumentException>(() => host.Scene.ResourceOf(new(handle.Value))));
        host.Scene.Begin();
        sink.BeginFrame();
        residency.Record(Frame(), sink);
        Assert.Equal(before.Count(draw => Belongs(draw, "right") && draw.Rigid.HasValue), host.Scene.QueuedInstancesForTests.Count);
        Assert.Equal(before.Count(draw => Belongs(draw, "right") && draw.Light.HasValue), LightCount(host));

        static bool Belongs(MapDrawRecord draw, string placement) => draw.Resource.Key.OwnerId.Split('/')[0] == placement;
    }

    [Fact]
    public void Release_LooksUpOnlyTheReferencesOfItsHandle()
    {
        Assert.Equal(Lookups(4), Lookups(4096));

        static int Lookups(int others)
        {
            var comparer = new CountingComparer();
            var references = new MapSinkReferences(comparer);
            MapResourceReference[] released = [Light("lamp", 1).Reference, Light("lamp", 2).Reference];
            var kept = Enumerable.Range(0, others).Select(i => Light("other-" + i, 1).Reference).ToArray();
            foreach (var reference in released) references.Bind(reference, new(1));
            for (int i = 0; i < kept.Length; i++) references.Bind(kept[i], new(2 + i));
            references.Accept([.. released, .. kept]);
            comparer.Hashes = 0;
            references.Release(new(1));
            return comparer.Hashes;
        }
    }

    static MapPreparedResource Light(string id, long generation) => new(
        new(new(MapRenderKind.Light, id, "light", 0), new("closure", "source", "scope", "policy", generation)), new(-1, -1, -1, 1, 1, 1),
        new MapLightResource(new(1, id, null, new(new(0, 1), new(0, 1), new(0, 1)), Vector3.One, 2, 10, false)), id);

    static MapRenderHandle Publish(MapScene3DSink sink, MapPreparedResource resource)
    {
        using var upload = sink.BeginUpload(resource, new NativeUploadReservation(sink.MeasureUpload(resource)));
        upload.Advance(long.MaxValue);
        sink.CompleteUploads();
        return upload.Publish();
    }

    static int Lights(NativeUploadTestScene host, MapScene3DSink sink, params MapPreparedResource[] resources)
    {
        host.Scene.Begin();
        sink.BeginFrame();
        for (int i = 0; i < resources.Length; i++)
            sink.Write(Record(resources[i], Matrix4x4.CreateTranslation(i, 0, 0)));
        return LightCount(host);
    }

    static int LightCount(NativeUploadTestScene host) => host.Scene.LightsForTests.Cast<ModelRenderer.PointLightData>().Count();

    static void Refused(MapScene3DSink sink, MapPreparedResource resource)
    {
        Assert.Throws<InvalidOperationException>(() => sink.Register(resource));
        Assert.Throws<InvalidOperationException>(() => sink.Write(Record(resource, Matrix4x4.Identity)));
    }

    static MapDrawRecord Record(MapPreparedResource resource, Matrix4x4 local) => new(resource.Reference, MapDrawChannels.Colour, default, local,
        default, null, new MapLightFrame(Color.White, 10, 2, default, null), null, null);

    static MapRenderHandle Handle(MapRenderResidency residency, MapDrawRecord draw)
    {
        Assert.True(residency.TryGetHandle(draw.Resource, out var handle));
        return handle;
    }

    static MapFrameState Frame()
    {
        var point = new MapFramePoint(WorldFrame.Origin, Vector3.Zero);
        return new(WorldFrame.Origin, point, MapRoofMode.AlwaysVisible, 1, 1, point);
    }

    sealed class CountingComparer : IEqualityComparer<MapResourceReference>
    {
        internal int Hashes;
        public bool Equals(MapResourceReference left, MapResourceReference right) => left == right;
        public int GetHashCode(MapResourceReference reference) { Hashes++; return reference.GetHashCode(); }
    }
}
