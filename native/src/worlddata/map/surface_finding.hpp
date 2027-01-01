#pragma once

#include "open_map.hpp"
#include "space_effective_view.hpp"
#include "surface_page_lookup.hpp"
#include "surface_pages.hpp"

#include <functional>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

/// What is left of a range of slots, MapSurfaceQuery.Subtract with the pieces in C#'s order.
class free_slots {
  public:
    free_slots(surface_slot_rect whole, surface_page_budget& budget) : ranges_{whole}, budget_(budget) {}

    void subtract(surface_slot_rect cut);
    [[nodiscard]] std::span<const surface_slot_rect> ranges() const noexcept { return ranges_; }

  private:
    void add(surface_slot_rect piece);

    std::vector<surface_slot_rect> ranges_;
    surface_page_budget& budget_;
};

/// Whether a scope asks for a patch by its height and its rooms. Who knows of a room that the entry does not name says
/// so.
class wanted_patches {
  public:
    explicit wanted_patches(const space_scope& scope);

    [[nodiscard]] bool operator()(const surface_index_entry& entry, const map_surface& surface,
                                  bool in_asked_room = false) const;
    /// Whether the scope names this room.
    [[nodiscard]] bool room(std::string_view id) const { return spaces_ && spaces_->contains(id); }

  private:
    std::optional<float> min_y_;
    std::optional<float> max_y_;
    std::optional<std::set<std::string, std::less<>>> spaces_;
};

} // namespace khaoz::worlddata::map
