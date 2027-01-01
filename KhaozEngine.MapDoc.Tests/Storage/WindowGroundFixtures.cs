using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.MapDoc.Storage;

/// <summary>Ground in a row of full slots, one cell deep, and what stands in patches far from a window at its western end.</summary>
internal static class WindowGroundFixtures
{
    internal static readonly MapPatchKey Near = new("ground", 0, 0), Next = new("ground", 1, 0), Far = new("ground", 20, 0);
    /// <summary>A ceiling and a floor above the eastern end of the first patch. A window at its western end does not meet them.</summary>
    internal static readonly MapPatchKey Roof = new("roof", 0, 0), Upper = new("upper", 0, 0);
    static readonly MapPatchKey Over = new("roof", 40, 0);
    static readonly MapLatticeFrame Frame = new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);

    /// <summary>Each patch has the outdoors on its first and last cell, so each one touches the next.</summary>
    internal static MapSurfaceSet Row(int patches)
    {
        var set = new MapSurfaceSet();
        set.Refs.Add(Surface("ground", MapSurfaceRole.SupportFloor));
        for (int i = 0; i < patches; i++)
        {
            MapSurfacePatch patch = Add(set, new("ground", i, 0), 0, 0);
            if (i == 0) patch.Records.Add(Space("outside"));
            patch.Records.Add(new MapSpaceFootprint("cells-" + i, new("outside", Near), patch.Key, [0, 63],
                new(MapBoundKind.SupportFloor, "ground", null), new(MapBoundKind.OpenTop, null, null)));
        }
        return set;
    }

    /// <summary>Adds the patch far away with these records and one more that the ground under the window names.</summary>
    internal static MapSurfaceSet Named(MapSurfaceSet set, params MapTopologyRecord[] records)
    {
        MapSurfacePatch far = Add(set, Far, 0, 0);
        far.Records.Add(Space("named"));
        far.Records.AddRange(records);
        set.Patches[Near].Records.Add(Space("inside") with { Parent = new("named", Far) });
        return set;
    }

    /// <summary>The rows of all cases in one map.</summary>
    internal static MapDocument Document() => new()
    {
        Id = "ground", Bounds = new() { MinX = 0, MinZ = 0, MaxX = 2944, MaxZ = 64 },
        SupportRecipe = MapSupportRecipe.AuthoredBindingsV2, ResolverIdentity = new(1, 2), Surfaces = All(),
        BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "storey", "Storey", null)] },
    };

    internal static MapSurfaceSet All()
    {
        MapSurfaceSet set = Row(12);
        foreach (var (key, role) in new[] { (Roof, MapSurfaceRole.Ceiling), (Upper, MapSurfaceRole.SupportFloor) })
        {
            set.Refs.Add(Surface(key.SurfaceId, role));
            Add(set, key, 40, 400).Records.Add(Space("of-" + key.SurfaceId));
        }
        set.Patches[Near].Records.AddRange([Chain("low", Near), Chain("high", Roof), new MapHorizontalOpening("hole", Near, [0]),
            new MapHorizontalOpening("shaft", Upper, [41]), Space("caller") with { Parent = new("called", Far) },
            Space("twin") with { AliasOf = new("first-twin", Far) },
            new MapCavePortal("gate", new("outside", Near), new("caller", Near), Edge(Near), new("low", Near), new("eave", Far))]);
        Named(set, [.. Room("here", 0), .. Room("there", 1280), .. Room("called", 1290), .. Room("loose", 0, 2),
            Space("beside") with { Parent = new("parent", Over) }, Strip("wall", "low", "high", Near), Link("stairs", "hole", Near),
            Chain("far-low", Far), Chain("far-high", Far), new MapHorizontalOpening("far-hole", Far, [0]),
            Strip("far-wall", "far-low", "far-high", Far), Link("far-stairs", "far-hole", Far),
            // Each of these hangs on one record that the window holds, the strip by its upper chain and the link by its portal.
            Space("first-twin"), Chain("hung-low", Far), new MapBoundaryChain("eave", MapChainKind.Authored, null, [.. Edge(Far).Select(v => new MapChainVertex(v, 300))]),
            Strip("hung", "hung-low", "eave", Far),
            new MapHorizontalOpening("gate-hole", Far, [1]), Link("gate-stairs", "gate-hole", Far) with { Portals = [new("gate", Near)] }]);
        AddFiltered(set);
        for (int i = 0; i < set.Refs.Count; i++)
            set.Refs[i] = set.Refs[i] with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(set.Refs[i], set.Patches.Where(p => p.Key.SurfaceId == set.Refs[i].Id)
                .Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p.Value)))) };
        return set;
    }

    /// <summary>One cell of ground whose chains take their heights from two ceilings. The far one has a room over the ground, and the parent of that room
    /// stands in the near one, beside a space under a vault. A window of floors alone finds none of the ceilings.</summary>
    static void AddFiltered(MapSurfaceSet set)
    {
        MapPatchKey far = new("roof", 45, 0), vault = new("vault", 40, 0);
        set.Refs.Add(Surface("vault", MapSurfaceRole.Ceiling));
        MapSurfacePatch ground = Add(set, new("ground", 40, 0), 63, 0);
        ground.CellMinX = 0;
        ground.Records.AddRange([Chain("over-edge", Over), Chain("far-edge", far)]);
        Add(set, Over, 0, 400).Records.AddRange([Space("parent"), Space("sibling"), new MapSpaceFootprint("under-vault", new("sibling", Over), Over, [2],
            new(MapBoundKind.SupportFloor, "ground", null), new(MapBoundKind.Ceiling, "vault", null))]);
        Add(set, vault, 0, 600).Records.Add(Space("of-vault"));
        Add(set, far, 0, 400).Records.AddRange([Space("attic") with { Kind = MapSpaceKind.Room, Parent = new("parent", Over) },
            new MapPrismDomain("attic-ring", 1, new("attic", far), new("parent", Over), "", "storey", new(Frame, [new(2560, 0, 2562, 1)], []), 4, 6)]);
    }

    static MapSurfaceRef Surface(string id, MapSurfaceRole role) => new(id, Frame, role, MapPresencePolicy.Native, null, null, new string('0', 64));
    /// <summary>A patch from the cell <paramref name="from"/> to the end of its slot.</summary>
    static MapSurfacePatch Add(MapSurfaceSet set, MapPatchKey key, int from, int height)
    {
        MapSurfacePatch patch = MixedResolutionFixtures.Patch(key, 64 - from, 1, (x, _) => height + (int)(key.SlotX * 7 + x) % 5);
        patch.CellMinX = from;
        set.Patches.Add(key, patch);
        return patch;
    }

    internal static MapSpaceDoc Space(string id) => new(id, MapSpaceKind.Exterior, null, null, [], [], [], []);

    /// <summary>A room of the patch far away, with its ring from the cell <paramref name="x"/>, <paramref name="z"/> on. The ground is one cell deep.</summary>
    internal static MapTopologyRecord[] Room(string id, long x, long z = 0, MapRecordRef? parent = null) =>
    [
        Space(id) with { Kind = MapSpaceKind.Room, Parent = parent ?? new("outside", Near) },
        new MapPrismDomain(id + "-ring", 1, new(id, Far), parent ?? new("outside", Near), "", "storey", new(Frame, [new(x, z, x + 2, z + 1)], []), 0, 3),
    ];

    /// <summary>Two cells along the northern edge of a patch, with its heights.</summary>
    static MapBoundaryChain Chain(string id, MapPatchKey ground) => new(id, MapChainKind.SurfaceEdge, ground,
        [.. Edge(ground).Select(v => new MapChainVertex(v, null))]);
    static MapLatticeVertex[] Edge(MapPatchKey ground) => [.. new[] { 40, 42 }.Select(x => new MapLatticeVertex(ground.SurfaceId, MapLatticeAddress.Corner(ground.SlotX * 64 + x, 0)))];
    static MapWallStrip Strip(string id, string lower, string upper, MapPatchKey at) => new(id, new(lower, at), new(upper, at), MapStripFacing.TwoSided, 1);
    static MapVerticalLink Link(string id, string opening, MapPatchKey at) => new(id, new("outside", Near), new("outside", Near), [new(opening, at)], [], []);
}
