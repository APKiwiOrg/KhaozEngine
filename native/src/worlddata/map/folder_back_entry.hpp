#pragma once

#include "folder_names.hpp"

#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map {

enum class thing_kind : std::uint8_t;

/// A dependency that format 9 follows back. Ids are the quoted text of the page.
struct back_entry {
    square_place square;
    square_place source_square;
    thing_kind target_kind;
    thing_kind source_kind;
    std::string_view target_id;
    std::string_view source_id;
};

[[nodiscard]] bool page_before(const back_entry& a, const back_entry& b);
struct back_kinds {
    thing_kind source;
    thing_kind target;
};

[[nodiscard]] bool can_link_back(back_kinds link) noexcept;

} // namespace khaoz::worlddata::map
