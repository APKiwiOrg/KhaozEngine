using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed record MapPreparedSpaceFixture(MapScopedSurfaces View, IReadOnlyList<MapExactXz> PortalPoints)
{
    internal MapExactXz[] Centres { get; init; } = [];

    internal static MapPreparedSpaceFixture Make(int index, string fault = "", MapQueryLimits? limits = null, bool posed = false, bool overRoomLimit = false)
    {
        var dice = new MapGroundRandom(0x6d656d626572UL, index);
        long x = dice.Below(129) - 64, z = dice.Below(129) - 64;
        int column = dice.Below(57) + 2, row = dice.Below(57) + 2;
        int drift = dice.Below(31) - 15;
        // The footprint over a patch border sits at the last column, with flat ground on both sides.
        bool wide = fault == "wide-border";
        if (wide) column = 61;
        bool legacy = index % 4 == 0, room = index % 3 == 0;
        bool opening = !legacy && index % 2 == 1 && fault != "portal-over-face-miss";
        bool faceMiss = fault == "portal-over-face-miss";
        var frame = legacy ? MapLatticeFrame.ImportedMetreCentimetre : new MapLatticeFrame(
            index % 5 == 0 ? new(3, 2) : new(1, 1), new(1, 100),
            index % 2 == 0 ? MapRowDirection.PositiveZ : MapRowDirection.NegativeZ, MapHeightDatum.WorldY0);
        var floorKey = new MapPatchKey("floor", x, z);
        var ceilingKey = new MapPatchKey("ceiling", x, z);
        var floor = Patch(floorKey, column, row, 30 + drift, legacy, false, fault == "indoor-inside" ? 1 : 2);
        if (fault is "coverage-half-room" or "coverage-parent-order")
            floor.Cells[0] = floor.Cells[0] with { Topology = MapCellTopology.ForceSwNe };
        if (wide) Array.Fill(floor.Heights, 30);
        if (fault == "floor-hole") floor.Presence = [62];
        if (fault is "equal-floor" or "borders") Array.Fill(floor.Heights, 100);
        var ceiling = fault == "pose-byte-grid" ? DenseIndoorPatch(ceilingKey)
            : Patch(ceilingKey, column, row, 320 + drift, false, opening && fault != "present-opening");
        if (faceMiss) Array.Fill(ceiling.Cells, default);
        if (wide) Array.Fill(ceiling.Heights, 320);
        var surfaces = new MapSurfaceSet();
        MapRecordRef FloorRef(string id) => new(id, floorKey);
        MapRecordRef CeilingRef(string id) => new(id, ceilingKey);
        var cave = FloorRef("a-cave");
        var outside = FloorRef("c-outside");
        var roomRef = FloorRef("d-room");
        var alias = FloorRef("b-alias");
        var fartherAlias = FloorRef("b-second");
        surfaces.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor,
            legacy ? MapPresencePolicy.LegacyTileWorld : MapPresencePolicy.Native, null,
            index % 3 == 1 && !legacy ? new MapIndoorSpan("span", cave, 3, 9, ["span-tag"]) : null, ""));
        surfaces.Refs.Add(new("ceiling", frame, MapSurfaceRole.Ceiling,
            faceMiss ? MapPresencePolicy.LegacyTileWorld : MapPresencePolicy.Native, null,
            fault == "pose-byte-grid" ? new MapIndoorSpan("inside-ceiling", cave, -4, 8, []) : null, ""));
        surfaces.Patches.Add(floorKey, floor);
        surfaces.Patches.Add(ceilingKey, ceiling);
        long lx = x * 64 + column, lz = z * 64 + row;
        MapLatticeVertex Vertex(int dx) => new("floor", MapLatticeAddress.Corner(lx + dx, lz));
        int slot = row * 64 + column;
        floor.Records.AddRange([
            new MapCavePortal("portal", cave, room && index % 2 == 0 ? roomRef : outside,
                [Vertex(0), Vertex(1), Vertex(2)], FloorRef("bottom"), FloorRef("top")),
            new MapSpaceDoc(cave.Id, legacy ? MapSpaceKind.Exterior : MapSpaceKind.Cave, null, null, ["cave-tag"], [], [], []),
            new MapSpaceDoc(outside.Id, MapSpaceKind.Exterior, null, null, ["outside-tag"], [], [], []),
            new MapSpaceDoc(alias.Id, MapSpaceKind.Cave, null, cave, [], [], [], []),
            new MapBoundaryChain("bottom", index % 2 == 0 ? MapChainKind.SurfaceEdge : MapChainKind.Authored,
                index % 2 == 0 ? floorKey : null,
                fault == "short-band" ? [new(Vertex(0), 25), new(Vertex(1), 38)] :
                [new(Vertex(0), index % 2 == 0 ? null : 25), new(Vertex(1), index % 2 == 0 ? null : 38),
                 new(Vertex(2), index % 2 == 0 ? null : 25)]),
            new MapBoundaryChain("top", MapChainKind.Authored, null, [new(Vertex(0), 210), new(Vertex(2), 220)]),
            new MapSpaceFootprint("footprint", fault == "missing-space" ? FloorRef("missing") : fault == "alias-chain" ? fartherAlias : legacy ? cave : alias, floorKey, [slot, slot + 1],
                new(legacy ? MapBoundKind.LegacyExteriorV1 : MapBoundKind.SupportFloor,
                    fault == "known-empty-lower" ? "other-floor" : "floor", null),
                legacy || fault == "coverage-half-room" ? new(MapBoundKind.OpenTop, null, null) :
                fault is "opening-wrong-kind" or "coverage-opening-wrong-kind" ? new(MapBoundKind.HorizontalOpening, "ceiling", cave) :
                fault is "opening-missing" or "coverage-opening-missing" ? new(MapBoundKind.HorizontalOpening, "ceiling", CeilingRef("missing")) :
                fault is "opening-unreferenced" or "coverage-opening-unreferenced" ? new(MapBoundKind.HorizontalOpening, "ceiling", null) :
                fault == "ceiling-named-opening" ? new(MapBoundKind.Ceiling, "ceiling", CeilingRef("opening")) :
                fault == "ceiling-unknown-surface" ? new(MapBoundKind.Ceiling, "unknown", CeilingRef("opening")) :
                fault.StartsWith("ceiling-other-", StringComparison.Ordinal) ? new(MapBoundKind.Ceiling, "other-ceiling", CeilingRef("opening")) :
                fault == "ceiling-unnamed-opening" ? new(MapBoundKind.Ceiling, null, CeilingRef("opening")) :
                opening ? new(MapBoundKind.HorizontalOpening, null, CeilingRef("opening")) : new(MapBoundKind.Ceiling, "ceiling", null)),
        ]);
        if (fault.StartsWith("coverage-opening-", StringComparison.Ordinal))
        {
            var footprint = (MapSpaceFootprint)floor.Records[^1];
            floor.Records[^1] = footprint with { Lower = footprint.Upper, Upper = new(MapBoundKind.OpenTop, null, null) };
        }
        if (fault == "ceiling-other-context-limit")
        {
            surfaces.Refs.Add(new("other-ceiling", frame with { CellUnitMetres = new(1, 64) }, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, ""));
            foreach (var (dx, dz) in new[] { (0, 0), (1, 0), (2, 0), (0, 1) })
            {
                var key = new MapPatchKey("other-ceiling", lx + dx, lz + dz);
                surfaces.Patches.Add(key, Patch(key, 32, 32, 110 + drift, false, false));
            }
        }
        else if (fault.StartsWith("ceiling-other-", StringComparison.Ordinal))
        {
            var otherKey = new MapPatchKey("other-ceiling", x, z);
            bool paint = fault == "ceiling-other-paint";
            surfaces.Refs.Add(new(otherKey.SurfaceId, frame, paint ? MapSurfaceRole.PaintOverride : MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, ""));
            var other = Patch(otherKey, column, row + (fault == "ceiling-other-empty" ? 2 : 0), 110 + drift, false, false);
            if (paint) other.Cells[5] = other.Cells[5] with { Flags = MapCellFlags.NoDraw };
            surfaces.Patches.Add(otherKey, other);
        }
        if (fault == "known-empty-lower")
        {
            surfaces.Refs.Add(new("other-floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            var key = new MapPatchKey("other-floor", x, z);
            surfaces.Patches.Add(key, Patch(key, column, row, 30 + drift, false, false));
        }
        if (fault is "crowded-then-bad" or "bad-then-crowded")
        {
            var crowdKey = new MapPatchKey("floor", x + 1, z);
            surfaces.Patches.Add(crowdKey, Crowded(crowdKey, fault == "bad-then-crowded" ? 0 : CrowdWidth * CrowdDepth - 1));
        }
        if (fault.StartsWith("face-limit", StringComparison.Ordinal))
        {
            var crowdKey = new MapPatchKey("floor", x + 1, z);
            int bad = fault.EndsWith("then-bad", StringComparison.Ordinal) ? CrowdWidth * CrowdDepth - 1 : -1;
            surfaces.Patches.Add(crowdKey, Crowded(crowdKey, bad, fault.Contains("plus-one", StringComparison.Ordinal) ? 65_537 : 65_536));
        }
        if (fault is "seam-tie" or "independent-tie")
        {
            var peerKey = new MapPatchKey("peer-floor", x, z);
            var peer = Patch(peerKey, column, row, 30 + drift, false, false);
            surfaces.Refs.Add(new("peer-floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            surfaces.Patches.Add(peerKey, peer);
            var prior = (MapSpaceFootprint)floor.Records.Single(r => r.Id == "footprint");
            peer.Records.Add(prior with { Id = "peer-footprint", Lattice = peerKey, Lower = new(MapBoundKind.SupportFloor, "peer-floor", null) });
            if (fault == "seam-tie")
            {
                MapLatticeVertex Peer(int dx) => new("peer-floor", Vertex(dx).Address);
                var first = new MapSurfaceEdgeRef(floorKey, Vertex(0), Vertex(2));
                var second = new MapSurfaceEdgeRef(peerKey, Peer(0), Peer(2));
                floor.Records.Add(new MapSurfaceSeam("floor-seam", first, second, [(Vertex(0), Peer(0)), (Vertex(2), Peer(2))]));
            }
        }
        if (fault is "vertical-portal" or "vertical-opening")
        {
            var upper = FloorRef("f-upper");
            floor.Records.Add(new MapSpaceDoc(upper.Id, MapSpaceKind.Cave, null, null, [], [], [], []));
            floor.Records.Add(new MapVerticalLink("link", upper, cave,
                fault == "vertical-opening" ? [CeilingRef("opening")] : [],
                fault == "vertical-portal" ? [FloorRef("portal")] : [], []));
        }
        if (fault == "reused-bands")
            floor.Records.Add(((MapCavePortal)floor.Records.Single(r => r.Id == "portal")) with { Id = "second-portal" });
        if (fault == "competing")
            floor.Records.Add(((MapSpaceFootprint)floor.Records.Single(r => r.Id == "footprint")) with { Id = "peer", Space = outside });
        if (fault == "alias-chain")
            floor.Records.Add(new MapSpaceDoc(fartherAlias.Id, MapSpaceKind.Cave, null, alias, [], [], [], []));
        if (wide)
        {
            var nextFloor = new MapPatchKey("floor", x + 1, z);
            var nextCeiling = new MapPatchKey("ceiling", x + 1, z);
            var beyond = Patch(nextFloor, 0, row, 30, false, false);
            var above = Patch(nextCeiling, 0, row, 320, false, false);
            Array.Fill(beyond.Heights, 30);
            Array.Fill(above.Heights, 320);
            surfaces.Patches.Add(nextFloor, beyond);
            surfaces.Patches.Add(nextCeiling, above);
            surfaces.Refs.Add(new("wide", frame with { CellUnitMetres = new(5, 1) }, MapSurfaceRole.SupportFloor,
                MapPresencePolicy.Native, null, null, ""));
            long wx = Floor(x * 64 + 63, 5), wz = Floor(lz, 5);
            var wideKey = new MapPatchKey("wide", Floor(wx, 64), Floor(wz, 64));
            int at = floor.Records.FindIndex(r => r.Id == "footprint");
            floor.Records[at] = (MapSpaceFootprint)floor.Records[at] with
            { Lattice = wideKey, SlotCells = [(int)((wz - 64 * wideKey.SlotZ) * 64 + wx - 64 * wideKey.SlotX)] };
        }
        if (fault.StartsWith("far-", StringComparison.Ordinal))
        {
            var far = new MapPatchKey("floor", x + 5, z);
            surfaces.Patches.Add(far, Patch(far, column, row, 30 + drift, false, false));
        }
        if (opening)
            ceiling.Records.Add(new MapHorizontalOpening("opening", ceilingKey, [slot + 1]));
        if (room)
        {
            floor.Records.Add(new MapSpaceDoc(roomRef.Id, MapSpaceKind.Room, cave, null, [], [], [], []));
            MapWaterRing Ring(params (int X, int Z)[] values) => new(values.Select(p =>
                MapLatticeAddress.Create(4 * lx + p.X, 4 * lz + p.Z, 4)).ToArray());
            MapWaterRing Strip(int minX, int minZ, int maxX, int maxZ) =>
                Ring((minX, minZ), (maxX, minZ), (maxX, maxZ), (minX, maxZ));
            MapWaterRing[] rings = fault switch
            {
                "pair-capacity" => [new(Enumerable.Repeat(MapLatticeAddress.Corner(lx, lz), 4097).ToArray())],
                "concave-room" or "pose-prism-later-record" => [Ring((0, 0), (4, 0), (4, 4), (2, 2), (0, 4))],
                "coverage-half-room" => [Ring((0, 0), (4, 0), (4, 4))],
                "room-hole" => [Strip(0, 0, 4, 1), Strip(0, 3, 4, 4), Strip(0, 1, 1, 3), Strip(3, 1, 4, 3)],
                "self-cross-room" or "coverage-invalid-payload" => [Ring((0, 0), (4, 4), (4, 0), (0, 4))],
                _ => [],
            };
            MapWaterRect[] rects = fault is "concave-room" or "pose-prism-later-record" or "room-hole" or "self-cross-room" or "coverage-half-room" or "coverage-invalid-payload"
                ? [] : [new(lx, lz, lx + (fault == "coverage-outside" ? 3 : 1), lz + 1)];
            var domainFrame = frame;
            if (fault is "pose-prism-edge-order" or "pose-prism-world-order" or "pose-prism-local-order")
            {
                domainFrame = new(new(1, 1), new(1, 1), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
                if (fault == "pose-prism-edge-order")
                {
                    rects = [];
                    rings = [new(new (int X, int Z)[] { (0, 0), (1, 0), (3, 1), (8, 4), (0, 4) }
                        .Select(point => MapLatticeAddress.Corner(point.X, point.Z)).ToArray())];
                }
                else rects = fault == "pose-prism-local-order" ? [new(6, 6, 10, 10), new(0, 0, 0, 1)]
                    : [new(0, 0, 1, 1), new(6, 6, 10, 10)];
            }
            var domain = new MapWaterDomainDoc(domainFrame, rects, rings);
            bool shortRoom = fault is "prism-height-local" or "pose-prism-height";
            bool belowParent = fault == "coverage-separation";
            var back = FloorRef("g-alias");
            floor.Records.Add(new MapPrismDomain("room-prism", 1, roomRef,
                fault == "wrong-parent" ? outside : fault == "prism-cycle" ? back : cave,
                fault == "null-instance" ? null! : "", fault == "missing-storey" ? "missing" : "storey", domain,
                belowParent ? -2.0f : shortRoom ? 0 : fault == "prism-precision" ? 1e-25f : 1,
                belowParent ? -1.0f : fault == "coverage-invalid-payload" ? 1 : shortRoom ? MathF.ScaleB(1, -22) : fault == "pose-prism-edge-order" ? 8 : 2));
            if (overRoomLimit)
            {
                var template = (MapPrismDomain)floor.Records[^1];
                for (int i = 0; i < MapMembershipWorkLimit.Rooms; i++)
                {
                    var extra = FloorRef($"limited-room-{i}");
                    floor.Records.Add(new MapSpaceDoc(extra.Id, MapSpaceKind.Room, cave, null, [], [], [], []));
                    floor.Records.Add(template with { Id = $"limited-prism-{i}", Space = extra });
                }
            }
            if (fault == "prism-cycle")
            {
                // The parent space is an alias of the room itself, so only the prisms go round.
                floor.Records.Add(new MapSpaceDoc(back.Id, MapSpaceKind.Room, null, roomRef, [], [], [], []));
                Parent(roomRef.Id, back);
            }
            if (fault == "alias-twins")
            {
                var second = FloorRef("g-room");
                floor.Records.Add(new MapSpaceDoc(second.Id, MapSpaceKind.Room, cave, roomRef, [], [], [], []));
                floor.Records.Add(new MapPrismDomain("b-prism", 1, second, cave, "", "storey",
                    new(frame, [], [Strip(4, 1, 7, 3)]), 1.25f, 1.75f));
            }
            if (fault == "coverage-parent-order")
            {
                var peer = CeilingRef("e-room");
                ceiling.Records.Add(new MapSpaceDoc(peer.Id, MapSpaceKind.Room, cave, roomRef, [], [], [], []));
                ceiling.Records.Add(new MapPrismDomain("z-prism", 1, peer, cave, "", "storey",
                    new(frame, [], [Strip(2, 0, 4, 1)]), 1.25f, 1.75f));
                var inner = FloorRef("h-room");
                floor.Records.Add(new MapSpaceDoc(inner.Id, MapSpaceKind.Room, roomRef, null, [], [], [], []));
                floor.Records.Add(new MapPrismDomain("a-inner-prism", 1, inner, roomRef, "", "storey",
                    new(frame, [], [Strip(1, 1, 3, 3)]), 1.25f, 1.75f));
            }
            if (fault == "twin-rooms")
            {
                // The prism ids run against the space ids: the first prism belongs to the later room.
                foreach (var (space, prism, top) in new[] { ("e-room", "z-prism", 1.75f), ("f-room", "a-prism", 1.6f) })
                {
                    var twin = FloorRef(space);
                    floor.Records.Add(new MapSpaceDoc(twin.Id, MapSpaceKind.Room, cave, null, [], [], [], []));
                    floor.Records.Add(new MapPrismDomain(prism, 1, twin, cave, "", "storey",
                        new(frame, [], [Strip(4, 1, 7, 3)]), 1.25f, top));
                }
            }
            if (fault is "nested-room" or "deep-rooms")
            {
                var inner = FloorRef("e-room");
                floor.Records.Add(new MapSpaceDoc(inner.Id, MapSpaceKind.Room, roomRef, null, ["inner"], [], [], []));
                floor.Records.Add(new MapPrismDomain("inner-prism", 1, inner, roomRef, "", "storey",
                    new(frame, [], [Strip(1, 1, 3, 3)]), 1.25f, 1.75f));
            }
        }
        if (fault == "pose-prism-later-record")
            floor.Records.Add(new MapHorizontalOpening("z-opening", floorKey, [slot]));
        void Parent(string id, MapRecordRef parent)
        {
            int at = floor.Records.FindIndex(r => r.Id == id);
            floor.Records[at] = (MapSpaceDoc)floor.Records[at] with { Parent = parent };
        }
        if (fault == "parent-cycle")
        {
            Parent(cave.Id, outside);
            Parent(outside.Id, cave);
        }
        if (fault == "broken-parent")
        {
            var self = FloorRef("b-self");
            floor.Records.Add(new MapSpaceDoc(self.Id, MapSpaceKind.Cave, FloorRef("missing"), self, [], [], [], []));
            Parent(cave.Id, self);
        }
        if (fault == "child-halls")
            // Each span names its space on the wrong patch, the lower surface id the farther ancestor.
            foreach (var (id, parent) in new[] { ("hall-a", cave.Id), ("hall-b", "e-child") })
                surfaces.Refs.Add(new(id, frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null,
                    new MapIndoorSpan(id + "-span", CeilingRef(parent), 0, 1, []), ""));
        if (fault is "child-cave" or "child-halls")
        {
            var child = FloorRef("e-child");
            floor.Records.Add(new MapSpaceDoc(child.Id, MapSpaceKind.Cave, cave, null, [], [], [], []));
            floor.Records.Add(((MapSpaceFootprint)floor.Records.Single(r => r.Id == "footprint")) with { Id = "child-footprint", Space = child });
        }
        void Chain(string id, Func<MapBoundaryChain, MapBoundaryChain> change)
        {
            int at = floor.Records.FindIndex(r => r.Id == id);
            floor.Records[at] = change((MapBoundaryChain)floor.Records[at]);
        }
        MapChainVertex[] Heights(MapBoundaryChain chain, params int?[] units) =>
            chain.Vertices.Select((v, i) => v with { HeightUnits = units[i] }).ToArray();
        if (fault == "chain-mid")
        {
            var middle = new MapLatticeVertex("floor", MapLatticeAddress.Create(2 * lx + 1, 2 * lz, 2));
            Chain("bottom", c => c with { Vertices = [c.Vertices[0], new(middle, null), c.Vertices[1], c.Vertices[2]] });
        }
        if (fault == "chain-height")
            Chain("bottom", c => c with { Vertices = Heights(c, null, 38, null) });
        if (fault == "chain-top-height")
            Chain("top", c => c with { Vertices = Heights(c, null, 220) });
        if (fault == "chain-edge-unsourced")
            Chain("bottom", c => c with { SourcePatch = null, Vertices = Heights(c, 25, 38, 25) });
        if (fault == "chain-vertical")
            Chain("bottom", c => c with { Vertices = [c.Vertices[0], c.Vertices[0] with { HeightUnits = 38 }, c.Vertices[2]] });
        if (fault is "chain-twice" or "chain-twice-mid")
        {
            var middle = new MapLatticeVertex("floor", MapLatticeAddress.Create(2 * lx + 1, 2 * lz, 2));
            Chain("bottom", c => c with { Vertices = fault == "chain-twice"
                ? [c.Vertices[0], c.Vertices[0], c.Vertices[1], c.Vertices[2]]
                : [c.Vertices[0], c.Vertices[0], new(middle, null), c.Vertices[1], c.Vertices[2]] });
        }
        if (fault == "chain-other-surface")
            Chain("bottom", c => c with { Vertices =
                [c.Vertices[0], new(new("ceiling", c.Vertices[1].Vertex.Address), null), c.Vertices[2]] });
        if (fault == "top-short")
            Chain("top", c => c with { Vertices = [c.Vertices[0], new(Vertex(1), 215)] });
        if (fault == "top-sourced")
            Chain("top", c => c with { SourcePatch = ceilingKey });
        if (fault == "chain-authored-sourced")
            Chain("bottom", c => c with { Kind = MapChainKind.Authored });
        if (index % 2 == 0)
            floor.Records.Reverse();
        bool effective = fault is "parent-cycle" or "broken-parent" or "child-cave" or "child-halls";
        var poses = new Dictionary<string, MapEffectiveTransform>();
        if (posed || fault.StartsWith("pose-", StringComparison.Ordinal))
        {
            var pivot = frame.WorldXz(MapLatticeAddress.Corner(lx, lz));
            MapEffectiveTransform About(MapEffectiveTransform pose)
            {
                var (sine, cosine) = MapYawMath.SinCos(pose.YawRadians);
                double px = pivot.X.ToDouble(), pz = pivot.Z.ToDouble(), sx = px * pose.Scale, sz = pz * pose.Scale;
                return pose with { X = px - (cosine * sx + sine * sz), Z = pz - (-sine * sx + cosine * sz) };
            }
            if (fault == "pose-legacy") poses.Add("Surface:floor", About(new(0, .5, 0, Math.PI / 2, 1.25)));
            else if (fault is "pose-cell-limit" or "pose-cell-below")
                poses.Add("Surface:ceiling", About(new(0, 3, 0, 0, (fault == "pose-cell-limit" ? 4.0 : 3.5) / MapResourceTransform.Quantum)));
            else if (fault == "pose-ceiling-range")
                poses.Add("Surface:ceiling", new(0, 1_001_000, 0, 0, 1));
            else if (fault != "pose-room" && !fault.StartsWith("pose-prism-", StringComparison.Ordinal))
            {
                var floorPose = About(new(0, 0, 0, .125, 1.125));
                poses.Add("Surface:floor", floorPose);
                poses.Add("Surface:ceiling", fault == "pose-mixed" ? About(new(0, .25, 0, -.25, .875)) : floorPose);
            }
            if (posed || fault is "pose-room" or "pose-record-namespace")
                poses.Add("Record:room-prism", About(new(0, .25, 0, -.2, .75)));
            if (fault.StartsWith("pose-prism-", StringComparison.Ordinal))
                poses.Add("Record:room-prism", fault == "pose-prism-height" ? new(0, 0, 0, 0, 1)
                    : fault == "pose-prism-later-record" ? new(.25, 0, .5, 0, 1)
                    : fault == "pose-prism-frozen" ? new(1_001_000, 0, 0, 0, 1)
                    : new(1_000_000 - Math.ScaleB(1, -20), 0, 0, 0, Math.ScaleB(1, -22)));
        }
        var view = room || effective || limits is not null || poses.Count != 0
            ? MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(surfaces, poses,
                new string('0', 64), [new MapStoreyDoc(fault == "storey-version" ? 2 : 1, "storey", "Storey", fault == "storey-owner" ? "other" : null)]), limits)
            : MapScopedSurfaces.CompleteView(surfaces);
        var points = new MapExactXz[5];
        long shift = wide ? 4 : 0;
        for (int i = 0; i < points.Length; ++i)
            points[i] = frame.WorldXz(MapLatticeAddress.Create(2 * lx + shift + i, 2 * lz, 2));
        MapExactXz[] centres =
        [
            frame.WorldXz(MapLatticeAddress.Create(2 * lx + shift + 1, 2 * lz + 1, 2)),
            frame.WorldXz(MapLatticeAddress.Create(2 * lx + shift + 3, 2 * lz + 1, 2)),
        ];
        if (poses.TryGetValue("Surface:floor", out var pose))
        {
            var kernel = new MapResourceTransform(pose);
            for (int i = 0; i < points.Length; i++) points[i] = kernel.Xz(points[i]);
            for (int i = 0; i < centres.Length; i++) centres[i] = kernel.Xz(centres[i]);
        }
        return new(view, points) { Centres = centres };
    }

    private static long Floor(long value, long size) => value / size - (value % size < 0 ? 1 : 0);

    private static MapSurfacePatch DenseIndoorPatch(MapPatchKey key)
    {
        const int side = 64;
        var cell = new MapSurfaceCell(1, 0, default, 0, MapCellFlags.Indoor, default);
        return new MapSurfacePatch
        {
            Key = key, Width = side, Depth = side,
            Heights = Enumerable.Repeat(320, (side + 1) * (side + 1)).ToArray(),
            Cells = Enumerable.Repeat(cell, side * side).ToArray(),
            Presence = Enumerable.Repeat(ulong.MaxValue, side * side / 64).ToArray(),
        };
    }

    private const int CrowdWidth = 40, CrowdDepth = 16;

    // Lone cells with every edge split in 64 pass the face limit of one patch. One cell is refused on a native surface.
    private static MapSurfacePatch Crowded(MapPatchKey key, int bad, int faces = 0)
    {
        var cells = new MapSurfaceCell[CrowdWidth * CrowdDepth];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new(1, 0, default, 0, i == bad ? MapCellFlags.NoDraw : default, default);
        var patch = new MapSurfacePatch
        {
            Key = key, CellMinX = 0, CellMinZ = 0, Width = CrowdWidth, Depth = CrowdDepth,
            Heights = new int[(CrowdWidth + 1) * (CrowdDepth + 1)], Cells = cells,
            Presence = new ulong[cells.Length / 64],
        };
        int present = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if ((i % CrowdWidth + i / CrowdWidth) % 2 != 0) continue;
            int ordinal = present++;
            if (faces != 0 && ordinal > 254) break;
            patch.Presence[i / 64] |= 1UL << (i % 64);
            // 254 cells contribute 258 faces each, and a single split on the last cell adds five faces.
            if (faces != 0 && ordinal == 254)
            {
                patch.EdgeSubdivisions.Add(new(i % CrowdWidth, i / CrowdWidth, MapCellEdge.South, 2));
                break;
            }
            foreach (var edge in Enum.GetValues<MapCellEdge>())
                patch.EdgeSubdivisions.Add(new(i % CrowdWidth, i / CrowdWidth, edge,
                    faces == 65_536 && ordinal == 0 && edge == MapCellEdge.South ? 63 : 64));
        }
        return patch;
    }

    private static MapSurfacePatch Patch(MapPatchKey key, int column, int row, int height, bool legacy, bool opening, int indoor = 2)
    {
        var heights = new int[12];
        for (int i = 0; i < heights.Length; i++) heights[i] = height + (i * 7 % 17);
        var cells = new MapSurfaceCell[6];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new((ushort)(legacy && i == 1 ? 0 : 1), 0, default, 0,
                i == indoor && key.SurfaceId == "floor" ? MapCellFlags.Indoor : default, default);
        return new MapSurfacePatch {
            Key = key, CellMinX = column, CellMinZ = row, Width = 3, Depth = 2, Heights = heights,
            Cells = cells, Presence = [opening ? 61UL : 63UL],
        };
    }
}
