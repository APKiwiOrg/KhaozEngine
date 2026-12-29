#include "json_values.hpp"

#include <cmath>
#include <limits>

namespace khaoz::render::gltf {
namespace {

using khaoz::worlddata::json::number_status;

void require_kind(json_node value, value_kind kind, subject at) {
    if (value.kind() != kind)
        refuse(refusal_reason::json_wrong_type, at, static_cast<std::uint64_t>(value.kind()),
               static_cast<std::uint64_t>(kind));
}

} // namespace

std::optional<json_node> member(json_node object, std::string_view name) {
    std::optional<json_node> found;
    object.for_each_member([&](std::string_view key, json_node value) {
        if (key == name)
            found = value;
    });
    return found;
}

json_node required_member(json_node object, std::string_view name, value_kind expected, subject at) {
    const std::optional<json_node> found = member(object, name);
    if (!found)
        refuse(refusal_reason::json_wrong_type, at, static_cast<std::uint64_t>(value_kind::missing),
               static_cast<std::uint64_t>(expected));
    return *found;
}

void require_object(json_node value, subject at) { require_kind(value, value_kind::object, at); }

void for_each_entry(json_node array, subject at, const std::function<void(std::uint32_t, json_node)>& visit) {
    require_kind(array, value_kind::array, at);
    if (array.size() == 0)
        refuse(refusal_reason::json_array_length, at, 0, 1);
    array.for_each_element(
        [&](std::size_t index, json_node value) { visit(static_cast<std::uint32_t>(index), value); });
}

std::uint32_t to_u32(json_node value, subject at) {
    require_kind(value, value_kind::number, at);
    constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
    std::uint64_t result = 0;
    for (const char digit : value.number_text()) {
        if (digit < '0' || digit > '9')
            refuse(refusal_reason::json_not_an_integer, at);
        result = result * 10 + static_cast<std::uint64_t>(digit - '0');
        if (result > most)
            refuse(refusal_reason::number_over_32_bits, at, result, most);
    }
    return static_cast<std::uint32_t>(result);
}

bool to_bool(json_node value, subject at) {
    require_kind(value, value_kind::boolean, at);
    return value.boolean().value_or(false);
}

std::string_view to_text(json_node value, subject at) {
    require_kind(value, value_kind::string, at);
    return value.string();
}

std::string to_label(json_node value, subject at) {
    const std::string_view text = to_text(value, at);
    require_within(limits::string_bytes, text.size(), at);
    return std::string{text};
}

double number_reader::to_double(json_node value, subject at) const {
    require_kind(value, value_kind::number, at);
    double result = 0;
    const auto status = khaoz::worlddata::json::parse_number(fp_, value.number_text(), result);
    if (status != number_status::parsed || !std::isfinite(result))
        refuse(refusal_reason::json_number_not_finite, at);
    return result;
}

float number_reader::to_float(json_node value, subject at) const {
    require_kind(value, value_kind::number, at);
    float result = 0;
    const auto status = khaoz::worlddata::json::parse_number(fp_, value.number_text(), result);
    if (status != number_status::parsed || !std::isfinite(result))
        refuse(refusal_reason::json_number_not_finite, at);
    return result;
}

float number_reader::to_narrowed(json_node value, subject at) const { return narrow(to_double(value, at), at); }

float number_reader::narrow(double value, subject at) {
    const auto result = static_cast<float>(value);
    if (!std::isfinite(result))
        refuse(refusal_reason::json_number_not_finite, at);
    return result;
}

void number_reader::to_floats(json_node array, std::span<float> into, subject at) const {
    require_kind(array, value_kind::array, at);
    if (array.size() != into.size())
        refuse(refusal_reason::json_array_length, at, array.size(), into.size());
    array.for_each_element([&](std::size_t index, json_node value) { into[index] = to_float(value, at); });
}

} // namespace khaoz::render::gltf
