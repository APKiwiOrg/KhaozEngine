#pragma once

#include "building_records.hpp"
#include "map_text.hpp"

#include <array>
#include <charconv>
#include <cmath>

namespace khaoz::worlddata::map::prefab_rules {

using reason = refusal_reason;

inline void with_text(refusal& error, std::string_view id) noexcept {
    if (id.data() != nullptr)
        error.entity_id(id);
}

inline void with_path(refusal& error, std::string_view path, std::string_view member = {}) noexcept {
    if (!path.empty()) {
        std::array<char, refusal_text::capacity + 4> text{};
        const auto length = std::min(path.size(), text.size());
        std::copy_n(path.begin(), length, text.begin());
        const auto suffix = std::min(member.size(), text.size() - length);
        std::copy_n(member.begin(), suffix, text.begin() + length);
        error.field_path(std::string_view(text.data(), length + suffix));
    }
}

inline void with_enum_number(refusal& error, std::string_view value) noexcept {
    std::int64_t number{};
    if (!value.empty()) {
        const auto read = std::from_chars(value.data(), value.data() + value.size(), number);
        if (read.ec == std::errc{} && read.ptr == value.data() + value.size())
            error.actual_integer(number);
    }
}

[[nodiscard]] inline refusal required_text(std::string_view id) noexcept {
    refusal error(reason::schema_value_required);
    with_text(error, id);
    return error;
}

[[nodiscard]] inline std::optional<refusal> vector_error(prefab_vector value, std::string_view path = {}) noexcept {
    const std::array parts{value.x, value.y, value.z};
    constexpr std::array<std::string_view, 3> axes{".x", ".y", ".z"};
    for (std::size_t i = 0; i < parts.size(); ++i) {
        if (!std::isfinite(parts[i])) {
            refusal error(reason::value_nonfinite);
            with_path(error, path, axes[i]);
            error.actual_number(parts[i]);
            return error;
        }
    }
    return std::nullopt;
}

[[nodiscard]] inline refusal numeric_error(float value) noexcept {
    const bool finite = std::isfinite(value);
    refusal error(finite ? reason::value_outside_range : reason::value_nonfinite);
    error.actual_number(value);
    if (finite)
        error.minimum_number(0);
    return error;
}

} // namespace khaoz::worlddata::map::prefab_rules
