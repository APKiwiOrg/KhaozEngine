#pragma once

#include "block_facts.hpp"
#include "map.hpp"

#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::nav {

/// The captured columns of a map, held by the caller.
struct ground_columns {
    khaoz_nav_columns rows;

    [[nodiscard]] std::span<const khaoz_nav_surface> column(int64_t x, int64_t z) const noexcept;
};

struct column_range {
    int64_t low, high;
};

/// What the maps hold along one axis, in columns of the path world.
struct held_columns {
    int64_t first, last;
    int64_t world_first, world_last;
    bool to_low_edge, to_high_edge; ///< Whether the maps end where the world does.

    [[nodiscard]] bool in_world(column_range needed) const noexcept;
    /// The first of these columns that lies in the path world and not in the maps.
    [[nodiscard]] std::optional<int64_t> missing(column_range needed) const noexcept;
    [[nodiscard]] int64_t first_needed(column_range needed) const noexcept;
};

struct cut_body {
    std::shared_ptr<const map> owner;
    std::array<uint8_t, 32> source{};
    khaoz_nav_drop_trial trial{};
    khaoz_nav_descents descents{}; ///< Held by the caller too.
};

/// Whole maps of several bodies over one capture, read block by block as a path world places them.
class map_cut {
  public:
    /// The capture and the water must outlive the cut. First is the column of the path world under the map's first one.
    map_cut(const ground_columns& ground, std::span<const khaoz_nav_water> water, std::vector<cut_body> bodies,
            direction first, const world_edge& edge);

    [[nodiscard]] block_facts block(block_place place, bool with_refusals) const;
    /// A square with its digests and the blocks around it that its facts were read from. Refuses maps that lack a
    /// column which shaped a fact of the square or of those blocks.
    [[nodiscard]] square_facts square(direction place, uint32_t rules) const;

  private:
    class around;

    [[nodiscard]] column_facts read_ground(block_place place) const;
    [[nodiscard]] std::vector<water_facts> read_water(block_place place) const;
    [[nodiscard]] body_facts read_body(uint32_t body, block_place place, const column_facts& ground,
                                       bool with_refusals) const;
    void read_columns(uint32_t body, block_place place, const around& near, const column_facts& ground,
                      body_facts& facts) const;
    void read_links(uint32_t body, node cell, body_facts& facts) const;
    void read_refusals(uint32_t body, std::span<const node> cells, body_facts& facts) const;
    [[nodiscard]] direction in_map(block_place place, int x, int z) const noexcept;
    void check_frame(direction square, column_frame frame) const;
    void check_held(const square_facts& facts, int reach) const;

    ground_columns ground_;
    std::span<const khaoz_nav_water> water_;
    std::vector<cut_body> bodies_;
    direction first_;
    world_edge edge_;
    held_columns along_x_{}, along_z_{};
};

} // namespace khaoz::worlddata::nav
