#pragma once

#include "block_facts.hpp"
#include "map.hpp"

namespace khaoz::worlddata::nav {

/// The records that a caller gives for one map. Each name of an owner is cut out of the text once.
class given_descents {
  public:
    /// Nothing for rows that lead past one of their lists.
    [[nodiscard]] static bool valid(const khaoz_nav_descents& rows) noexcept;

    /// The rows must be valid and outlive this. First is the column of the path world under the map's first one.
    given_descents(const khaoz_nav_descents& rows, const map& owner, direction first);

    /// Gives each drop down a slope of a square its record. The body's links are there already.
    void add_to(square_facts& facts, uint32_t body) const;

  private:
    struct stand {
        int32_t x, z;
        int rank; ///< Negative where the map lets nobody stand.
    };
    struct way_ends {
        stand from, to;
        uint32_t drop;
    };
    class block_records;

    [[nodiscard]] stand stand_of(node cell) const noexcept;
    [[nodiscard]] std::vector<way_ends> drops_in(const square_facts& facts, uint32_t body) const;
    void name_owners(std::span<const uint32_t> drops, descent_names& names, std::vector<uint16_t>& numbers) const;

    const khaoz_nav_descents& rows_;
    const map& owner_;
    direction first_;
    std::vector<shape_owner> owners_;
};

} // namespace khaoz::worlddata::nav
