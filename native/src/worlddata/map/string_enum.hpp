#pragma once

#include "json_value.hpp"
#include "normal_form.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

struct enum_name {
    std::string_view name;
    std::int64_t value;
};

/// An enum of C#: its names and the range of its underlying type.
struct enum_type {
    std::span<const enum_name> names;
    std::int64_t minimum;
    std::int64_t maximum;
};

/// Reads a value as C#'s JsonStringEnumConverter does, nothing where it refuses.
[[nodiscard]] std::optional<std::int64_t> read_string_enum(const json_value& value, const enum_type& type);
/// A value without a name of its own is written as a number.
void write_string_enum(form_writer& out, std::int64_t value, const enum_type& type);

} // namespace khaoz::worlddata::map
