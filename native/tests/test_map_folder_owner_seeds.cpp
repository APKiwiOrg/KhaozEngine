#include "map_random_assets.hpp"
#include "map_random_rows.hpp"
#include "map_random_window.hpp"
#include "map_random_world.hpp"
#include "map_window_comparison.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <span>
#include <string>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

} // namespace

TEST_SUITE_BEGIN("map_folder_owner_seeds");

TEST_CASE("windows of random map folders take the buildings and objects of format 9") {
    const auto sample = map_random::row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    const map_random::linked_prefabs prefabs;
    tally counts;
    std::size_t maps = 0;
    for (std::uint64_t seed = 0; seed < 8; ++seed) {
        CAPTURE(seed);
        const auto* models = prefabs.for_seed(seed);
        const auto files =
            models ? std::span<const map_random::asset_file>(models->files) : std::span<const map_random::asset_file>();
        map_random::world world(sample, seed, models);
        for (std::size_t edit = 0; edit < seed % 4; ++edit)
            static_cast<void>(world.edit());
        const auto text = world.document();
        const map_random::old_map old(text, files);
        if (old.refusal())
            continue;
        const map_trace::scratch_folder place;
        compare_map(both_formats(text, place.path, old.models()), counts, 41);
        ++maps;
    }
    MESSAGE(maps << " maps, " << counts.windows << " windows, " << counts.with_buildings << " with a building, "
                 << counts.products << " products, " << counts.by_place
                 << " with a patch more because of a moved floor, " << counts.unseen_walls
                 << " walls that format 9 misses and " << counts.passed_walls << " that only a search passes, "
                 << counts.read_along << " patches that another search of the folder reads, " << counts.met_there
                 << " that the search around a moved floor meets, " << counts.over_no_ground
                 << " records over no ground, " << counts.held_text());
    CHECK(maps >= 6);
    CHECK(counts.with_buildings > 0);
    CHECK(counts.products > 0);
}

TEST_SUITE_END();
