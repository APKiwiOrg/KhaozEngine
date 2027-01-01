#include "map_both_formats.hpp"

#include "worlddata/map/foliage.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

} // namespace

TEST_SUITE_BEGIN("map_folder_plants");

TEST_CASE("the root of a map folder keeps the plants that stand on its floors") {
    const auto whole = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto support = [](std::string_view owner, std::string_view floor) {
        return std::string(R"({"owner":{"scope":"World","kind":"Surface","id":")")
            .append(owner)
            .append(R"("},"support":{"kind":"Surface","surfaceId":")")
            .append(floor)
            .append(R"("}})");
    };
    const auto text = changed(whole, {R"("ownerSupports":[])", R"("ownerSupports":[)" + support("exterior", "ledge") +
                                                                   "," + support("cave-floor", "exterior") + "]"});
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("yard"));
    const auto ten = map.ten();
    using row = std::pair<std::string_view, std::string_view>;
    std::array<std::vector<row>, 2> found;
    const std::array<const map_root*, 2> roots{map.nine->root().get(), ten->root().get()};
    for (std::size_t at = 0; at < roots.size(); ++at) {
        const auto* foliage = roots.at(at)->foliage();
        REQUIRE(foliage != nullptr);
        REQUIRE(foliage->layers.size() == 1);
        for (const auto& [owner, binding] : foliage->layers.front().owners)
            found.at(at).push_back({owner.id, binding.id});
        std::ranges::sort(found.at(at));
    }
    CHECK(found[0] == std::vector<row>{{"cave-floor", "exterior"}, {"exterior", "ledge"}});
    CHECK(found[1] == found[0]);
}

TEST_SUITE_END();
