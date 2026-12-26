using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

/// <summary>Compares the water answer of every boundary case with its two lines in Fixtures/water-reference.txt.</summary>
public sealed class MapWaterReferenceTests
{
    static readonly ReferenceFile Reference = new("water-reference.txt");

    public static TheoryData<string> Cases => new(MapWaterReferenceCases.All.Keys);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Answer_EqualsTheLinesOnFile(string name)
    {
        using WaterCase water = MapWaterReferenceCases.All[name]();
        using WaterAnswer answer = water.Compile();

        IReadOnlyList<MapWaterResourceCell> cells = answer.Water?.Cells ?? [];
        Reference.Check(
            (name, [
                ("status", answer.Status.ToString()),
                ("findings", answer.Findings.Count.ToString(CultureInfo.InvariantCulture)),
                ("capacity", answer.Capacity is { } limit ? FormattableString.Invariant($"{limit.LimitName} {limit.Requested}/{limit.Allowance}") : ""),
                ("cells", Cells(cells, water.TurnedBody)),
                ("clip", Cells(answer.Water?.AcquiredCells.Except(cells) ?? [], water.TurnedBody)),
            ]),
            (name + " witness", [.. Claims("requested", answer.Requested), .. answer.Water is { } compiled ? Claims("acquired", compiled.AcquiredCellWitness) : []]));
    }

    [Fact]
    public void File_HoldsEveryCaseOnce() => Assert.Equal(MapWaterReferenceCases.All.Keys.SelectMany(k => new[] { k, k + " witness" }), Reference.Cases);

    // The corners of a turned body go through a sine, so the cells of that body keep their keys and lose their payload digest.
    static string Cells(IEnumerable<MapWaterResourceCell> cells, string? turnedBody) => string.Join(' ', cells.Select(c => FormattableString.Invariant(
        $"{c.Key.BodyId}/{c.Key.SpaceId}/{Short(c.Key.FragmentId)}@{c.Key.StorageOwner.X},{c.Key.StorageOwner.Z}[{c.Key.X},{c.Key.Z}]{(c.Key.BodyId == turnedBody ? "" : ":" + Short(c.PayloadDigest))}")));

    static string Short(string digest) => digest.Length > 16 ? digest[..16] : digest;

    static (string, string)[] Claims(string witness, MapSceneWitness claims) =>
    [
        (witness, claims.CompleteForScope ? "complete" : "incomplete"),
        (witness + ".required", Set(claims.Required)),
        (witness + ".present", Set(claims.Present)),
        (witness + ".empty", Set(claims.KnownEmpty)),
        (witness + ".unavailable", Set(claims.Unavailable)),
    ];

    static string Set(IReadOnlyList<MapSceneResourceKey> keys) => keys.Count == 0 ? "0" :
        keys.Count + ":" + ReferenceFile.Digest(keys.Select(k => k.Kind + "|" + k.Id).Order(StringComparer.Ordinal));
}
