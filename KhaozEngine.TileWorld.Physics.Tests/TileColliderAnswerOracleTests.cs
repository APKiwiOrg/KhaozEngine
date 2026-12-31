using System;
using KhaozEngine.TileWorld.Physics;
using Xunit;
using static KhaozEngine.Tests.TileWorld.Physics.TileWorldPhysicsTestData;

namespace KhaozEngine.Tests.TileWorld.Physics;

[Collection("AllocSensitive")]
public sealed class TileColliderAnswerOracleTests
{
    [Theory]
    [InlineData(false, 4123,
        "D9AE647D7A197A4F9D8701C3B85178161CF25EEC420EE8D5546FD0D1EAF60E06",
        "4965B574B0D0D5D002A8024C49BB3F82B988616829F8B682433F0DF2918AC23D",
        "B319B63ACD636A273C99C4B78AF8483A602E2ACB2D138AC40F173DEFB5524907",
        "1A1079AC51B6B6ED9148287384E951F1D318CE979DF733355DC1096F5179D465",
        "tile-content-v1/F3F6C43D7522CF69E60DB45BDC04036225FD68E6F2DA82B56D1CE40281BB7496")]
    [InlineData(true, 4097,
        "7B870EB2D4138AB4F6581C2B25BC83217088AE81D668702570CE7A7BDC44D9BD",
        "3CCFE4DBC63FD8923E3661128E8EFC87736E33F28EA52ED6EF0E0560D8F77CEE",
        "46639AF1984320CB38CE19B37335D50C8ECBCAAFA16342B753C062977FFBD28D",
        "8C45C28D60B293160098A178240D1D6473E5BD7AEE3F464B36A21A28FE834EE4",
        "tile-content-v1/14B9E24C0DF1D713D8DFADD0F952C60B7E97D6110A829BFC17036944A8C94C6A")]
    public void ColliderAndMovementAnswersKeepTheirRecordedBytes(bool signedEdges, int count, string geometry,
        string bounds, string hash, string fingerprint, string contentId)
    {
        var document = signedEdges ? TileColliderAnswerOracle.SignedEdgeWorld() : TileColliderAnswerOracle.SeamedWorld();
        var catalogs = Catalogs();
        var expected = new[] { geometry, bounds, hash, fingerprint, contentId };
        var built = TileWorldColliders.Build(document, catalogs);

        Assert.Equal(count, built.Colliders.Count);
        Assert.Equal(expected, TileColliderAnswerOracle.Capture(built));

        var collected = TileWorldColliders.Build(document, catalogs);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Assert.Equal(expected, TileColliderAnswerOracle.Capture(collected));
    }
}
