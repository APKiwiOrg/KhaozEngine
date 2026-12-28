using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldWriteClockTests
{
    private sealed record CommandCase(ITileCommand Command, Change Apply, Change Undo, Change Redo);
    private static TileRect Cell => new(1, 1, 1, 1);

    private static CommandCase Repeating(ITileCommand command, Change change) => new(command, change, change, change);

    private static readonly Dictionary<string, Func<ClockWorld, CommandCase>> Commands = new()
    {
        [nameof(SetCornerHeightsCommand)] = _ => Repeating(new SetCornerHeightsCommand(Cell, 0, [17]), Edit()),
        [nameof(SetTilesCommand)] = _ => Repeating(new SetTilesCommand(Cell, 0, 2, null, null, null, null), Edit()),
        [nameof(SnapshotRectCommand)] = _ => Repeating(new SnapshotRectCommand("height", Cell, [1],
            doc => doc.SetCornerHeightCm(1, 1, 1, 77)), Edit()),
        [nameof(CompositeCommand)] = w => Repeating(new CompositeCommand("two parts",
            [new SetFoliageLayerCommand(w.Doc, Grass("other")), new SetClearanceCommand(w.Doc, new("mesh"))]), Part(Foliage | Clearance)),
        [nameof(CreateRegionCommand)] = _ => new(new CreateRegionCommand(New), Join(New), Drop(New), Join(New)),
        [nameof(DeleteRegionCommand)] = _ => new(new DeleteRegionCommand(Home), Drop(Home), Join(Home), Drop(Home)),
        [nameof(SetMarkerCommand)] = w => Repeating(new SetMarkerCommand(w.Marker.Name, East.OriginX + 1, 1, 0), Cross()),
        [nameof(RemoveMarkerCommand)] = w => Repeating(new RemoveMarkerCommand(w.Marker.Name), Edit()),
        [nameof(PlaceObjectCommand)] = _ => new(new PlaceObjectCommand(TileWorldCatalogs.Greybox(), "tree", 2, 2, 0, 0), Edit(Header), Edit(), Edit()),
        [nameof(MoveObjectCommand)] = w => Repeating(new MoveObjectCommand(TileWorldCatalogs.Greybox(), w.Item.Id, East.OriginX + 1, 1, 0), Cross()),
        [nameof(RotateObjectCommand)] = w => Repeating(new RotateObjectCommand(TileWorldCatalogs.Greybox(), w.Item.Id, 1), Edit()),
        [nameof(RemoveObjectCommand)] = w => Repeating(new RemoveObjectCommand(TileWorldCatalogs.Greybox(), w.Item.Id), Edit()),
        [nameof(SetObjectTagsCommand)] = w => Repeating(new SetObjectTagsCommand(w.Item.Id, ["new"]), Edit()),
        [nameof(SetFoliageLayerCommand)] = w => Repeating(new SetFoliageLayerCommand(w.Doc, Grass("other")), Part(Foliage)),
        [nameof(RemoveFoliageLayerCommand)] = w => Repeating(new RemoveFoliageLayerCommand(w.Doc, "existing"), Part(Foliage)),
        [nameof(SetClearanceCommand)] = w => Repeating(new SetClearanceCommand(w.Doc, new("mesh")), Part(Clearance)),
    };

    private static void RunHistory(ClockWorld world, CommandCase test)
    {
        var history = new TileEditHistory();
        world.Check(true, () => history.Execute(world.Doc, test.Command), test.Apply);
        world.Check(true, () => Assert.True(history.Undo(world.Doc)), test.Undo);
        world.Check(true, () => Assert.True(history.Redo(world.Doc)), test.Redo);
    }
}
