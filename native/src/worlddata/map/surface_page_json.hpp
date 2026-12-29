#pragma once

#include "map_json.hpp"
#include "refusal_error.hpp"
#include "surface_pages.hpp"

#include <initializer_list>
#include <utility>

namespace khaoz::worlddata::map::surface_detail {

using json::node;
using json::value_kind;

[[nodiscard]] inline refusal invalid(refusal_reason code, std::string_view path) noexcept {
    return refusal(code).field_path(path);
}

void read_page(std::string_view bytes, const std::function<void(node)>& read);
void members(node object, std::string_view path, std::initializer_list<std::string_view> names);
void array(node value, std::size_t limit, std::string_view path);
void rectangle_members(node value, std::string_view path);
void key_members(node value, std::string_view path);
[[nodiscard]] surface_slot_rect read_rectangle(node value, const std::string& path);
[[nodiscard]] surface_page_key read_key(node value, std::string_view path);
[[nodiscard]] std::string read_text(node value, std::string_view path);

template <typename T> [[nodiscard]] T read_integer(node value, std::string_view path) {
    T result{};
    if (!parse_integer(value.number_text(), result))
        reject(invalid(refusal_reason::schema_malformed, path));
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
