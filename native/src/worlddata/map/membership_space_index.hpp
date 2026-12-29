#pragma once

#include "space_effective_view.hpp"

#include <cstddef>
#include <limits>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr auto no_space = std::numeric_limits<std::size_t>::max();

struct membership_space {
    const topology_record* record;
    std::size_t parent = no_space;
    std::size_t alias = no_space;
    std::size_t owner = no_space;
    bool parent_valid = false;
};

class membership_space_index {
  public:
    membership_space_index(const map_effective_view& view, std::span<const topology_record* const> records);

    [[nodiscard]] std::size_t find(std::string_view id) const noexcept;
    [[nodiscard]] std::size_t anchored(const map_effective_view& view, record_ref reference) const noexcept;
    [[nodiscard]] std::span<const membership_space> spaces() const noexcept { return rows_; }
    [[nodiscard]] const membership_space& operator[](std::size_t index) const noexcept { return rows_[index]; }

  private:
    void complete_links();

    std::vector<membership_space> rows_;
};

} // namespace khaoz::worlddata::map
