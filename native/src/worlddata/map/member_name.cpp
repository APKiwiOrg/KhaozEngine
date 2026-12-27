#include "member_name.hpp"

#include "../common/ordinal_fold.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

bool ascii(std::string_view name) noexcept {
    return std::ranges::all_of(name, [](char value) { return static_cast<unsigned char>(value) < 0x80; });
}

// Compared unsigned, as the folded form of a name is.
unsigned char lower(char value) noexcept {
    return static_cast<unsigned char>(value >= 'A' && value <= 'Z' ? value + ('a' - 'A') : value);
}

} // namespace

bool same_member_name(std::string_view left, std::string_view right) {
    if (left == right)
        return true;
    if (ascii(left) && ascii(right))
        return std::ranges::equal(left, right, {}, lower, lower);
    return folded_member_name(left) == folded_member_name(right);
}

bool member_name_before(std::string_view left, std::string_view right) {
    if (ascii(left) && ascii(right))
        return std::ranges::lexicographical_compare(left, right, {}, lower, lower);
    return folded_member_name(left) < folded_member_name(right);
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
