#pragma once

#include "membership_demands.hpp"

#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_index_storage {
    std::size_t bytes;
    std::size_t patch_records;
    std::size_t lookup_bytes;
};

class membership_record_index {
  public:
    [[nodiscard]] static std::optional<membership_index_storage> measure(const map_effective_view& view,
                                                                         std::size_t bytes) noexcept;

    [[nodiscard]] static std::variant<membership_record_index, membership_prepare_failure>
    build(const map_effective_view& view, std::size_t byte_limit);

    [[nodiscard]] map_effective_view bind(const map_effective_view& view) const noexcept;
    [[nodiscard]] std::span<const topology_record* const> witness_order() const noexcept { return witness_order_; }

  private:
    std::vector<space_indexed_record> by_reference_;
    std::vector<const topology_record*> witness_order_;
    std::vector<std::size_t> witness_by_id_;
    std::vector<std::size_t> surfaces_by_id_;
};

} // namespace khaoz::worlddata::map
