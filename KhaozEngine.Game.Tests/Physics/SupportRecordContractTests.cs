using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportRecordContractTests
{
    [Fact]
    public void PublishedRecordsKeepTheirReleasedSizes()
    {
        Assert.Equal(64, Unsafe.SizeOf<SupportElement>());
        Assert.Equal(184, Unsafe.SizeOf<SupportFootprintMember>());
        Assert.Equal(24, Unsafe.SizeOf<CapsuleIncidentFace>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublishedRecordsEqualValuesRebuiltFromTheirPublicMembers(bool curvedLedge)
    {
        const float ledgeX = 4;
        const float top = 0.5f;
        const float band = 0.0001f;
        using var scene = new FootSupportScene(SceneVariant.Box)
            .Flat("step", -0.5f, 0.5f, -0.5f, 0.5f, top)
            .Add("ledge", new SphereShape(top), Pose.At(new(ledgeX, 0, 0)));
        float x = curvedLedge ? ledgeX : 0;
        StaticHandle target = scene[curvedLedge ? "ledge" : "step"];
        SupportElementKind kind = curvedLedge ? SupportElementKind.Tangent : SupportElementKind.Polygon;
        var probe = new CapsuleShape(0.25f, 0.25f);
        Pose pose = Pose.At(new(x, top + probe.Radius + probe.Length * 0.5f + band * 0.25f, 0));

        const int capacity = 16;
        var elements = new SupportElement[capacity];
        var joins = new ulong[capacity];
        SupportNeighborhoodResult neighborhood = scene.World.QuerySupportNeighborhood(scene.Lease, probe, pose, band,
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
        SupportFootprintResult footprint = scene.World.QuerySupportFootprint(scene.Lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, footprint.Status);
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
        CapsuleFeatureResult feature = scene.World.QueryCapsuleFeature(scene.Lease, target, probe, pose, band,
            faces, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, feature.Status);
        ReadOnlySpan<CapsuleIncidentFace> publishedFaces = faces.AsSpan(0, feature.Written);
        Assert.False(publishedFaces.IsEmpty);
        foreach (CapsuleIncidentFace face in publishedFaces)
        {
            var rebuilt = new CapsuleIncidentFace(face.FaceId, face.Normal, face.NormalError, face.Incidence);
            Assert.Equal(rebuilt, face);
            Assert.Equal(rebuilt.GetHashCode(), face.GetHashCode());
        }
    }
}
