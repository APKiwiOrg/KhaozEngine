using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class NativeMapFoliageTests
{
    [Fact]
    public void Columns_SinkUploadHasLetGoOfTheRowsWhenBeginUploadReturns()
    {
        using var host = new NativeUploadTestScene();
        var scene = host.Scene;
        var sink = new MapScene3DSink(scene);
        var part = Prepared(MapRenderKind.Placement, "part", new MapRigidResource(NativeResourceUploadTests.Triangle(), default));
        using var partUpload = sink.BeginUpload(part, new NativeUploadReservation(sink.MeasureUpload(part)));
        partUpload.Advance(long.MaxValue);
        var mesh = scene.ResourceMesh(new(partUpload.Publish().Value));
        var (matrices, ranks, indices) = Rows();
        var copied = new SceneFoliageSource(default, matrices, ranks, indices, [new("one", [mesh], default, true)]);
        var expected = NativeResourceUploadTests.Publish(scene, new(null, null, copied, default));

        var (upload, rows) = BeginFoliage(sink, part.Reference);
        using var foliage = upload;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Assert.All(rows, reference => Assert.False(reference.IsAlive));
        foliage.Advance(long.MaxValue);
        var handle = foliage.Publish();

        Assert.Equal(scene.ResourceOf(expected).PreparedFoliage!.PackedInstances.ToArray(),
            scene.ResourceOf(new(handle.Value)).PreparedFoliage!.PackedInstances.ToArray());
    }
    static (Matrix4x4[] Matrices, float[] Ranks, int[] Indices) Rows() =>
        ([Matrix4x4.CreateTranslation(1, 2, 3), Matrix4x4.CreateTranslation(4, 5, 6)], [.2f, .7f], [0, 0]);
    static MapPreparedResource Prepared(MapRenderKind kind, string id, MapResourcePayload payload) =>
        new(new(new(kind, id, "resource", 0), new("closure", "source", "scope", "policy", 1)), default, payload, id);
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (IMapRenderUpload Upload, WeakReference[] Rows) BeginFoliage(MapScene3DSink sink, MapResourceReference part)
    {
        var (matrices, ranks, indices) = Rows();
        var columns = GroundCoverInstanceColumns.TakeOwnership(matrices,
            matrices.Select(m => m.Translation).ToArray(), ranks, indices, ["one"]);
        var payload = MapFoliageResource.FromResident(default, new RowSource(columns), [new("one", [part], default, true)]);
        var resource = Prepared(MapRenderKind.Foliage, "plants", payload);
        var upload = sink.BeginUpload(resource, new NativeUploadReservation(sink.MeasureUpload(resource)));
        payload.ReleaseResident();
        return (upload, [new(matrices), new(ranks), new(indices)]);
    }
    sealed class RowSource(GroundCoverInstanceColumns columns) : IGroundCoverInstanceSource
    {
        public int Count => columns.Count;
        public GroundCoverInstanceColumns Columns => columns;
    }

    [Fact]
    public void Columns_PublishedDrawKeepsItsAnchorAndInstanceStreamUntilRetirement()
    {
        using var host = new NativeUploadTestScene();
        var scene = host.Scene;
        var anchor = new RenderAnchor(19, 5, 11);
        var origin = new Vector3(8, 2, -3);
        scene.RenderOrigin = origin;
        scene.Camera.Target = new(anchor.X, anchor.Y, anchor.Z);
        var mesh = scene.LoadMesh(NativeResourceUploadTests.Triangle());
        var source = new SceneFoliageSource(anchor, new[] { Matrix4x4.CreateTranslation(.5f, .375f, -.25f) },
            new[] { .1f }, new[] { 0 }, new SceneFoliageModelBinding[] { new("blade", new[] { mesh }, default, false) },
            SceneFoliageTransformSpace.AnchorLocal);
        var handle = NativeResourceUploadTests.Publish(scene, new(null, null, source, default));
        using var commands = host.Device.Factory.CreateCommandList();
        using var recording = new RecordingGpuCommandList(commands) { CaptureBindings = true, CapturePayloads = true };

        scene.Begin();
        Assert.Equal(1, scene.DrawPreparedFoliage(handle, Vector3.Zero, new(), anchor, shadows: false));
        host.Render(recording, commands);
        var draw = Assert.Single(recording.Bindings, binding => binding.Pipeline is FakePipeline { Request: { } request }
            && request.Program?.Id == "foliage.prepared-opaque");
        var anchorSet = Assert.IsType<FakeResourceSet>(draw.Sets[2].Set);
        var buffer = Assert.IsType<FakeBuffer>(anchorSet.Bound("SceneAnchor"));
        var anchorUpload = Assert.Single(recording.Uploads, upload => ReferenceEquals(upload.Buffer, buffer));
        var bytes = Assert.IsType<byte[]>(anchorUpload.Data);
        var absolute = new Vector3(anchor.X, anchor.Y, anchor.Z);
        Assert.Equal(new Vector4(absolute - origin, 0), MemoryMarshal.Read<Vector4>(bytes));
        Assert.Equal(new Vector4(absolute, 0), MemoryMarshal.Read<Vector4>(bytes.AsSpan(16)));
        Assert.Equal(0, scene.LastFoliageStats.InstanceUploadBytes);
        var stream = Assert.IsType<FakeBuffer>(draw.VertexBuffers[1]);

        scene.ReleaseResource(handle);
        Assert.False(anchorSet.Disposed);
        Assert.False(buffer.Disposed);
        Assert.False(stream.Disposed);
        for (int i = 0; i < GpuRetireQueue.DefaultFrameDelay; i++) scene.Begin();
        Assert.True(anchorSet.Disposed);
        Assert.True(buffer.Disposed);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Columns_BoundsAndDependencyDigestMatchTheFullEightCornerHandoff()
    {
        using var fixture = new Fixture();
        var layer = ((IMapFoliageInputs)fixture.Context).Foliage!.Layers[0];
        var chunk = layer.ChunkDigests.First().Key;
        var full = MapFoliageDistribution.Generate(fixture.Context, layer.Id, chunk);
        var columns = MapFoliageDistribution.GenerateInstances(fixture.Context, layer.Id, chunk);
        var extents = fixture.Policy.Extents.Values.ToArray();
        var before = MapFoliageRenderHandoff.Create(full, extents);
        var after = MapFoliageRenderHandoff.Create(columns, extents);
        Assert.Equal(MapFoliageStatus.Complete, before.Status);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.Bounds, after.Bounds);
        Assert.Equal(before.DependencyDigest, after.DependencyDigest);
    }

    [Fact]
    public void Columns_ResidentCoverIdentityAndRegistrationShareOneSource()
    {
        using var fixture = new Fixture();
        using var batch = NativeMapFoliage.Prepare(fixture.Scene, fixture.Context, fixture.Assets, fixture.Policy, fixture.Routing);
        var group = ColumnGroups(batch).First(g => !g.Explicit);
        var source = ColumnSource(group.Cover);
        Assert.NotNull(source);
        var recorder = new MapDrawRecorder();
        batch.RegisterResident(fixture.Stamp, recorder);
        var payload = Assert.IsType<MapFoliageResource>(recorder.Snapshot().Resources.Single(r => r.Reference.Key.OwnerId == group.OwnerId && r.Payload is MapFoliageResource).Payload);
        Assert.Same(source, ColumnSource(payload));
        Assert.Contains(ColumnFields(batch).OfType<Array>().SelectMany(a => a.Cast<object>()), value => ReferenceEquals(value, source));
        Assert.True(MemoryMarshal.TryGetArray(payload.BorrowWorldTransforms, out var matrices));
        Assert.True(MemoryMarshal.TryGetArray(payload.BorrowRanks, out var ranks));
        Assert.True(MemoryMarshal.TryGetArray(payload.BorrowModelIndices, out var indices));
        Assert.Same(Assert.Single(ColumnFields(source.Columns).OfType<Matrix4x4[]>()), matrices.Array);
        Assert.Same(Assert.Single(ColumnFields(source.Columns).OfType<float[]>()), ranks.Array);
        Assert.Same(Assert.Single(ColumnFields(source.Columns).OfType<int[]>()), indices.Array);
        AssertNoColumnCopies(group.Cover);
        AssertNoColumnCopies(payload);
    }

    [Fact]
    public void Columns_PublicSnapshotsRemainDetachedAndSurviveBatchDisposal()
    {
        using var fixture = new Fixture();
        using var batch = NativeMapFoliage.Prepare(fixture.Scene, fixture.Context, fixture.Assets, fixture.Policy, fixture.Routing);
        var group = ColumnGroups(batch).First(g => !g.Explicit);
        var source = ColumnSource(group.Cover);
        Assert.NotNull(source);
        var cover = batch.CoverBatches[Array.IndexOf(ColumnGroups(batch), group)];
        var identities = batch.GeneratedIdentities;
        var before = cover.ToArray();
        var publicRecorder = new MapDrawRecorder(); batch.Register(fixture.Stamp, publicRecorder);
        var snapshot = Assert.IsType<MapFoliageResource>(publicRecorder.Snapshot().Resources.Single(r => r.Reference.Key.OwnerId == group.OwnerId && r.Payload is MapFoliageResource).Payload);
        Assert.Null(ColumnSource(cover)); Assert.Null(ColumnSource(snapshot));
        Assert.True(MemoryMarshal.TryGetArray(snapshot.BorrowWorldTransforms, out var detached));
        Assert.NotSame(Assert.Single(ColumnFields(source.Columns).OfType<Matrix4x4[]>()), detached.Array);
        var matrixBits = Bits(snapshot.WorldTransforms.ToArray());
        var keys = identities.ToArray();
        batch.Dispose();
        Assert.Throws<ObjectDisposedException>(() => batch.GeneratedIdentities);
        Assert.Throws<ObjectDisposedException>(() => batch.CoverBatches);
        Assert.Throws<ObjectDisposedException>(() => batch.Register(fixture.Stamp, publicRecorder));
        Assert.Throws<ObjectDisposedException>(() => batch.Record(Frame, publicRecorder));
        Assert.Equal(before, cover);
        Assert.Equal(keys, identities);
        Assert.Equal(matrixBits, Bits(snapshot.WorldTransforms.ToArray()));
    }

    [Fact]
    public void Columns_ImportedNonuniformKeysRemainLossless()
    {
        using var fixture = new Fixture();
        var original = Samples(NativeRenderAssetFixtures.FoliageSource());
        var samples = original.Samples.Select((sample, i) => new MapFoliageSample(
            new(new("row/" + i, "support/" + i, i - 2, 3 - i), i + 1, new("policy/" + i, i + 2, i * .125f)),
            sample.OccupiedSpaceId, sample.Face, sample.AssetId, sample.MaterialResourceIds, sample.VisibleMaterial,
            sample.Position, sample.Orientation, sample.Scale, sample.Transform, sample.ThinningRank)).ToArray();
        var imported = new MapFoliageSampleBatch(original.LayerId, original.Chunk, original.Status, original.DependencyDigest, samples, original.Work);
        using var batch = NativeMapFoliage.Assemble(fixture.Scene, fixture.Assets, fixture.Policy, fixture.Routing, [imported]);
        Assert.NotNull(ColumnSource(Assert.Single(ColumnGroups(batch)).Cover));
        Assert.Equal(samples.Select(s => s.Key), batch.GeneratedIdentities);
        var recorder = new MapDrawRecorder(); batch.RegisterResident(fixture.Stamp, recorder);
        var payload = Assert.Single(recorder.Snapshot().Resources, r => r.Payload is MapFoliageResource).Payload;
        Assert.NotNull(ColumnSource(payload));
        Assert.Equal(Bits(samples.Select(s => s.Transform).ToArray()), Bits(((MapFoliageResource)payload).WorldTransforms.ToArray()));
    }

    static MapNativeFoliageGroup[] ColumnGroups(MapNativeFoliageBatch batch) =>
        batch.GroupsForTests;
    static IEnumerable<object?> ColumnFields(object value) => value.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(f => f.GetValue(value));
    static IGroundCoverInstanceSource? ColumnSource(object value) => ColumnFields(value).OfType<IGroundCoverInstanceSource>().SingleOrDefault();
    static void AssertNoColumnCopies(object view) => Assert.DoesNotContain(ColumnFields(view).OfType<Array>(), array => array.Length != 0 &&
        array is Matrix4x4[] or Vector3[] or float[] or int[] or GroundCoverInstance[]);
}
