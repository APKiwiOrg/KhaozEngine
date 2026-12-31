#pragma once

#include "khaoz/khaoz_text.h"

#include <cstdint>
#include <stdexcept>

namespace khaoz::render::text {

constexpr uint32_t table_tag(const char (&letters)[5]) {
    uint32_t tag = 0;
    for (int index = 0; index < 4; ++index)
        tag = tag << 8U | static_cast<uint8_t>(letters[index]);
    return tag;
}

struct refused : std::runtime_error {
    explicit refused(khaoz_text_reason why, uint32_t font_table = 0);

    khaoz_text_reason reason;
    uint32_t table;
};

// Not marked as one that never returns, because MSVC warns about the code behind an assertion that always fails.
void assertion_failed();

} // namespace khaoz::render::text
