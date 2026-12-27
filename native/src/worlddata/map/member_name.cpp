#include "member_name.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool same_member_name(std::string_view left, std::string_view right) noexcept {
    const auto lower = [](char value) {
        return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
    };
    return std::ranges::equal(left, right, {}, lower, lower);
}

// Both wait for folded_member_name and fold ASCII letters only until then.

std::string member_key(std::string_view name) {
    std::string key(name);
    for (char& value : key)
        if (value >= 'A' && value <= 'Z')
            value = static_cast<char>(value + ('a' - 'A'));
    return key;
}

void append_property(std::string& path, std::string_view name) {
    constexpr std::string_view special = ". '/\"[]()\t\n\r\f\b\\";
    const bool quoted =
        name.find_first_of(special) != std::string_view::npos || name.find("\xc2\x85") != std::string_view::npos ||
        name.find("\xe2\x80\xa8") != std::string_view::npos || name.find("\xe2\x80\xa9") != std::string_view::npos;
    path.append(quoted ? "['" : ".").append(name);
    if (quoted)
        path.append("']");
}

} // namespace khaoz::worlddata::map
