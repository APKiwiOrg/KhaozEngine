#pragma once

#include "../json/json_reader.hpp"

#include <charconv>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// The last member of that exact name, or a node of the missing kind.
[[nodiscard]] inline json::node member(json::node object, std::string_view name) {
    return object.find(name, json::duplicate_policy::last_wins, json::name_matching::exact).value;
}

[[nodiscard]] inline std::string item_path(std::string_view path, std::size_t index) {
    return std::string(path).append("[").append(std::to_string(index)).append("]");
}

/// A member path as C#'s patch and water readers write it, with brackets around a name that needs them.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The parent path comes before the member name.
[[nodiscard]] inline std::string member_path(std::string_view path, std::string_view name) {
    std::string result(path);
    if (name.find_first_of(". '/\"[]()\t\n\r\f\b\\") != std::string_view::npos ||
        name.find("\xc2\x85") != std::string_view::npos || name.find("\xe2\x80\xa8") != std::string_view::npos ||
        name.find("\xe2\x80\xa9") != std::string_view::npos)
        return result.append("['").append(name).append("']");
    return result.append(".").append(name);
}

/// The whole text as one integer of that type.
template <typename T> [[nodiscard]] bool parse_integer(std::string_view text, T& value) noexcept {
    const auto* begin = text.data();
    const auto* end = begin + text.size();
    const auto result = std::from_chars(begin, end, value);
    return result.ec == std::errc{} && result.ptr == end;
}

/// An int64 in the one decimal spelling a map accepts: no plus sign, no leading zero, no negative zero.
[[nodiscard]] inline std::optional<std::int64_t> canonical_int64(std::string_view text) noexcept {
    std::int64_t value = 0;
    if (text.starts_with("-0") || (text.size() > 1 && text.front() == '0') || !parse_integer(text, value))
        return std::nullopt;
    return value;
}

} // namespace khaoz::worlddata::map
