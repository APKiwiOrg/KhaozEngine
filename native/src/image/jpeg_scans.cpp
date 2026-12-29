#include "jpeg_scans.hpp"

#include <algorithm>

namespace khaoz::image {
namespace {

constexpr uint8_t marker_lead = 0xFF;
constexpr uint8_t stuffed_zero = 0x00;
constexpr uint8_t first_restart = 0xD0;
constexpr uint8_t start_of_image = 0xD8;
constexpr uint8_t end_of_image = 0xD9;
constexpr uint8_t start_of_scan = 0xDA;
constexpr size_t length_bytes = 2;

bool stands_alone(uint8_t marker) noexcept {
    return marker == stuffed_zero || (marker >= first_restart && marker <= start_of_image);
}

} // namespace

size_t count_jpeg_scans(std::span<const uint8_t> encoded) noexcept {
    const auto first = std::ranges::find_if(encoded, [](uint8_t value) { return value != marker_lead; });
    if (first == encoded.begin() || first == encoded.end() || *first != start_of_image)
        return 0;

    size_t scans = 0;
    auto rest = encoded.subspan(static_cast<size_t>(first - encoded.begin()) + 1);
    while (rest.size() > length_bytes + 1) {
        if (rest[0] != marker_lead || rest[1] == marker_lead) {
            rest = rest.subspan(1);
            continue;
        }
        const uint8_t marker = rest[1];
        if (marker == end_of_image)
            break;
        rest = rest.subspan(2);
        if (stands_alone(marker))
            continue;
        if (marker == start_of_scan)
            ++scans;
        const size_t length = (size_t{rest[0]} << 8U) | rest[1];
        rest = rest.subspan(std::min(rest.size(), std::max(length, length_bytes)));
    }
    return scans;
}

} // namespace khaoz::image
