#pragma once

#include "membership_demands.hpp"

#include <cstddef>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class membership_record_index {
  public:
    [[nodiscard]] static std::optional<std::size_t> measure_bytes(const map_effective_view& view,
                                                                  std::size_t byte_limit) noexcept;

    [[nodiscard]] static std::variant<membership_record_index, membership_prepare_failure>
    build(const map_effective_view& view, std::size_t byte_limit);
    /// The records alone, because a view above its room limit never asks for a surface.
    [[nodiscard]] static std::variant<membership_record_index, membership_prepare_failure>
    build_records(const map_effective_view& view, std::size_t& bytes, membership_byte_refusal* refusal = nullptr);
    [[nodiscard]] bool add_surfaces(const map_effective_view& view, std::size_t& bytes,
                                    membership_byte_refusal* refusal = nullptr);

    [[nodiscard]] map_effective_view bind(const map_effective_view& view) const noexcept;
    [[nodiscard]] std::span<const topology_record* const> witness_order() const noexcept { return witness_order_; }

  private:
    std::vector<space_indexed_record> by_reference_;
    std::vector<const topology_record*> witness_order_;
    std::vector<std::size_t> witness_by_id_;
    std::vector<std::size_t> surfaces_by_id_;
};

} // namespace khaoz::worlddata::map
