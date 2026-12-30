#include "tiles_file_fixture.hpp"

#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/prefab_write.hpp"

#include <algorithm>
#include <array>
#include <filesystem>
#include <ostream>
#include <string>

namespace {

using namespace khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct file_path {
    explicit file_path(const std::filesystem::path& path) {
        const auto text = path.u16string();
        units.assign(text.begin(), text.end());
        wire = {static_cast<uint32_t>(sizeof(wire)),
                khaoz_native_abi_version(),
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

TEST_CASE("A catalog file token returns the original row tags without duplicating its source" *
          doctest::test_suite("tiles_detached_file")) {
    file_fixture fixture;
    file_token_owner owner;
    const auto path = fixture.folder.path / "materials.json";
    const file_path input(path);
    files::test::put_file(path, R"({"materials":[{"id":2,"name":"grass","color":"#003300"}]})");

    REQUIRE(khaoz_tiles_open_catalog(&input.wire, &owner.token, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    catalog_block catalog;
    REQUIRE(decode_catalog_rows(file_data(owner.token, KHAOZ_TILES_FILE_CATALOG_ROWS), catalog));
    const auto& rows = catalog.rows().materials;
    REQUIRE(rows.size() == 1);
    CHECK(rows.front().id == std::uint16_t{2});
    CHECK(rows.front().is_file);
    CHECK(file_text(rows.front().source_name) == "");
}

TEST_CASE("Detached files refuse one byte beyond their own extent without a token" *
          doctest::test_suite("tiles_detached_file")) {
    file_fixture fixture;
    file_token_owner owner;
    const auto path = fixture.folder.path / "input.json";
    const file_path input(path);
    auto open = khaoz_tiles_open_prefab;
    int64_t limit = int64_t{128} * 1024 * 1024;
    SUBCASE("Prefab") {}
    SUBCASE("Catalog") {
        open = khaoz_tiles_open_catalog;
        limit = int64_t{64} * 1024 * 1024;
    }
    files::test::put_file(path, "{}");
    std::filesystem::resize_file(path, static_cast<uintmax_t>(limit) + 1);

    REQUIRE(open(&input.wire, &owner.token, &fixture.refusal) == KHAOZ_OK);
    CHECK(owner.token == 0);
    check_file_bound(fixture.refusal, "bytes", limit);
    CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_SOURCE) == path.string());
}

TEST_CASE("Prefab files admit exactly 256 planes and refuse the next plane" *
          doctest::test_suite("tiles_detached_file")) {
    file_fixture fixture;
    file_token_owner owner;
    const auto path = fixture.folder.path / "prefab.json";
    const file_path input(path);
    constexpr int limit = 256;
    int count = limit;
    SUBCASE("At the limit") {}
    SUBCASE("One plane beyond the limit") { ++count; }
    std::string text = R"({"width":1,"height":1,"planeCount":)" + std::to_string(count) + R"(,"planes":[null)";
    for (int plane = 1; plane < count; ++plane)
        text += ",null";
    files::test::put_file(path, text + "]}");

    REQUIRE(khaoz_tiles_open_prefab(&input.wire, &owner.token, &fixture.refusal) == KHAOZ_OK);
    if (count == limit) {
        REQUIRE(owner.token != 0);
        CHECK(fixture.refusal.present == 0);
    } else {
        CHECK(owner.token == 0);
        check_file_bound(fixture.refusal, "planeCount", limit);
        CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_SOURCE) == path.string());
    }
}

TEST_CASE("Resolving a content path reports the size without writing into a short buffer" *
          doctest::test_suite("tiles_detached_file")) {
    file_fixture fixture;
    const auto world_path = fixture.folder.path / "world";
    REQUIRE(std::filesystem::create_directory(world_path));
    const auto catalog_path = fixture.folder.path / "catalog.json";
    files::test::put_file(catalog_path, "{}");
    const file_path world(world_path);
    const std::u16string name = u"../catalog.json";
    const std::vector<uint16_t> units(name.begin(), name.end());
    const khaoz_tiles_text_view reference{units.data(), static_cast<uint32_t>(units.size()), 1, {}};
    uint32_t required = 0;
    std::array<uint16_t, 1> short_path{777};
    REQUIRE(khaoz_tiles_resolve_content_path(&fixture.path, &world.wire, &reference, short_path.data(),
                                             static_cast<uint32_t>(short_path.size()), &required,
                                             &fixture.refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(fixture.refusal.present == 0);
    CHECK(short_path.front() == 777);
    std::vector<uint16_t> path(required);
    REQUIRE(khaoz_tiles_resolve_content_path(&fixture.path, &world.wire, &reference, path.data(),
                                             static_cast<uint32_t>(path.size()), &required,
                                             &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    CHECK(std::filesystem::equivalent(std::filesystem::path(std::u16string(path.begin(), path.end())), catalog_path));
}

} // namespace
