#pragma once

#include "../json/json_reader.hpp"

#include <charconv>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// Whether C#'s lookup decodes this name it cannot decode. It does so for an escaped name that is longer than the
/// searched one and begins like it up to the first backslash, and skips every other bad name.
[[nodiscard]] inline bool fails_lookup(json::node key, std::string_view name) {
    if (key.fault() != json::text_fault::surrogate)
        return false;
    const auto raw = key.faulty_raw_text();
    const auto plain = raw.find('\\');
    return raw.size() > name.size() && plain < name.size() && raw.substr(0, plain) == name.substr(0, plain);
}

/// The member that C#'s JsonElement.GetProperty finds: the last of that name. It searches from the end, so a
/// name that fails the lookup counts only after the last match.
[[nodiscard]] inline std::optional<json::node> find_member(json::node object, std::string_view name) {
    std::optional<json::node> found;
    bool fails = false;
    object.for_each_member_node([&](json::node key, json::node value) {
        if (key.fault() == json::text_fault::none && key.string() == name) {
            found = value;
            fails = false;
        } else {
            fails = fails || fails_lookup(key, name);
        }
    });
    if (fails)
        throw json::invalid_text{};
    return found;
}

/// A member that an earlier check has found to be there.
[[nodiscard]] inline json::node member(json::node object, std::string_view name) {
    if (const auto found = find_member(object, name))
        return *found;
    throw json::invalid_text{};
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
