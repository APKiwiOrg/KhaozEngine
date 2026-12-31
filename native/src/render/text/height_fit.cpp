#include "height_fit.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <iterator>

namespace khaoz::render::text {
namespace {

// A letter with more rows than this keeps its exact shape. One soft row is then too little of it to look soft.
constexpr float most_rows = 32;

float whole_rows(float height) {
    // Rather a row too many than one too few, because small letters read better when they are tall. Browsers do the
    // same.
    constexpr float round_up_from = 0.375F;
    return height > 0 ? std::floor(height + 1 - round_up_from) : std::floor(height + 0.5F);
}

} // namespace

void letter_lines::add(int line) noexcept {
    if (count == 0 || line - height[count - 1] > reach)
        height[count++] = line;
}

void height_map::hold(int height, float row) noexcept { lines_[count_++] = {height, row}; }

float height_map::pixels(int height) const noexcept {
    const auto exact = [&](int units) { return static_cast<float>(units) * scale_; };
    if (count_ == 0)
        return exact(height);
    const auto lines = std::span{lines_}.first(count_);
    const auto next = std::ranges::lower_bound(lines, height, {}, &held_line::height);
    if (next == lines.begin())
        return next->row - exact(next->height - height);
    const held_line& below = *std::prev(next);
    if (next == lines.end())
        return below.row + exact(height - below.height);
    const float part = static_cast<float>(height - below.height) / static_cast<float>(next->height - below.height);
    return below.row + part * (next->row - below.row);
}

height_fit::height_fit(const letter_lines& lines, float scale, float growth) noexcept
    : scale_(scale), growth_(growth * scale) {
    if (lines.count == 0)
        return;
    const float rows = static_cast<float>(lines.height[lines.count - 1]) * scale;
    const bool small_text = rows >= 1 && rows <= most_rows;
    if (!small_text && growth == 0)
        return;
    lines_ = lines;
    size_t small = lines.count;
    for (size_t line = 0; line < lines.count; ++line) {
        rows_[line] = static_cast<float>(lines.height[line]) * scale;
        if (!small_text)
            continue;
        rows_[line] = whole_rows(rows_[line]);
        if (lines.height[line] > 0)
            small = std::min(small, line);
        // The dots of an umlaut need a row, and another one that parts them from the letter.
        if (line > small && static_cast<float>(lines.height[line] - lines.height[small]) * scale >= 1.5F)
            rows_[line] = std::max(rows_[line], rows_[small] + 2);
    }
}

height_map height_fit::map(std::span<const int> ends) const noexcept {
    height_map result{scale_};
    for (size_t line = 0; line < lines_.count; ++line) {
        const int height = lines_.height[line];
        const auto on_line = [&](int end) { return std::abs(end - height) <= lines_.reach; };
        const bool ends_here = std::ranges::any_of(ends, on_line);
        if (height == 0 || ends_here)
            result.hold(height, rows_[line] + (ends_here ? (height > 0 ? -growth_ : growth_) : 0));
    }
    return result;
}

} // namespace khaoz::render::text
