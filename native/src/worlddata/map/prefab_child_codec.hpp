#pragma once

#include "prefab_value_codec.hpp"

namespace khaoz::worlddata::map::prefab_wire {

template <> struct converter<prefab_child> {
    static void require(const json_value& value, std::string_view path);
    static prefab_child read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const prefab_child& value);
};

template <> struct converter<prefab_override> {
    static void require(const json_value& value, std::string_view path);
    static prefab_override read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const prefab_override& value);
};

[[nodiscard]] bool is_prefab_child_kind(std::string_view kind) noexcept;
[[nodiscard]] bool needs_native_roundtrip(const prefab_child& child);

void check_custom_members(const json_value& value, std::span<const std::string_view> required,
                          std::span<const std::string_view> optional, std::string_view path);
[[nodiscard]] std::optional<std::string> submitted_type(const json_value& value, std::string_view path);
[[noreturn]] void refuse_operation(std::string_view type, const prefab_child_key& child);

} // namespace khaoz::worlddata::map::prefab_wire
