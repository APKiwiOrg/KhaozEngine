#pragma once

#include "folder_convert_memory.hpp"
#include "map_text.hpp"
#include "resource_transforms.hpp"
#include "surface_pages.hpp"
#include "surface_records.hpp"

#include <cstdint>
#include <map>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::conversion {

/// An outline that goes into the patch of its own slot.
struct moved_outline {
    surface_page_key from;
    surface_page_key to;
    /// What its transform has to hold now, and what it holds behind the move. Nothing without a transform.
    std::optional<std::string> old_pin;
    std::string new_pin;
    /// The transform holds the old pin.
    bool intact = false;
};

/// The outlines whose anchor changes, and so the digests that cover it.
class moved_outlines {
  public:
    explicit moved_outlines(folder_budget& budget, conversion_memory& memory) : budget_(budget), rows_(&memory) {}

    void add(const topology_record& record, patch_key_view from, const standalone_transform* transform);
    [[nodiscard]] const moved_outline* find(std::string_view id) const;
    [[nodiscard]] bool empty() const noexcept { return rows_.empty(); }
    /// The transforms whose pin did not fit before the move. Nothing in format 9 reads it, so it stays.
    [[nodiscard]] std::uint64_t stale_pins() const noexcept { return stale_pins_; }

  private:
    folder_budget& budget_;
    std::pmr::map<std::pmr::string, moved_outline, std::less<>> rows_;
    std::uint64_t stale_pins_ = 0;
};

} // namespace khaoz::worlddata::map::conversion
