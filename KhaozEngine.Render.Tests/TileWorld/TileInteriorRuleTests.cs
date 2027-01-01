using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>What a tile world cuts out for its rooms and roofs, read from the field that the view publishes.</summary>
public sealed class TileInteriorRuleTests
{
    static readonly InteriorWindow Window = new(new Vector2(8f, -16f), 0.25f, 32);

    [Fact]
    public void TwoStoreysChooseOnlyTheRoofAbove()
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 2, 2), 0);
        Indoors(doc, new TileRect(10, 10, 2, 2), 1);
        for (int plane = 1; plane < 4; plane++) doc.AddObject("roof_flat", 10, 10, plane, 0);

        AssertSpan(Field(doc), 10, 10, 0f, 7f);
    }

    [Fact]
    public void HighestIndoorPlaneDerivesItsCeilingWithoutARoofPlane()
    {
        TileWorldDocument doc = World(2);
        Indoors(doc, new TileRect(10, 10, 2, 2), 1);
        doc.PlaneHeight = 4f;
        doc.SetCornerHeightCm(11, 11, 1, 225);
        doc.AddObject("roof_flat", 10, 10, 1, 0);

        AssertSpan(Field(doc), 10, 10, 2.25f, 6.25f);
    }

    [Fact]
    public void RoomsKeepTheirCourtyardAndTheStoreysOfEachColumn()
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 3, 3), 0);
        doc.SetSettings(11, 11, 0, TileSettings.None);
        doc.SetSettings(12, 12, 1, TileSettings.Indoors);

        InteriorHeightField field = Field(doc);

        Assert.False(field.Contains(new Vector3(11.5f, 1f, -11.5f)));
        AssertSpan(field, 10, 11, 0f, 3f);
        AssertSpan(field, 12, 12, 0f, 6f);
        AssertSpan(field, 10, 12, 0f, 3f);
    }

    [Theory]
    [InlineData(0, 11, 10)]
    [InlineData(1, 10, 9)]
    [InlineData(2, 9, 10)]
    [InlineData(3, 10, 11)]
    public void OuterWallIsAcceptedAndInnerWallIsReported(int rotation, int innerX, int innerZ)
    {
        TileWorldDocument doc = World();
        doc.SetSettings(10, 10, 0, TileSettings.Indoors);
        doc.SetSettings(innerX, innerZ, 0, TileSettings.Indoors);
        TileObject wall = doc.AddObject("wall", 10, 10, 0, rotation);
        Assert.True(Field(doc).Contains(new Vector3(10.5f, 1f, -10.5f)));

        wall.Rotation = (rotation + 2) & 3;
        InteriorHeightField field = Field(doc, "interior.wall-inner-edge", wall);

        Assert.False(field.Contains(new Vector3(10.5f, 1f, -10.5f)));
        Assert.True(field.Contains(new Vector3(innerX + 0.5f, 1f, -innerZ - 0.5f)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WallCornerOwnsBothEdges(int rotation)
    {
        TileWorldDocument doc = World();
        doc.SetSettings(10, 10, 0, TileSettings.Indoors);
        doc.AddObject("wall_corner", 10, 10, 0, rotation);
        doc.AddObject("wall_corner", 10, 10, 0, (rotation + 2) & 3);

        AssertSpan(Field(doc), 10, 10, 0f, 3f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OppositeEdgeCanBeOwnedOnThisTileOrTheNeighbour(bool neighbour)
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 9, 1, 3), 0);
        TileObject wall = doc.AddObject("wall", 10, 10, 0, 0);
        TileObject owner = doc.AddObject("wall_corner", neighbour ? 11 : 10, 10, 0, neighbour ? 3 : 1);
        AssertSpan(Field(doc), 10, 10, 0f, 3f);

        doc.RemoveObject(owner.Id);

        Assert.False(Field(doc, "interior.wall-inner-edge", wall)
            .Contains(new Vector3(10.5f, 1f, -10.5f)));
    }

    [Fact]
    public void UnsafeWallExcludesOnlyItsPlane()
    {
        TileWorldDocument doc = World();
        doc.SetSettings(10, 10, 0, TileSettings.Indoors);
        doc.SetSettings(10, 10, 1, TileSettings.Indoors);
        doc.AddObject("wall", 10, 10, 0, 0);
        doc.AddObject("roof_flat", 10, 10, 2, 0);

        AssertSpan(Field(doc, "interior.wall-inner-edge"), 10, 10, 3f, 7f);
    }

    [Theory]
    [InlineData(1, 3f)]
    [InlineData(2, 6f)]
    public void UnsafeStoreyStopsTheColumnBeforeThatStorey(int unsafePlane, float ceiling)
    {
        TileWorldDocument doc = World();
        for (int plane = 0; plane < 3; plane++) doc.SetSettings(10, 10, plane, TileSettings.Indoors);
        TileObject wall = doc.AddObject("wall", 10, 10, unsafePlane, 0);
        for (int plane = 1; plane < 4; plane++) doc.AddObject("roof_flat", 10, 10, plane, 0);

        AssertSpan(Field(doc, "interior.wall-inner-edge", wall), 10, 10, 0f, ceiling);
    }

    [Fact]
    public void MixedRoofEligibilityKeepsTheEligibleColumnRoof()
    {
        TileWorldDocument doc = World();
        doc.SetSettings(10, 10, 0, TileSettings.Indoors);
        for (int plane = 0; plane < 3; plane++) doc.SetSettings(11, 10, plane, TileSettings.Indoors);
        doc.AddObject("wall", 11, 10, 1, 0);
        doc.AddObject("roof_flat", 10, 10, 1, 0);
        doc.AddObject("roof_flat", 10, 10, 3, 0);

        InteriorHeightField field = Field(doc, "interior.wall-inner-edge");

        AssertSpan(field, 10, 10, 0f, 4f);
        AssertSpan(field, 11, 10, 0f, 3f);
    }

    [Fact]
    public void DisjointIndoorStoreysKeepOnlyTheLowestContiguousRun()
    {
        TileWorldDocument doc = World();
        doc.SetSettings(10, 10, 0, TileSettings.Indoors);
        doc.SetSettings(10, 10, 2, TileSettings.Indoors);
        doc.AddObject("roof_flat", 10, 10, 1, 0);
        doc.AddObject("roof_flat", 10, 10, 3, 0);

        AssertSpan(Field(doc), 10, 10, 0f, 3f);
    }

    [Fact]
    public void DiagonalBoundaryIsExcluded()
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 3, 3), 0);
        TileObject boundary = doc.AddObject("diag_wall", 10, 11, 0, 0);
        doc.AddObject("diag_wall", 11, 11, 0, 1);

        InteriorHeightField field = Field(doc, "interior.diagonal-wall", boundary);

        Assert.False(field.Contains(new Vector3(10.5f, 1f, -11.5f)));
        Assert.True(field.Contains(new Vector3(11.5f, 1f, -11.5f)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    [InlineData("bad")]
    public void UnreadableRoofFallsBackOnce(string? meshRef)
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 2, 2), 0);
        TileWorldCatalogs catalogs = Catalogs();
        catalogs.Archetype("roof_flat")!.MeshRef = meshRef!;
        TileObject roof = doc.AddObject("roof_flat", 10, 10, 1, 0);
        doc.AddObject("roof_flat", 11, 10, 1, 0);

        TileInteriorBuildOutput built = Build(doc, catalogs, new Meshes(), Window);

        AssertIssue(built, "interior.roof-mesh", roof);
        AssertSpan(built.Field!, 10, 10, 0f, 3f);
    }

    [Theory]
    [InlineData(1f, 0.25f)]
    [InlineData(1.2f, 0.24f)]
    [InlineData(1.5f, 0.25f)]
    public void CellSizeDividesTile(float tileSize, float expected)
    {
        float cellSize = TileInteriorBuild.CellSizeFor(tileSize);
        Assert.Equal(expected, cellSize);
        Assert.Equal(tileSize, cellSize * MathF.Round(tileSize / cellSize), 5);
    }

    [Fact]
    public void EncodingCoversTheWholeWorld()
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 2, 2), 0);
        Indoors(doc, new TileRect(30, 30, 2, 2), 0);
        for (int z = 30; z <= 32; z++)
            for (int x = 30; x <= 32; x++) doc.SetCornerHeightCm(x, z, 0, short.MinValue);
        for (int z = 10; z <= 12; z++)
            for (int x = 10; x <= 12; x++) doc.SetCornerHeightCm(x, z, 1, short.MaxValue);
        doc.AddObject("roof_flat", 10, 10, 1, 0);

        TileInteriorBuildOutput local = Build(doc, Catalogs(), new Meshes(), Window);
        TileInteriorBuildOutput distant = Build(doc, Catalogs(), new Meshes(), new InteriorWindow(new Vector2(28f, -36f), 0.25f, 32));

        Assert.Equal(-327.68f, local.Field!.BaseY);
        Assert.True(local.Field.StepY > 0.01f);
        Assert.Equal((local.Field.BaseY, local.Field.StepY), (distant.Field!.BaseY, distant.Field.StepY));
        foreach (TileInteriorBuildOutput built in new[] { local, distant })
            Assert.StartsWith("interior.step:", Assert.Single(built.Issues), StringComparison.Ordinal);
        Assert.Equal(0, local.Field.OutOfRangeCells);
        Assert.True(local.Field.Contains(new Vector3(10.5f, 300f, -10.5f)));
    }

    [Fact]
    public void RoofEavesOutsideTheOutlineAreNeverCut()
    {
        TileWorldDocument doc = World();
        Indoors(doc, new TileRect(10, 10, 2, 2), 0);
        doc.AddObject("roof_flat", 10, 10, 1, 0);

        InteriorHeightField field = Build(doc, Catalogs(), new Meshes { Mesh = Roof(1.5f) }, Window).Field!;

        Assert.True(field.Contains(new Vector3(10.125f, 3.5f, -10.125f)));
        Assert.False(field.Contains(new Vector3(9.875f, 3.5f, -10.125f)));
        Assert.False(field.Contains(new Vector3(12.125f, 3.5f, -10.125f)));
    }

    [Fact]
    public void AMeshThatWasExportedAgainRaisesTheRoofInTheNextBuild()
    {
        TileWorldDocument doc = World();
        TileWorldCatalogs catalogs = Catalogs();
        Indoors(doc, new TileRect(10, 10, 2, 2), 0);
        doc.AddObject("roof_flat", 10, 10, 1, 0);
        var meshes = new Meshes();
        AssertSpan(Build(doc, catalogs, meshes, Window).Field!, 10, 10, 0f, 4f);

        meshes.Mesh = Roof(1f, 700f);

        InteriorHeightField changed = Build(doc, catalogs, meshes, Window).Field!;
        Assert.True(changed.StepY > 0.01f);
        Assert.True(changed.Contains(new Vector3(10.5f, 700f, -10.5f)));
    }

    [Fact]
    public void AWorldWithoutARoomHasAnEmptyFieldAndNoIssues()
    {
        InteriorHeightField field = Field(World());

        Assert.False(field.Texels.Span.ContainsAnyExcept((byte)0));
        Assert.Equal((0f, 0.01f), (field.BaseY, field.StepY));
    }

    [Theory]
    [InlineData(1f, 1, 4)]
    [InlineData(1f, -2, 4)]
    [InlineData(1.2f, 1, 5)]
    [InlineData(1.2f, -2, 5)]
    public void EveryTileCellSurvivesBothSidesOfARecentre(float tileSize, int tile, int cellsPerTile)
    {
        TileWorldDocument doc = World(2, RegionCoord.Of(tile, tile));
        doc.TileSize = tileSize;
        doc.SetSettings(tile, tile, 0, TileSettings.Indoors);
        float cellSize = TileInteriorBuild.CellSizeFor(tileSize);
        foreach (Vector2 focus in new[] { Vector2.Zero, new Vector2(64f) })
        {
            var window = InteriorWindow.Centred(focus, cellSize, InteriorWindow.CellsFor(512f, cellSize));
            InteriorHeightField field = Build(doc, Catalogs(), new Meshes(), window).Field!;
            int retained = 0;
            double originX = Math.Round(window.Min.X / (double)cellSize);
            double originZ = Math.Round(window.Min.Y / (double)cellSize);
            for (int z = 0; z < window.Cells; z++)
                for (int x = 0; x < window.Cells; x++)
                    if (field.TryGetSpan(x, z, out _, out _))
                    {
                        Assert.InRange(originX + x, tile * cellsPerTile, (tile + 1) * cellsPerTile - 1);
                        Assert.InRange(originZ + z, -(tile + 1) * cellsPerTile, -tile * cellsPerTile - 1);
                        retained++;
                    }
            Assert.Equal(cellsPerTile * cellsPerTile, retained);
            for (int z = 0; z < cellsPerTile; z++)
                for (int x = 0; x < cellsPerTile; x++)
                    Assert.True(field.Contains(new Vector3(
                        (float)((tile * cellsPerTile + x + .5) * cellSize), 1f,
                        (float)((-(tile + 1) * cellsPerTile + z + .5) * cellSize))));
        }
    }

    // The field of a world with readable roofs, and one issue with this code or none at all.
    static InteriorHeightField Field(TileWorldDocument doc, string? code = null, TileObject? about = null)
    {
        TileInteriorBuildOutput built = Build(doc, Catalogs(), new Meshes(), Window);
        if (code is null) Assert.Empty(built.Issues);
        else AssertIssue(built, code, about);
        return built.Field!;
    }

    static void AssertIssue(TileInteriorBuildOutput built, string code, TileObject? about)
    {
        string issue = Assert.Single(built.Issues);
        Assert.StartsWith(code + ":", issue, StringComparison.Ordinal);
        if (about is not null) Assert.Contains($"#{about.Id} ", issue, StringComparison.Ordinal);
    }

    static TileInteriorBuildOutput Build(TileWorldDocument doc, TileWorldCatalogs catalogs, Meshes meshes, InteriorWindow window)
    {
        using TileRendererLease lease = TileGroundLease.Take(doc, catalogs);
        return TileInteriorBuild.Run(new TileInteriorBuildInput(lease, meshes, window, null));
    }

    // Reads the middle of one tile.
    static void AssertSpan(InteriorHeightField field, int tileX, int tileZ, float floor, float top)
    {
        int cellX = (int)((tileX + 0.5f - Window.Min.X) / Window.CellSize), cellZ = (int)((-tileZ - 0.5f - Window.Min.Y) / Window.CellSize);
        Assert.True(field.TryGetSpan(cellX, cellZ, out float floorY, out float topY));
        Assert.Equal(floor, floorY, 4);
        Assert.Equal(top, topY, 4);
    }

    static TileWorldDocument World(int planeCount = 4, RegionCoord region = default)
    {
        var doc = new TileWorldDocument { Id = "interiors", DisplayName = "Interiors", PlaneCount = planeCount };
        doc.GetOrCreateRegion(region);
        return doc;
    }

    static TileWorldCatalogs Catalogs()
    {
        TileWorldCatalogs catalogs = TileWorldCatalogs.Greybox();
        TileObjectArchetype roof = catalogs.Archetype("roof_flat")!;
        roof.SizeX = roof.SizeZ = 2;
        roof.MeshRef = "roof";
        return catalogs;
    }

    static void Indoors(TileWorldDocument doc, TileRect rect, int plane)
    {
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++) doc.SetSettings(x, z, plane, TileSettings.Indoors);
    }

    static ClearanceMesh Roof(float halfSize = 1f, float height = 1f) => new(
        new[] { new Vector3(-halfSize, height, -halfSize), new Vector3(halfSize, height, -halfSize),
            new Vector3(halfSize, height, halfSize), new Vector3(-halfSize, height, halfSize) },
        new[] { 0, 1, 2, 0, 2, 3 });

    sealed class Meshes : ITileMeshGeometry
    {
        public ClearanceMesh Mesh { get; set; } = Roof();

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh,
            [NotNullWhen(false)] out string? error)
        {
            if (meshRef == "bad") throw new ArgumentException("bad roof geometry");
            mesh = meshRef == "roof" ? Mesh : null;
            error = mesh is null ? "mesh missing" : null;
            return mesh is not null;
        }
    }
}
