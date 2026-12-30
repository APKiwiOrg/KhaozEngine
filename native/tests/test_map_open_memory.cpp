#include "failing_allocations.hpp"
#include "khaoz/khaoz_map.h"
#include "map_open_folder.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <memory>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

std::string manifest_of(char tile, char page) {
    return R"({"formatVersion":9,"id":"m","terrain":{},"tiles":[{"x":0,"z":0,"hash":")" + std::string(64, 'a') +
           R"("},{"x":1,"z":0,"hash":")" + std::string(64, tile) +
           R"("}],"surfaces":[{"id":"flood-floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)"
           R"("heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},)"
           R"("role":"SupportFloor","presencePolicy":"Native",)"
           R"("semanticSha256":"abda048b57026143c8189a911b67acb1fbecba7142ebb7b789b8fd0dad32ee2d"}],"surfaceStorage":[{"surfaceId":"flood-floor",)"
           R"("covers":{"minX":0,"minZ":0,"maxXExclusive":64,"maxZExclusive":64},"sha256":")" +
           std::string(64, page) + R"("}]})";
}

template <typename Result> bool ran_out(const Result& result) {
    const auto* refused = std::get_if<refusal>(&result);
    if (refused == nullptr)
        return false;
    return refused->reason == refusal_reason::out_of_memory;
}

// Every allocation of the reading itself fails in the tests of map_root_allocations.
std::size_t reading_allocations(std::string_view bytes, root_form form) {
    const auto before = khaoz::test::scalar_allocations();
    root_options options;
    options.form = form;
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read_map_root(bytes, options)));
    return khaoz::test::scalar_allocations() - before;
}

} // namespace

TEST_SUITE_BEGIN("map_open_allocations");

TEST_CASE("an opened map reports every failed allocation") {
    scratch_folder folder;
    const auto manifest = manifest_of('b', 'c');
    write_bytes(folder.path / "map.json", manifest);
    const auto place = text_of(folder.path);
    khaoz::test::fail_each_allocation([] {}, [&] { return ran_out(open_map::from_folder(place)); },
                                      reading_allocations(manifest, root_form::manifest));
    const auto document = bytes_of("fixtures/map/maps/stacked/whole.json");
    khaoz::test::fail_each_allocation([] {}, [&] { return ran_out(open_map::from_memory(document)); },
                                      reading_allocations(document, root_form::document));
}

TEST_CASE("a reload that runs out of memory leaves the old generation whole and nothing behind") {
    scratch_folder folder;
    write_bytes(folder.path / "map.json", manifest_of('b', 'c'));
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    const auto first = map->lease();
    const auto changed = manifest_of('d', 'e');
    std::string spaces;
    khaoz::test::fail_each_allocation(
        [&] {
            // Whatever the failed reload had begun must not reach the next one.
            write_bytes(folder.path / "map.json", manifest_of('b', 'c') + spaces.append(1, ' '));
            REQUIRE(std::holds_alternative<map_lease>(map->reload()));
            const auto now = map->lease();
            REQUIRE(now.tile({1, 0}) == first.tile({1, 0}));
            REQUIRE(now.directory(0) == first.directory(0));
            write_bytes(folder.path / "map.json", changed);
        },
        [&] {
            const auto last = map->lease().generation();
            const bool failed = ran_out(map->reload());
            return failed && map->lease().generation() == last;
        },
        reading_allocations(changed, root_form::manifest));
    const auto next = map->lease();
    khaoz::test::fail_each_allocation([] {}, [&] { return ran_out(map->changed(next)); });
    CHECK(next.generation() > first.generation());
    CHECK(next.tile({0, 0}) == first.tile({0, 0}));
    CHECK(next.tile({1, 0}) != first.tile({1, 0}));
    CHECK(next.directory(0) != first.directory(0));
}

TEST_CASE("the boundary reports every failed allocation and hands out nothing") {
    struct answer {
        khaoz_status status;
        khaoz_map_token token;
        khaoz_map_refusal refusal;
    };
    const auto open = [](std::string_view bytes) {
        const void* data = bytes.data();
        const khaoz_map_open_desc desc{sizeof(khaoz_map_open_desc),
                                       khaoz_native_abi_version(),
                                       {static_cast<const std::uint8_t*>(data), bytes.size()},
                                       KHAOZ_MAP_SOURCE_BYTES,
                                       0};
        answer result{};
        result.status = khaoz_map_open(&desc, &result.token, &result.refusal);
        return result;
    };
    const auto ran_out = [](const answer& result) {
        return result.status == KHAOZ_ERROR_OUT_OF_MEMORY && result.token == 0 && result.refusal.present == 0;
    };
    const auto document = bytes_of("fixtures/map/maps/stacked/whole.json");
    answer opened{};
    khaoz::test::fail_each_allocation([&] { CHECK(khaoz_map_close(opened.token) != KHAOZ_ERROR_WRONG_KIND); },
                                      [&] {
                                          opened = open(document);
                                          return ran_out(opened);
                                      },
                                      reading_allocations(document, root_form::document));
    REQUIRE(opened.token != 0);
    answer refused{};
    khaoz::test::fail_each_allocation([&] { CHECK(khaoz_map_release_refusal(refused.refusal.detail) != KHAOZ_OK); },
                                      [&] {
                                          refused = open("{");
                                          return ran_out(refused);
                                      });
    REQUIRE(refused.refusal.present == 1);
    std::uint32_t required = 0;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto status =
                                              khaoz_map_read_refusal(refused.refusal.detail, 0, nullptr, 0, &required);
                                          return status == KHAOZ_ERROR_OUT_OF_MEMORY && required == 0;
                                      });
    CHECK(khaoz_map_release_refusal(refused.refusal.detail) == KHAOZ_OK);
    answer leased{};
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          khaoz_map_lease_info info{};
                                          leased.status = khaoz_map_lease_current(opened.token, &info);
                                          leased.token = info.lease;
                                          return leased.status == KHAOZ_ERROR_OUT_OF_MEMORY && info.lease == 0 &&
                                                 info.generation == 0;
                                      });
    CHECK(khaoz_map_release_lease(leased.token) == KHAOZ_OK);
    CHECK(khaoz_map_close(opened.token) == KHAOZ_OK);
}

TEST_SUITE_END();
