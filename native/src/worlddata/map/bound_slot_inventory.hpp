#pragma once

#include "acquisition_facts.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::uint64_t bound_slot_area(surface_slot_rect range);

/// A window over a whole map names what a range asks for, an effective window stops at the first slot too many.
enum class slot_excess : std::uint8_t { whole_range, first_slot };

/// Counts unreserved slots before enumerating them, preserving the first cumulative excess.
class bound_slot_inventory {
  public:
    bound_slot_inventory(const acquisition_keys& reserved, std::int32_t limit,
                         slot_excess excess = slot_excess::whole_range);
    ~bound_slot_inventory();

    void add(const space_empty_range& range);
    [[nodiscard]] std::vector<patch_key_view> take();

  private:
    struct state;
    std::unique_ptr<state> state_;
};

} // namespace khaoz::worlddata::map
