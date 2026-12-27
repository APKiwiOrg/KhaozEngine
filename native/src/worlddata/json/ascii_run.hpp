#pragma once

#include <cstddef>
#include <string_view>

namespace khaoz::worlddata::json {

template <class Predicate> std::size_t ascii_run(std::string_view text, Predicate matches) {
    constexpr std::size_t width = 16;
    std::size_t offset = 0;
    while (text.size() - offset >= width && matches(static_cast<unsigned char>(text[offset]))) {
        bool all_match = true;
        for (std::size_t i = 0; i < width; ++i)
            all_match &= matches(static_cast<unsigned char>(text[offset + i]));
        if (!all_match)
            break;
        offset += width;
    }
    while (offset < text.size() && matches(static_cast<unsigned char>(text[offset])))
        ++offset;
    return offset;
}

} // namespace khaoz::worlddata::json
