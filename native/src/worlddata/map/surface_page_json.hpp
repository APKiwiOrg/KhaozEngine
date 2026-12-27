#pragma once

#include "surface_pages.hpp"
#include "surface_refusal_error.hpp"

#include "../json/json_reader.hpp"

#include <charconv>
#include <initializer_list>
#include <utility>

namespace khaoz::worlddata::map::surface_detail {

using json::node;
using json::value_kind;

[[nodiscard]] inline refusal invalid(refusal_reason code, std::string_view path) noexcept {
    return refusal(code).field_path(path);
}

[[nodiscard]] inline std::string item_path(std::string_view path, std::size_t index) {
    return std::string(path) + '[' + std::to_string(index) + ']';
}

[[nodiscard]] inline node member(node object, std::string_view name) {
    return object.find(name, json::duplicate_policy::last_wins, json::name_matching::exact).value;
}

void read_page(std::string_view bytes, const std::function<void(node)>& read);
void members(node object, std::string_view path, std::initializer_list<std::string_view> names);
void array(node value, std::size_t limit, std::string_view path);
void rectangle_members(node value, std::string_view path);
void key_members(node value, std::string_view path);
[[nodiscard]] surface_slot_rect read_rectangle(node value, const std::string& path);
[[nodiscard]] surface_page_key read_key(node value);
[[nodiscard]] std::string read_text(node value, std::string_view path);

template <typename T> [[nodiscard]] bool parse_integer(std::string_view text, T& value) noexcept {
    if (text.empty())
        return false;
    const auto result = std::from_chars(text.data(), text.data() + text.size(), value);
    return result.ec == std::errc{} && result.ptr == text.data() + text.size();
}

template <typename T> [[nodiscard]] T read_integer(node value, std::string_view path) {
    T result{};
    if (!parse_integer(value.number_text(), result))
        reject_surface(invalid(refusal_reason::schema_malformed, path));
    return result;
}

template <typename Read> [[nodiscard]] auto read_list(node array, const std::string& path, Read&& read) {
    using item = decltype(read(array, path));
    std::vector<item> values;
    values.reserve(array.size());
    array.for_each_element(
        [&](std::size_t index, node value) { values.push_back(read(value, item_path(path, index))); });
    return values;
}

} // namespace khaoz::worlddata::map::surface_detail
