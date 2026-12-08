using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledSupportPoseTests;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class ExactInstallControlTests
{
    static readonly Quaternion[] Rotations = [Quaternion.Identity, new(0, 1, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f)];
    // Fingerprints cover complete published payloads, with lease and world identity checked before encoding.
    static readonly string[] PlanarExpected =
    [
        "7E29FBEE6F34B4C1721887E44D4A947A380FC5F1068E030BA30F7FC168B9E073",
        "40DB7996BB1BFEA925952F54E184B868E48AB20F032355313ACCE4E2433EB288",
        "2CFFD7DF44724D6C1F50AA35621323D136B56EEA95E1B7847B519B927B1CB929",
        "AC1A1B896FFE0906FA23213926556B80F00F3BE914F87772D15F45CE088A6772",
        "AB66F8B523034CE53CB7B3035462C9F301D55DA881AF7702E9A2402A99666260",
        "0C41244BEB78502A8081ECA41D8149086DD6BC03F1C8C69AB195FC1CD31194CF",
        "40636D3999A5F03E7817D82AEB4A4E1D38AB023A43EBD3D314FD31370130BD7F",
        "7522DF5A0A7D52D52D75012A49937ACD1B050947FE6C9C46C0DF29B62EAEA4DD",
        "15F5F994F7948D263E485FDF1B4EB722C8ED89618F315F233DFC58C879892DCB",
        "1EC38DA9D3AE802A1DE790BD4899E2929D2F836379D735A9D9A34211E2DEB587",
        "4C181A87477B9260546BDA896BD465B785B89DD5078F9EDC4A41CFBCB9A4EACD",
        "B7887B9539D7FB4970FCD3CAD467C0E32B63B87063C58D63B4F8B89DAA9422E8",
        "30B18B9886DC7CCAF24F7606664353DACB7CF901C025BD76F17DA9F8CF745A21",
        "04A47BA1A481FCE7E703AC486A2C98B0D234702979B6F80A5EA7E793A3590B6D",
        "742C57EDB1F5DF0FFC80933066E79F3D396EB1CA9AECA5C04892B4FF7D84A39B",
        "019CB2D2358854E94DD54C0AF52DA2B6AA4B365E80ED103454148D05F93054C2",
        "0DA9C1C5215DFD3703906B3E7DF83437CE701589537004C60D479AE30CDD6C8A",
        "7566F221CC97532BFE7D18621F0F30BF6532456ED317A60FC765C0028E633657",
        "76622DB4626ABBFC416D8BB099E9E7500043AE800F9402892C833C7B74062AE3",
        "398C0D449BAB78375F929816D9913147AF083E2B4876C20E44E788BC2E2FA928",
        "6D1A11E99FC2028E248F0385A44823B120CB164C5D31520EB07470CD4957EB3A",
        "BB4A6971A77C9B87F02CFA66AE9B06C84587B93070D335E1943E4EF793D148C9",
        "08B50E417A9D25DC1463E30ACA9AB037762D98382BD9F9DDEACE74E3851BBA9C",
        "6A058D98B02209C470F1FE0DCCB723935E09D5541EBB53A528F7D54529BBA470",
    ];
    static readonly string[] CurvedExpected =
    [
        "96878F143483A33A1424024B7367E0C4E2148BD8B4901277B64C381FAE47695C",
        "68DAB2856DAB93059A572789FB2F2196F75BD30BE4C71252A39DCFB0E9BCDE4A",
        "B13C2D97EC35F84AE77FD2B811BA441BE12B76EB63ACDAC66CEE2884D777AEF6",
        "210D4051E122B58DB97EA5C6CEF7DB9CBBF147B8E33CBEA002FA2ECC86FF68B1",
        "E430FDB832F98988E62EFEC78B550C62D20A8A738AD0CA77308613243DAB8859",
        "4F2AF84DCC83E2B1D881343E81F81DD2E44D443EA0055BF918549E65439A94B7",
        "AD0B66F4953832CA8166C6AD3CA9604AB39FB58C9879E2B0051BB45D512C6DFE",
        "BEF405D581FFF45D6EBB6000CA027BFD40D357DF99C3AACF87550350D96EFE78",
        "ABF404D0F1B42F6B6AF5213D2E1CBA6F4ABFB15C70BC06B2E5E1954C2AF74114",
        "31F898C4491D42279BD7547AE6F4ABE264C397C22D882B61BA0AE851AF7447DE",
        "A778FB9EFC2935E5C49D426C05AB8C689487687283213C3AD2D6A3FC9012BF20",
        "1706DA279EE8FBDBE0DDD41CC5E91CD6EAF0853FDC233B225FD8CFC3977CAB41",
        "9EA6549D6121B644123900E0B0DCA086AC0149F6459F570DF3D70DB1C4F210C2",
        "99F051B5FC9BFF8FE6B1D24DEFC8B3EAEC42B063DC52661C61DEF3875BA8B9F2",
        "C058937CE7CB55049D4D7FB0A583416D6F5646A22A60FDDF10F8585A6F0999B9",
        "33535CB26FB6970DE8A88E2CC4E34A346EFB334F7BE3992EA5FC7E205C74B5CD",
        "F62F72C003BDE18428FE2009E41BBE8A02737A31471BABDC6EA218A633166E4D",
        "373B1FFDEB01C7482C7F428237FC2E7F0D7F76A89F2005109E6B0941041B7C71",
        "253D46E81412DF5C1ED6B09AB2DBD78C8772E292B39BC5476F7A591B1984A11F",
        "C5C811031DEDFA92D697C6B64514CB0AFDFA146229DA28267D8B52221110544A",
        "39C45DAFEEC3017EB422091B8CB2F417EB114C7A19786BF1A4136183480132B9",
        "FF8833E3274B0C283432084DBEC58854D2CAB01CAC548F68F3F5578E2A74364D",
        "A778FB9EFC2935E5C49D426C05AB8C689487687283213C3AD2D6A3FC9012BF20",
        "1D88F7532D975B036F3DA59D0698D9B7E7F86CC8F4F91FAD7276CE7220585F36",
        "6B60F016D7D7E13F0215E2D31340D152DC15D0822FEBE6FC6F855FB58540C0A2",
        "4024973AAE3D23EDCC92899A72F541E4B69098F4E6F0EF3FE3A46F88B43D036C",
        "A2BF2FE2E04BBB55CB59B26A05EC08EEC060A802F99BED2DE09768F90C055B7A",
        "B5491A13B86A45446603CEBAF0BB8B22CB1C99DD1F50D0C0921F7FB8EEA60F23",
        "078258D7DDBC7418C3864CA3B996627708AA9C38C62CD1F201F567D00C84AA81",
        "1A861E5A96D82070B791AA632FF47DB82473414F9589B9A5C23E044FDEF90B35",
        "EBBEE8BB8877C446C77A0936DA6621F5ACC782AB3B0796A510D89A6DC91681D4",
        "BC6787454AE1AE85DFFB883D92238A7A6E224AA2887AF9252E0809D4DB8F1ABC",
        "54B63433E25F814956005D0211360B375059E327EBDFE8E8451FF20047A15F49",
        "C96CA04B0A80D632D20E603C6C2A5E5945A0B43A6BFA85E7C17131081F02CA4A",
        "4046406C77ED521B31D19F6FC3AC2ED60E847D330C9CAFE34C659299EB2A13F3",
        "CB715C0DF04269642476C47DC769FA2E0C506165EA4E79E775D31342FE3F52F9",
        "8C0A4DF38DC9FD461FBE03F9F1B0A680B11783101A7425FCB2D5571228459278",
        "997AE3510D4DD61C8544A460E1A19E7EC6673FD63F469D97DF3884B4C065924E",
        "9064C6F86F57A8F51F807EC76EDDCDE023D2527158BC259F5454C2ADA6292354",
        "39BA6A82D52D5C566A9F8AD86BFFC58E38F2FF604CADB56EBC69DA3A5D078AE9",
        "C95213FFF86A39902E4E20EC71C4A37109DE465C7FC24C9F1A6B7C92567C47CF",
        "8C914490D0ED2946F0C5D67753E3A77F25440A418AAB72B38CA4A89E97A04613",
        "8C389410C5A546AA8B3B0A84F67B01DBBB5288891C2BEF02E03B03285BDB4594",
        "8068C095CDDF25A5A7F0F83BBD0F5F1083E0E5DBA638306B1A390AA2358E7831",
        "7A676F43CAEAADC1F2A698BA8971A6EA021C08C8520EF7202EBDF046CD12FBC9",
        "6BF1713F0BDA409314071C95B3AC902ACE5FCB74893F7ECBDF87B22B18354124",
        "4046406C77ED521B31D19F6FC3AC2ED60E847D330C9CAFE34C659299EB2A13F3",
        "7FA37B1E0ABF069730CA78C2A3F637BB5DE889B218FF244442126596CBB7D71C",
        "5971EE0DA8A0543C34B37EFCC6ECA72C490DB4FD69250A6078E1559C160160DD",
        "B09F910AECB8CCDAA9BE76EBEAD165C7A2B64A35EAC539B603D8CD793BE161E7",
        "AE1A593D3F7B0D1608A3940D6DCE684E7881237E9D32B9975E1AEA8FFC503ABA",
        "A995A8FBA752BD145E00ED6D1A72182C1312A7B74030C0763E63D913D5B01243",
        "7EF284838A8DB56253C092E56BA652F3FC75B19261209FBD138229CB507CC852",
        "AE1A593D3F7B0D1608A3940D6DCE684E7881237E9D32B9975E1AEA8FFC503ABA",
        "86320E8C8A445C441C5C9F5AEECD5C1EC7CF8DFE32233632844649A08B560103",
        "E8E2369202F4907B7228B944A329E197BB1E555B002D23A68D39CD9C662B6726",
        "3928F64A29015B3D9F5043B84FF0C4DA47367AAB1DA15B769A416CE7B4F1E396",
        "CCEE75ECC19BE8F61B0DC4724FF43286F66EC0083F7B60B6608D69E2A71FC309",
        "3FB845D599C8498DBB77F5F76699A201BCE156BC7CB3696F4B988CA708AA8A5E",
        "473F76B9309ECE200D262BD78A4C1A34624FD875926FE1778E3CB6B44A9228C5",
        "D01C6C039240E6C98541DCF71AB2FD5BBE6AC57A7B24985BEC5780CF02B941E9",
        "28160DFA7B9E8E299BA6FDEEB6952A7B97BCD31C77C9E156F6BE6B4D6B8AC518",
        "AC7E285F9FA3600D4E71969AF0CA391B15334006CD9EEC4063E5AAD807DFC4D8",
        "C0971650F34EDEB0372ACED882C027F70AC473377703E4F49E6EE2CE944BE935",
        "22931F768C4E82F28F72AA6E92E962C27AE183AF41432792DD108AD0590D97FB",
        "AC7E285F9FA3600D4E71969AF0CA391B15334006CD9EEC4063E5AAD807DFC4D8",
        "3C98233D490B8CFEB6BA73465721F933E413A549FBB5DFFCE1FD0644C35E8325",
        "37F007036180171789814AB99507A3B79B4C12C85CA15414A62F10278CC88A39",
        "AD55813E35C25111B90F85AC1AB90F7F081059447412D279AD4220C745A8DA9C",
        "01F6CA27ED748C527142373C309875EF4FAC004D7EA75E053410EC58A64807BF",
        "3FB845D599C8498DBB77F5F76699A201BCE156BC7CB3696F4B988CA708AA8A5E",
        "E95A22035420035DD5F47AAACA8FC56B289C872ABDABE303ABE287911069399D",
    ];

    public static IEnumerable<object[]> PlanarRows()
    {
        for (int row = 0; row < PlanarExpected.Length; row++) yield return [row];
    }

    public static IEnumerable<object[]> CurvedRows()
    {
        for (int row = 0; row < CurvedExpected.Length; row++) yield return [row];
    }

    [Theory, MemberData(nameof(PlanarRows)), Trait("Category", "PhysicsParity")]
    public void ExactPlanarInstallsKeepTheFrozenJoltPayload(int row)
    {
        var rotation = Rotations[row / 8];
        float zero = SignedZero(row / 4);
        var shape = PlanarShape(row % 4);
        var pose = new Pose(new(zero, -1, zero), rotation);
        var request = SupportFootprintTests.Request(x: zero, z: zero);
        var probe = Pose.At(new(zero, 0.205f, zero));
        string actual = Fingerprint(shape, pose, request, probe, true, SupportProposalStatus.Contact);
        Assert.True(PlanarExpected[row] == actual, $"Expected SHA256 {PlanarExpected[row]}, actual SHA256 {actual}");
    }

    [Theory, MemberData(nameof(CurvedRows)), Trait("Category", "PhysicsParity")]
    public void ExactCurvedInstallsKeepTheFrozenJoltPayload(int row)
    {
        var rotation = Rotations[row / 24];
        float zero = SignedZero(row / 12);
        int shapeIndex = row / 3 % 4, axisIndex = row % 3;
        var (shape, centre) = CurvedShape(shapeIndex);
        Vector3 position = -Vector3.Transform(centre, rotation);
        position = new(position.X == 0 ? zero : position.X, position.Y, position.Z == 0 ? zero : position.Z);
        var pose = new Pose(position, rotation);
        Vector2 axis = axisIndex switch { 0 => new(zero, zero), 1 => new(0.125f, 0.125f), _ => new(0.375f, zero) };
        var request = SupportFootprintTests.Request(x: axis.X, z: axis.Y, lower: -1, upper: 1);
        float top = shapeIndex == 0 || row / 24 == 2 ? 0.25f : shapeIndex == 2 ? 0.5f : 0.75f;
        var probe = Pose.At(new(axis.X, top + 0.205f, axis.Y));
        var axisVerdict = axisIndex == 2 ? SupportProposalStatus.Miss : SupportProposalStatus.Contact;
        string actual = Fingerprint(shape, pose, request, probe, axisIndex == 0, axisVerdict);
        Assert.True(CurvedExpected[row] == actual, $"Expected SHA256 {CurvedExpected[row]}, actual SHA256 {actual}");
    }

    static string Fingerprint(PhysicsShape shape, Pose pose, SupportFootprintRequest request,
        Pose neighborhoodPose, bool hasNeighborhood, SupportProposalStatus axisVerdict)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle owner = world.AddStatic(shape, pose);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var footprint = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world);
        var neighborhood = Assert.IsAssignableFrom<IPhysicsSupportNeighborhood>(world);
        var members = new SupportFootprintMember[256];
        var elements = new SupportElement[256];
        var joins = new ulong[1024];
        var result = footprint.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.True(result.Members > 0);
        Assert.Equal(axisVerdict, result.AxisVerdict.Status);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        foreach (var member in members.Take(result.Members))
        {
            Assert.Equal(owner, member.Static);
            if (member.WitnessCount == 2)
            {
                Assert.Equal(SupportWitnessRole.Axis, member.First.Role);
                Assert.Equal(SupportWitnessRole.Footprint, member.Second.Role);
            }
        }

        string published = FootprintBits(result);
        using (SupportReferenceEvaluation.Begin())
        {
            var reference = footprint.QuerySupportFootprint(lease, request, members, joins);
            Assert.Equal(published, FootprintBits(reference));
        }

        var near = neighborhood.QuerySupportNeighborhood(lease, new CapsuleShape(0.2f, 0.01f),
            neighborhoodPose, 0.0001f, elements, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, near.Status);
        if (hasNeighborhood) Assert.True(near.Elements > 0);
        Assert.All(elements.Take(near.Elements), element => Assert.Equal(owner, element.Static));
        string bits = string.Join("\n", Raw(pose, world, lease), Raw(request, world, lease),
            Raw(neighborhoodPose, world, lease), published, Raw(near, world, lease),
            string.Join(" ", elements.Take(near.Elements).Select(element => Raw(element, world, lease))),
            JoinBits(near.Elements, near.JoinWordsPerRow));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bits)));

        string FootprintBits(SupportFootprintResult read) => string.Join("\n", Raw(read, world, lease),
            string.Join(" ", members.Take(read.Members).Select(member => Raw(member, world, lease))),
            JoinBits(read.Members, read.JoinWordsPerRow));

        string JoinBits(int rows, int stride) =>
            string.Join(" ", joins.Take(rows * stride).Select(word => word.ToString("X16")));
    }

    static float SignedZero(int sign) => (sign & 1) == 0 ? 0f : BitConverter.Int32BitsToSingle(int.MinValue);

    static PhysicsShape PlanarShape(int index)
    {
        var box = new BoxShape(Vector3.One);
        if (index == 0) return box;
        if (index == 2) return new CompoundShape([new(box, Pose.Identity), new(box, Pose.Identity)]);

        var corners = new Vector3[8];
        for (int i = 0; i < corners.Length; i++)
            corners[i] = new((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
        if (index == 1) return new ConvexHullShape(corners);

        int[][] faces = [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]];
        return new TriangleMeshShape(corners, faces.SelectMany(f => new[] { f[0], f[2], f[1], f[0], f[3], f[2] }).ToArray());
    }

    static (PhysicsShape Shape, Vector3 Centre) CurvedShape(int index)
    {
        var capsule = new CapsuleShape(0.25f, 1);
        var childCentre = new Vector3(0.125f, 0.25f, -0.125f);
        return index switch
        {
            0 => (new SphereShape(0.25f), Vector3.Zero),
            1 => (capsule, Vector3.Zero),
            2 => (new CylinderShape(0.25f, 1), new(0, 0.5f, 0)),
            _ => (new CompoundShape([new(new BoxShape(Vector3.One), Pose.At(new(4, 0, 0))),
                new(capsule, Pose.At(childCentre))]), childCentre),
        };
    }
}
