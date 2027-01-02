#pragma once

#include "nav_slope_records.hpp"
#include "nav_test_fixture.hpp"
#include "worlddata/nav/block.hpp"
#include "worlddata/nav/map_cut.hpp"
#include "worlddata/nav/square_file.hpp"

#include <map>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace nav_test {

namespace nav = khaoz::worlddata::nav;

/// Whole maps, one for each body, and where a path world places them.
struct whole_map {
    std::vector<std::shared_ptr<const nav::view>> bodies;
    /// The shared capture and its water, or the columns of the first body.
    khaoz_nav_columns ground{};
    std::span<const khaoz_nav_water> water{};
    nav::direction first{};
    /// The end of the path world, or of the capture when the maps are whole.
    std::optional<nav::world_edge> edge{};
    /// The records of each body's drops down a slope. Without any the cut makes them up, the second body with drift.
    mutable std::vector<std::shared_ptr<const slope_records>> slopes{};

    [[nodiscard]] nav::map_cut cut() const;
    [[nodiscard]] nav::ground_columns capture() const;
};

/// The files and the blocks of a whole map.
struct cut_pieces {
    std::map<nav::block_place, std::vector<std::byte>> files; ///< By the square.
    std::map<nav::block_place, std::shared_ptr<const nav::block>> blocks;
    std::map<nav::block_place, nav::square_facts> squares;
};

[[nodiscard]] nav::square_expected expected_of(const nav::square_facts& facts);

/// Cuts a map into every square that it reaches, writes them and reads them back.
[[nodiscard]] cut_pieces cut_and_read(const whole_map& map);

/// What does not come back out of the pieces as the whole map has it.
struct difference {
    std::size_t columns{}, water{}, cells{}, steps{}, notes{}, links{}, resting{}, areas{}, refusals{}, digests{};
    std::size_t compared_cells{}, compared_links{}, notes_written{}, components{};

    [[nodiscard]] std::size_t total() const noexcept {
        return columns + water + cells + steps + notes + links + resting + areas + refusals + digests;
    }
};

/// Compares every fact by the accessors of the map and of the blocks alone.
[[nodiscard]] difference compare(const whole_map& map, const cut_pieces& pieces);

} // namespace nav_test
