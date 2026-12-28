#include "failing_allocations.hpp"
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

TEST_SUITE_END();
