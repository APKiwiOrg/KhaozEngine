#include "tiles_file_fixture.hpp"

#include "worlddata/tiles/prefab_write.hpp"

#include <algorithm>
#include <array>
#include <filesystem>
#include <ostream>

namespace {

using namespace khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct file_path {
    explicit file_path(const std::filesystem::path& path) {
        const auto text = path.u16string();
        units.assign(text.begin(), text.end());
        wire = {static_cast<uint32_t>(sizeof(wire)),
                KHAOZ_NATIVE_ABI_VERSION,
                {units.data(), static_cast<uint32_t>(units.size()), 1, {}}};
    }

    std::vector<uint16_t> units;
    khaoz_tiles_file_path wire{};
};

TEST_CASE("Prefab file rows survive replacing the file and belong to the prefab token" *
          doctest::test_suite("tiles_detached_file")) {
    file_fixture fixture;
    file_token_owner owner;
    const auto path = fixture.folder.path / "prefab.json";
    const file_path input(path);
    files::test::put_file(path, R"({"width":1,"height":1,"planeCount":1,"planes":[{"underlay":"//8="}]})");

    REQUIRE(khaoz_tiles_open_prefab(&input.wire, &owner.token, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    REQUIRE(std::filesystem::remove(path));

    uint32_t required = 1;
    CHECK(khaoz_tiles_file_data(owner.token, KHAOZ_TILES_FILE_MANIFEST_ROWS, nullptr, 0, &required) ==
          KHAOZ_ERROR_WRONG_KIND);
    CHECK(required == 0);
    const auto bytes = file_data(owner.token, KHAOZ_TILES_FILE_PREFAB_ROWS);
    prefab loaded;
    REQUIRE(decode_prefab_rows(bytes, loaded));
    const auto planes = loaded.planes.value_or(std::vector<std::optional<prefab_plane>>{});
    REQUIRE(planes.size() == 1);
    const auto layer_bytes = planes.front().value_or(prefab_plane{}).layers[1].value_or(std::span<const std::byte>{});
    const std::array expected{std::byte{0xffU}, std::byte{0xffU}};
    CHECK(std::ranges::equal(layer_bytes, expected));
}

} // namespace
