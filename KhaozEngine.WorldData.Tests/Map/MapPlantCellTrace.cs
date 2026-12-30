using System;
using System.Collections.Generic;
using System.Globalization;
using KhaozEngine.MapDoc.Foliage;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPlantCellTrace
{
    internal const string Header = "theme\tconstant\troom\tother-lattice\tfootprint\tfaces\theight\tscope\texact-result";

    internal static bool Enabled => Environment.GetEnvironmentVariable("KE_MAP_PLANTS_NO_CELLS") != "1";

    internal static bool EveryClearance => Environment.GetEnvironmentVariable("KE_MAP_PLANTS_EXACT_CLEARANCE") == "1";

    internal static string Row(string theme, MapFoliageEvaluationWork work)
    {
        var fields = new List<string> { theme };
        for (var kind = MapFoliageCellCheck.Constant; kind <= MapFoliageCellCheck.ExactResult; kind++)
            fields.Add(work.CellChecks.GetValueOrDefault(kind).ToString(CultureInfo.InvariantCulture));
        return string.Join('\t', fields);
    }
}
