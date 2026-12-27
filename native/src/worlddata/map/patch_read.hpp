#pragma once

#include "../json/json_reader.hpp"
#include "patch_limits.hpp"
#include "patch_refuse.hpp"
#include "patch_storage.hpp"
#include "patch_text.hpp"

#include <charconv>
#include <initializer_list>
#include <new>

namespace khaoz::worlddata::map::patch_wire {

using json::node;
using json::value_kind;

[[nodiscard]] node property(node value, std::string_view name);
void members(node value, std::initializer_list<std::string_view> names, std::string_view path = {});
[[nodiscard]] std::string path_member(std::string_view path, std::string_view name);
[[nodiscard]] std::string path_item(std::string_view path, std::size_t index);
[[nodiscard]] std::size_t array_count(node array, std::size_t max_count, std::string_view name);
[[nodiscard]] std::size_t water_array_count(node array, std::string_view path);

template <typename T> [[nodiscard]] T number(node value) {
    if (value.kind() != value_kind::number)
        throw malformed{};
    const auto text = value.number_text();
    const auto* begin = text.data();
    const auto* end = begin + text.size();
    T result{};
    const auto parsed = std::from_chars(begin, end, result);
    if (parsed.ec != std::errc{} || parsed.ptr != end)
        throw malformed{};
    return result;
}

[[nodiscard]] std::optional<std::string_view> nullable_string(node value);
[[nodiscard]] std::string_view required_text(node value, std::string_view field);
[[nodiscard]] std::int64_t signed_decimal(node value, std::string_view field, bool water = false);
[[nodiscard]] patch_key_view read_key(node value);
[[nodiscard]] lattice_address read_address(node value, std::string_view path = {});

template <typename T>
[[nodiscard]] T enumeration(node value, T largest, std::string_view field, std::string_view type_name) {
    const auto scalar = number<std::uint8_t>(value);
    if (scalar > static_cast<std::uint8_t>(largest))
        reject(refusal(refusal_reason::schema_enum_unsupported)
                   .field_path(field)
                   .actual_integer(scalar)
                   .enum_type(type_name));
    return static_cast<T>(scalar);
}

template <typename Function>
[[nodiscard]] auto read_array(patch_storage& storage, node array, std::size_t count, Function read) {
    using result = decltype(read(array, std::size_t{}));
    auto* data = storage.allocate<result>(count);
    array.for_each_element([&](std::size_t index, node item) { std::construct_at(data + index, read(item, index)); });
    return std::span<const result>(data, count);
}

template <typename Function> [[nodiscard]] auto read_list(patch_storage& storage, node array, Function read) {
    const auto count = array_count(array, max_patch_encoded_bytes / 2, "record list");
    return read_array(storage, array, count, [&](node item, std::size_t) { return read(item); });
}

[[nodiscard]] patch_key_view retain_key(patch_storage& storage, patch_key_view key);
[[nodiscard]] topology_record read_record(patch_storage& storage, const fp::FpScope&, node value);
[[nodiscard]] water_domain read_water_domain(patch_storage& storage, node value);

[[nodiscard]] patch_findings local_findings(const surface_patch_view& patch);

} // namespace khaoz::worlddata::map::patch_wire
