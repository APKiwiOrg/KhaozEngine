#include "member_name.hpp"

#include "../common/ordinal_fold.hpp"
#include "map_text.hpp"

#include <compare>

namespace khaoz::worlddata::map {
namespace {

unsigned char lower(char value) noexcept {
    return static_cast<unsigned char>(value >= 'A' && value <= 'Z' ? value + ('a' - 'A') : value);
}

std::string_view next_scalar(std::string_view& name) noexcept {
    const auto lead = static_cast<unsigned char>(name.front());
    const auto scalar = clamped_substr(name, 0, lead < 0x80 ? 1U : lead < 0xe0 ? 2U : lead < 0xf0 ? 3U : 4U);
    name.remove_prefix(scalar.size());
    return scalar;
}

template <typename Count> std::strong_ordering compare(std::string_view left, std::string_view right, Count count) {
    while (!left.empty() && !right.empty()) {
        const auto a = next_scalar(left);
        const auto b = next_scalar(right);
        count(a.size() + b.size());
        if (a == b)
            continue;
        const auto order = a.size() == 1 && b.size() == 1 ? lower(a.front()) <=> lower(b.front())
                                                          : folded_member_name(a) <=> folded_member_name(b);
        if (order != 0)
            return order;
    }
    return left.size() <=> right.size();
}

} // namespace

bool same_member_name(std::string_view left, std::string_view right) {
    return compare(left, right, [](std::size_t) {}) == 0;
}

bool member_name_before(std::string_view left, std::string_view right) {
    return compare(left, right, [](std::size_t) {}) < 0;
}

std::size_t member_name_bytes_compared_for_tests(std::string_view left, std::string_view right) {
    std::size_t bytes = 0;
    (void)compare(left, right, [&](std::size_t read) { bytes += read; });
    return bytes;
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
