#pragma once

#include "acquisition_facts.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::uint64_t bound_slot_area(surface_slot_rect range);

/// Counts unreserved slots before enumerating them, preserving the first cumulative excess.
class bound_slot_inventory {
  public:
    bound_slot_inventory(const acquisition_keys& reserved, std::int32_t limit);
    ~bound_slot_inventory();

    void add(const space_empty_range& range);
    [[nodiscard]] std::vector<patch_key_view> take();

  private:
    struct state;
    std::unique_ptr<state> state_;
};

} // namespace khaoz::worlddata::map
