#pragma once

#include "line_breaker.hpp"

#include <span>

namespace khaoz::render::text {

// How far a piece reaches above and below the baseline.
struct piece_reach {
    float above;
    float below;
};

struct paragraph_text {
    pieced_text text;
    // One for each piece.
    std::span<const piece_reach> reaches;
};

struct paragraph_output {
    std::span<khaoz_text_paragraph_line> lines;
    std::span<khaoz_text_run> runs;
};

// Half of the room that a line height leaves goes above the letters and half below, as in CSS.
[[nodiscard]] piece_reach reach_of_text(const khaoz_text_metrics& metrics, float line_height) noexcept;

// Fills lines from the unit where the call starts. More runs than there is room for are refused.
[[nodiscard]] khaoz_text_paragraph_result set_lines(const paragraph_text& paragraph, const line_limits& limits,
                                                    size_t start, const paragraph_output& output);

} // namespace khaoz::render::text
