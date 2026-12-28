#include "root_table.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {
namespace {

constexpr auto values = std::to_array<table_value>({
#define KHAOZ_MAP_VALUE(index, form, reference) {value_form::form, reference},
#include "root_types.inc"
});

constexpr auto members = std::to_array<table_member>({
#define KHAOZ_MAP_MEMBER(type, name, value, fallback, omit) {type, name, value, fallback, omission::omit},
#include "root_types.inc"
});

constexpr auto type_names = std::to_array<std::string_view>({
#define KHAOZ_MAP_TYPE(index, name) #name,
#include "root_types.inc"
});

constexpr auto names = std::to_array<enum_name>({
#define KHAOZ_MAP_ENUM_NAME(index, name, value) {name, value},
#include "root_types.inc"
});

constexpr auto name_owners = std::to_array<std::size_t>({
#define KHAOZ_MAP_ENUM_NAME(index, name, value) index,
#include "root_types.inc"
});

struct enum_bounds {
    std::int64_t minimum;
    std::int64_t maximum;
};

constexpr auto bounds = std::to_array<enum_bounds>({
#define KHAOZ_MAP_ENUM(index, name, minimum, maximum) {minimum, maximum},
#include "root_types.inc"
});

constexpr auto features = std::to_array<table_choice>({
#define KHAOZ_MAP_FEATURE(name, type) {name, type},
#include "root_types.inc"
});

constexpr auto shapes = std::to_array<table_choice>({
#define KHAOZ_MAP_SHAPE(name, type) {name, type},
#include "root_types.inc"
});

} // namespace

table_value value_at(std::size_t index) noexcept { return values[index]; }

std::span<const table_member> members_of(std::size_t type) noexcept {
    const auto found = std::ranges::equal_range(members, type, {}, &table_member::type);
    return {found.begin(), found.end()};
}

std::uint16_t type_named(std::string_view name) noexcept {
    return static_cast<std::uint16_t>(std::ranges::find(type_names, name) - type_names.begin());
}

enum_type enum_at(std::size_t index) noexcept {
    const auto found = std::ranges::equal_range(name_owners, index);
    const auto first = static_cast<std::size_t>(found.begin() - name_owners.begin());
    return {std::span(names).subspan(first, found.size()), bounds[index].minimum, bounds[index].maximum};
}

std::span<const table_choice> engine_features() noexcept { return features; }
std::span<const table_choice> shape_choices() noexcept { return shapes; }

} // namespace khaoz::worlddata::map
