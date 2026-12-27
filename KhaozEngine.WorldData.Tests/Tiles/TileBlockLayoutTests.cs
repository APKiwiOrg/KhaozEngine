using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileLayoutTests;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileBlockLayoutTests
{
    [NativeFact]
    public void RecordsOfABlockMatchC11Layout()
    {
        CheckVocabulary<khaoz_tiles_block_kind>(4, "3c12f6bf6bf1e8cf0abbe95b5b411403196ceabdb0c3bc1b5859f0c0e31055be");
        Assert.Equal(uint.MaxValue, KHAOZ_TILES_NO_TEXT);
        CheckLayout<khaoz_tiles_text_place>(8, 4,
            (nameof(khaoz_tiles_text_place.offset), 0),
            (nameof(khaoz_tiles_text_place.length), 4));
        CheckLayout<khaoz_tiles_object_slot>(40, 8,
            (nameof(khaoz_tiles_object_slot.id), 0),
            (nameof(khaoz_tiles_object_slot.x), 8),
            (nameof(khaoz_tiles_object_slot.z), 12),
            (nameof(khaoz_tiles_object_slot.plane), 16),
            (nameof(khaoz_tiles_object_slot.rotation), 20),
            (nameof(khaoz_tiles_object_slot.archetype), 24),
            (nameof(khaoz_tiles_object_slot.tags), 32));
        CheckLayout<khaoz_tiles_marker_slot>(28, 4,
            (nameof(khaoz_tiles_marker_slot.x), 0),
            (nameof(khaoz_tiles_marker_slot.z), 4),
            (nameof(khaoz_tiles_marker_slot.plane), 8),
            (nameof(khaoz_tiles_marker_slot.name), 12),
            (nameof(khaoz_tiles_marker_slot.tags), 20));
    }
}
