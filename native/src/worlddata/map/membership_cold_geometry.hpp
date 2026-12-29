#pragma once

#include "membership_cold_input.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<exact_value> cold_bound_height(const fp::FpScope& fp,
                                                           const membership_bound_context& context,
                                                           const membership_context_bound& bound, exact_xz point);
[[nodiscard]] int cold_bound_direction(const fp::FpScope& fp, const membership_bound_context& context,
                                       const membership_context_bound& bound, exact_xz point);
/// The height of a surface cell raised by an indoor offset. A posed patch without the cell has none.
[[nodiscard]] std::optional<exact_value> cold_span_height(const fp::FpScope& fp,
                                                          const membership_bound_context& context,
                                                          membership_cell_demand cell, exact_xz point,
                                                          std::int32_t offset_units);
[[nodiscard]] exact_value cold_chain_height(const fp::FpScope& fp, const membership_bound_context& context,
                                            const membership_cold_plan& plan, std::size_t chain, exact_xz point);
[[nodiscard]] membership_frame_point cold_presentation(const fp::FpScope& fp, const space_scope& scope,
                                                       exact_point exact) noexcept;

template <typename T> T cold_value(std::variant<T, membership_cold_failure> value) {
    if (const auto* failure = std::get_if<membership_cold_failure>(&value))
        throw *failure;
    return std::get<T>(std::move(value));
}

} // namespace khaoz::worlddata::map
