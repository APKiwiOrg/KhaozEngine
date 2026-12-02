#pragma once

#include <string_view>

namespace khaoz::abi {

inline bool valid_utf8(std::string_view bytes) noexcept {
    while (!bytes.empty()) {
        const auto lead = static_cast<unsigned char>(bytes.front());
        bytes.remove_prefix(1);
        if (lead < 0x80) {
            continue;
        }
        if (lead < 0xC2 || lead > 0xF4) {
            return false;
        }

        const std::size_t trailing = lead < 0xE0 ? 1 : (lead < 0xF0 ? 2 : 3);
        if (bytes.size() < trailing) {
            return false;
        }
        const auto first = static_cast<unsigned char>(bytes.front());
        if ((lead == 0xE0 && first < 0xA0) || (lead == 0xED && first >= 0xA0) || (lead == 0xF0 && first < 0x90) ||
            (lead == 0xF4 && first >= 0x90)) {
            return false;
        }
        for (std::size_t i = 0; i < trailing; ++i) {
            const auto continuation = static_cast<unsigned char>(bytes[i]);
            if (continuation < 0x80 || continuation > 0xBF) {
                return false;
            }
        }
        bytes.remove_prefix(trailing);
    }
    return true;
}

} // namespace khaoz::abi
