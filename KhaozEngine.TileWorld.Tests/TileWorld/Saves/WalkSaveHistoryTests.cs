using System.IO;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

public sealed class WalkSaveHistoryTests
{
    [Fact]
    [Trait("Issue", "2300")]
    public void Walk_oracle_checks_floor_and_object_replay_and_the_listed_first_difference()
    {
        using var temp = new TempDir();
        string table = temp.Sub("divergences.tsv");
        File.WriteAllText(table, "walks/03/017\tundo\tUndo puts the following floor back.\n");
        var witness = new WalkSaveHistory(table);
        var doc = TileWorldTestData.FlatWorld(2);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        witness.Start("walks/03", editor);
        var place = new PlaceObjectCommand(catalogs, "tree", 8, 8, 0, 0);
        var height = new SetCornerHeightsCommand(new(8, 8, 1, 1), 1, [700]);

        editor.Execute(place);
        Record("015", WalkEditKind.Execute, true);
        editor.Execute(height);
        Record("016", WalkEditKind.Execute, true);
        Record("017", WalkEditKind.Undo, editor.Undo());
        Record("018", WalkEditKind.Undo, editor.Undo());
        Record("019", WalkEditKind.Redo, editor.Redo());
        Record("020", WalkEditKind.Redo, editor.Redo());

        witness.VerifyFirstDifferences([new("walks/03/017", "fixed floor", "following floor", null)]);

        void Record(string step, WalkEditKind kind, bool applied) =>
            witness.Observe(new("walks/03", $"walks/03/{step}", kind, null, editor, applied, null));
    }
}
