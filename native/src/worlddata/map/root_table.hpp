#pragma once

#include "string_enum.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

/// What a value of the type table is. The names are the ones the C# side writes into root_types.inc.
enum class value_form : std::uint8_t {
    binary32,
    binary64,
    int32,
    int64,
    boolean,
    text,
    numeric_id,
    positive_numeric_id,
    optional,
    enumeration,
    list,
    object,
    feature,
    shape,
    rational,
    patch_key,
    terrain_overrides,
    surface_patches,
    block
};

/// When C# leaves a member out: never, when it is null, or when it is zero.
enum class omission : std::uint8_t { never, when_null, when_default };

struct table_value {
    value_form form;
    /// The inner value of an optional or a list, the type of an object, the enum of an enumeration.
    std::uint16_t reference;
};

struct table_member {
    std::uint16_t type;
    std::string_view name;
    std::uint16_t value;
    /// The JSON that C# writes for a file that leaves the member out, empty when it writes nothing.
    std::string_view fallback;
    omission omit;
};

/// One discriminator of a feature or a shape.
struct table_choice {
    std::string_view name;
    std::uint16_t type;
};

[[nodiscard]] table_value value_at(std::size_t index) noexcept;
/// The members of one type, in C#'s written order.
[[nodiscard]] std::span<const table_member> members_of(std::size_t type) noexcept;
/// The index of a C# type by its name.
[[nodiscard]] std::uint16_t type_named(std::string_view name) noexcept;
[[nodiscard]] enum_type enum_at(std::size_t index) noexcept;
[[nodiscard]] std::span<const table_choice> engine_features() noexcept;
[[nodiscard]] std::span<const table_choice> shape_choices() noexcept;

} // namespace khaoz::worlddata::map
