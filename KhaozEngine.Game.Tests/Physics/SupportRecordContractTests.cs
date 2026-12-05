using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportRecordContractTests
{
    [Fact]
    [Trait("Issue", "2051")]
    public void SupportFootprintResultKeepsItsReleasedLayout()
    {
        Assert.Equal(112, Unsafe.SizeOf<SupportFootprintResult>());
    }

    [Fact]
    public void PublishedRecordsKeepTheirReleasedSizes()
    {
        Assert.Equal(64, Unsafe.SizeOf<SupportElement>());
        Assert.Equal(184, Unsafe.SizeOf<SupportFootprintMember>());
        Assert.Equal(24, Unsafe.SizeOf<CapsuleIncidentFace>());
    }

    public static IEnumerable<object[]> RecordCases()
    {
        foreach (object[] backend in PhysicsBackendWorlds.Backends())
        {
            yield return [backend[0], false];
            yield return [backend[0], true];
        }
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [Trait("Issue", "2051")]
    [MemberData(nameof(RecordCases))]
    public void PublishedRecordsEqualValuesRebuiltFromTheirPublicMembers(bool candidate, bool curvedLedge)
    {
        const float ledgeX = 4;
        const float top = 0.5f;
        const float band = 0.0001f;
        using IPhysicsWorld world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        StaticHandle step = world.AddStatic(new BoxShape(new(0.5f, top * 0.5f, 0.5f)),
            Pose.At(new(0, top * 0.5f, 0)));
        StaticHandle ledge = world.AddStatic(new SphereShape(top), Pose.At(new(ledgeX, 0, 0)));
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        float x = curvedLedge ? ledgeX : 0;
        StaticHandle target = curvedLedge ? ledge : step;
        SupportElementKind kind = curvedLedge ? SupportElementKind.Tangent : SupportElementKind.Polygon;
        var probe = new CapsuleShape(0.25f, 0.25f);
        Pose pose = Pose.At(new(x, top + probe.Radius + probe.Length * 0.5f + band * 0.25f, 0));

        const int capacity = 16;
        var elements = new SupportElement[capacity];
        var joins = new ulong[capacity];
        SupportNeighborhoodResult neighborhood = ((IPhysicsSupportNeighborhood)world).QuerySupportNeighborhood(lease, probe, pose, band,
            elements, joins, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, neighborhood.Status);
        SupportElement[] publishedElements = elements[..neighborhood.Elements];
        Assert.Contains(publishedElements, element => element.Static == target && element.Kind == kind);
        foreach (SupportElement element in publishedElements)
        {
            var rebuilt = new SupportElement(element.Static, element.Kind, element.ElementId, element.Normal,
                element.NormalError, element.Witness, element.PositionErrorMetres, element.SeparationLower,
                element.SeparationUpper);
            Assert.Equal(rebuilt, element);
            Assert.Equal(rebuilt.GetHashCode(), element.GetHashCode());
        }

        var members = new SupportFootprintMember[capacity];
        SupportFootprintRequest request = SupportFootprintTests.Request(x: x, lower: top - 0.25, upper: top + 0.25);
        SupportFootprintResult footprint = ((IPhysicsSupportFootprint)world).QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, footprint.Status);
        var rebuiltFootprint = SupportFootprintResult.Completed(world, lease, footprint.Members, footprint.Witnesses,
            footprint.AxisVerdict, footprint.FootVerdict);
        Assert.Equal(rebuiltFootprint, footprint);
        Assert.Equal(rebuiltFootprint.GetHashCode(), footprint.GetHashCode());
        int differentWitnessCount = footprint.Witnesses == 0 ? 1 : 0;
        var differentFootprint = SupportFootprintResult.Completed(world, lease, footprint.Members, differentWitnessCount,
            footprint.AxisVerdict, footprint.FootVerdict);
        Assert.NotEqual(differentFootprint, footprint);
        SupportFootprintMember[] publishedMembers = members[..footprint.Members];
        Assert.Contains(publishedMembers, member => member.Static == target && member.Kind == kind);
        foreach (SupportFootprintMember member in publishedMembers)
        {
            var rebuilt = new SupportFootprintMember(member.Static, member.Kind, member.ElementId, member.PlanePoint,
                member.PlanePointErrorMetres, member.Normal, member.NormalError, member.UpwardLower, member.HasDiscMaximum,
                member.DiscHeightLower, member.DiscHeightUpper, member.ProposalMask, member.WitnessCount, member.First,
                member.Second);
            Assert.Equal(rebuilt, member);
            Assert.Equal(rebuilt.GetHashCode(), member.GetHashCode());
        }

        if (curvedLedge) return;

        var faces = new CapsuleIncidentFace[capacity];
        CapsuleFeatureResult feature = ((IPhysicsCapsuleFeatures)world).QueryCapsuleFeature(lease, target, probe, pose, band,
            faces, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, feature.Status);
        ReadOnlySpan<CapsuleIncidentFace> publishedFaces = faces.AsSpan(0, feature.Written);
        Assert.False(publishedFaces.IsEmpty);
        var authored = Assert.IsAssignableFrom<IAuthoredSupportQueries>(world);
        var addressedFaces = new CapsuleIncidentFace[capacity];
        var addresses = new int[capacity];
        Array.Fill(addresses, int.MaxValue);
        var addressed = authored.QueryCapsuleFeature(lease, target, probe, pose, band, addressedFaces,
            QueryFilter.StaticsOnly, out int selectedAddress, addresses);
        Assert.Equal(feature, addressed);
        Assert.Equal(feature.FeatureId, selectedAddress);
        Assert.Equal(faces, addressedFaces);
        Assert.Equal(faces.Take(feature.Written).Select(face => face.FaceId), addresses.Take(feature.Written));
        Assert.Equal(int.MaxValue, addresses[feature.Written]);

        foreach (CapsuleIncidentFace face in publishedFaces)
        {
            var rebuilt = new CapsuleIncidentFace(face.FaceId, face.Normal, face.NormalError, face.Incidence);
            Assert.Equal(rebuilt, face);
            Assert.Equal(rebuilt.GetHashCode(), face.GetHashCode());
        }
    }
}
