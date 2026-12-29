#pragma once

#include "membership_occupied.hpp"
#include "membership_prism.hpp"

#include <atomic>
#include <cstddef>
#include <memory>
#include <mutex>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

using membership_boundary_result = std::variant<membership_boundary_identity, membership_cold_failure>;

/// What a cold view makes from its records on first use and keeps. Several workers may ask at once.
class membership_view_cache {
  public:
    membership_view_cache(const map_effective_view& view, std::span<const topology_record* const> records);
    ~membership_view_cache();
    membership_view_cache(const membership_view_cache&) = delete;
    membership_view_cache& operator=(const membership_view_cache&) = delete;

    [[nodiscard]] membership_boundary_result boundary(std::string_view owner, std::string_view role) const;
    [[nodiscard]] const resource_pose* prism_pose(std::string_view id) const noexcept;
    /// The compiled rings of one prism record, or why they cannot be compiled.
    [[nodiscard]] const prism_polygon_result& prism_rings(const fp::FpScope& scope,
                                                          const topology_record& record) const;

  private:
    struct boundary_slot;
    struct prism_slot;

    [[nodiscard]] prism_slot* find_prism(std::string_view id) const noexcept;

    const map_effective_view& view_;
    std::unique_ptr<boundary_slot[]> boundaries_;
    std::size_t boundary_count_ = 0;
    std::unique_ptr<prism_slot[]> prisms_;
    std::size_t prism_count_ = 0;
    mutable std::mutex guard_;
};

} // namespace khaoz::worlddata::map
