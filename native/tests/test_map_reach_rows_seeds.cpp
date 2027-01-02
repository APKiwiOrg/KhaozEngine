#include "map_dense_world.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/reach_rows.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <filesystem>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

auto fields(const reach_entry& row) {
    return std::tie(row.square, row.owner, row.box, row.id, row.anchor, row.digest, row.kind, row.patch);
}
auto fields(const name_entry& row) { return std::tie(row.square, row.owner, row.id, row.kind); }
auto fields(const plant_entry& row) {
    return std::tie(row.square, row.home, row.layer, row.kind, row.id, row.bounds.min_x, row.bounds.min_z,
                    row.bounds.max_x, row.bounds.max_z, row.mask_id);
}
auto fields(const back_entry& row) {
    return std::tie(row.square, row.source_square, row.target_kind, row.source_kind, row.target_id, row.source_id);
}

template <typename Row> void check_rows(std::span<const Row> kept, std::span<const Row> source) {
    CHECK(kept.size() == source.size());
    CHECK(std::ranges::equal(
        kept, source, {}, [](const Row& row) { return fields(row); }, [](const Row& row) { return fields(row); }));
}

struct row_coverage {
    std::size_t pages = 0;
    std::size_t things = 0;
    std::size_t names = 0;
    std::size_t plants = 0;
    std::size_t backs = 0;
    std::size_t empty = 0;

    void compare(const reached_square_rows& kept, const reach_page* original, square_place square) {
        check_rows(kept.things, original == nullptr ? std::span<const reach_entry>{} : original->things_of(square));
        check_rows(kept.names, original == nullptr ? std::span<const name_entry>{} : original->names_of(square));
        check_rows(kept.plants, original == nullptr ? std::span<const plant_entry>{} : original->plants_of(square));
        check_rows(kept.backs, original == nullptr ? std::span<const back_entry>{} : original->backs_of(square));
        things += kept.things.size();
        names += kept.names.size();
        plants += kept.plants.size();
        backs += kept.backs.size();
        if (kept.things.empty() && kept.names.empty() && kept.plants.empty() && kept.backs.empty())
            ++empty;
    }
};

auto squares_of(square_place region) {
    constexpr auto count = region_squares * region_squares / 2;
    std::array<std::array<square_place, count>, 2> halves{};
    for (auto z = 0; z < region_squares; ++z)
        for (auto x = 0; x < region_squares; ++x) {
            const auto half = static_cast<std::size_t>((x + z) % 2);
            const auto slot = static_cast<std::size_t>((z * region_squares + x) / 2);
            halves[half][slot] = {region.x * region_squares + x, region.z * region_squares + z};
        }
    std::ranges::reverse(halves[0]);
    return halves;
}

void compare_map(folder_library& library, row_coverage& seen) {
    folder_budget budget;
    const auto opened = library.open(budget);
    REQUIRE(std::holds_alternative<held_piece<opened_folder>>(opened));
    const auto& map = *std::get<held_piece<opened_folder>>(opened);
    const auto opened_bytes = budget.used();
    const auto& store = library.squares();

    for (const auto& entry : map.map().start().regions) {
        folder_budget aside;
        const auto original = map.map().reach(entry.place, aside);
        REQUIRE(std::holds_alternative<std::optional<reach_page>>(original));
        const auto& page = std::get<std::optional<reach_page>>(original);
        const auto halves = squares_of(entry.place);
        for (const auto& squares : halves) {
            auto shared = store.reach(map, entry.place, budget);
            REQUIRE(std::holds_alternative<held_piece<reach_page>>(shared));
            auto& whole = std::get<held_piece<reach_page>>(shared);
            auto kept = retained_reach_rows::keep(whole, squares, budget);
            CHECK_FALSE(whole);
            CHECK(store.counts().pieces == 0);
            REQUIRE(kept);
            for (const auto square : squares) {
                CAPTURE(square.x);
                CAPTURE(square.z);
                if (const auto rows = kept->at(square))
                    seen.compare(*rows, page ? &*page : nullptr, square);
                else
                    FAIL("a kept square has no rows");
                const auto opposite_x = square.x + (square.x % 2 == 0 ? 1 : -1);
                CHECK_FALSE(kept->at({opposite_x, square.z}).has_value());
            }
        }
        CHECK(budget.used() == opened_bytes);
        if (page)
            ++seen.pages;
    }
}

} // namespace

TEST_SUITE_BEGIN("map_reach_rows_seeds");

TEST_CASE("each selected square keeps the exact ordered rows after its source page is released") {
    row_coverage public_rows;
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        folder_library library("fixtures/map/format-10/" + name, models_of(name));
        compare_map(library, public_rows);
    }
    CHECK(public_rows.pages > 0);
    CHECK(public_rows.things > 0);
    CHECK(public_rows.names > 0);
    CHECK(public_rows.plants > 0);
    CHECK(public_rows.backs > 0);
    CHECK(public_rows.empty > 0);

    constexpr dense_size shape{2, 1, 200, 256};
    const map_trace::scratch_folder scratch;
    const auto path = scratch.path / "map";
    const dense_world generated(path, shape);
    const auto directory = path.u8string();
    folder_library library({directory.begin(), directory.end()}, models_of("yard"));
    folder_budget budget;
    const auto opened = library.open(budget);
    REQUIRE(std::holds_alternative<held_piece<opened_folder>>(opened));
    const auto& map = *std::get<held_piece<opened_folder>>(opened);
    CHECK(map.root()->surfaces().size() == shape.floors);
    row_coverage generated_rows;
    compare_map(library, generated_rows);
    CHECK(generated_rows.pages > 0);
    CHECK(generated_rows.things > 0);
}

TEST_CASE("a kept plant mask owns its mask identifier as well as the floor identifier") {
    const map_copy copy("ledge");
    constexpr std::string_view original =
        R"(["plant",18,0,1,"record","far-edge",20,-1,1179.99899862,-100.00100138,1380.00100138,100.00100138,null])";
    constexpr std::string_view with_mask =
        R"(["plant",18,0,1,"surface","far",20,-1,1179.99899862,-100.00100138,1380.00100138,100.00100138,"far-mask"])";
    copy.edit("pages/r_2_0.reach.jsonl", {original, with_mask});

    folder_library library(copy.place(), models_of("ledge"));
    folder_budget budget;
    const auto opened = library.open(budget);
    REQUIRE(std::holds_alternative<held_piece<opened_folder>>(opened));
    auto read = library.squares().reach(*std::get<held_piece<opened_folder>>(opened), {2, 0}, budget);
    REQUIRE(std::holds_alternative<held_piece<reach_page>>(read));
    auto& page = std::get<held_piece<reach_page>>(read);
    constexpr std::array selected{square_place{18, 0}};
    const auto kept = retained_reach_rows::keep(page, selected, budget);
    CHECK_FALSE(page);
    const auto view = kept->at(selected.front());
    REQUIRE(view.has_value());
    const auto plants = view.value_or(reached_square_rows{}).plants;
    REQUIRE(plants.size() == 1);
    CHECK(plants.front().id == R"("far")");
    CHECK(plants.front().mask_id == std::optional<std::string_view>(R"("far-mask")"));
}

TEST_SUITE_END();
