#pragma once

#include "block_facts.hpp"
#include "map.hpp"

#include <memory>
#include <span>
#include <vector>

namespace khaoz::worlddata::nav {

/// The captured columns of a map, held by the caller.
struct ground_columns {
    khaoz_nav_columns rows;

    [[nodiscard]] std::span<const khaoz_nav_surface> column(int64_t x, int64_t z) const noexcept;
};

struct cut_body {
    std::shared_ptr<const map> owner;
    std::array<uint8_t, 32> source{};
};

/// Whole maps of several bodies over one capture, read block by block as a path world places them.
class map_cut {
  public:
    /// The capture and the water must outlive the cut. First is the column of the path world under the map's first one.
    map_cut(const ground_columns& ground, std::span<const khaoz_nav_water> water, std::vector<cut_body> bodies,
            direction first);

    [[nodiscard]] block_facts block(block_place place, bool with_refusals) const;
    /// A square with its digests and the blocks around it that its facts were read from.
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

    ground_columns ground_;
    std::span<const khaoz_nav_water> water_;
    std::vector<cut_body> bodies_;
    direction first_;
};

} // namespace khaoz::worlddata::nav
