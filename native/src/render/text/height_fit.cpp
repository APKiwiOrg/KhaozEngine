#include "height_fit.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <iterator>

namespace khaoz::render::text {
namespace {

// Browsers fit the heights of letters up to this size in pixels.
constexpr float browser_size = 18;
constexpr float browser_growth = 0.0106F;
// A letter with more rows than this grows into its exact shape. One soft row is then too little of it to look soft.
constexpr float most_rows = 32;

float pixels_of(int height, float scale) { return static_cast<float>(height) * scale; }

// The dots of an umlaut need a row, and another one that parts them from the letter.
float over_small(float row, float small_row, float distance) {
    return distance >= 1.5F ? std::max(row, small_row + 2) : row;
}

template <class Row> height_map held_lines(const letter_lines& font, int small, const Row& row, float scale) {
    height_map result{scale};
    if (font.descender < -font.reach)
        result.hold(font.descender, row(font.descender));
    result.hold(0, 0);
    // Leaves out a line that round letters could not tell from the one before it.
    const auto add = [&](int height) {
        const auto below = result.lines().back();
        if (height - below.height > font.reach)
            result.hold(height, std::max(row(height), below.row));
    };
    // In many fonts the figures end between small letters and capitals.
    std::array higher{font.figure, font.capital, font.ascender};
    std::ranges::sort(higher);
    add(small);
    std::ranges::for_each(higher, add);
    return result;
}

height_map exact_lines(const letter_lines& font, float scale) {
    return held_lines(font, font.flat_small, [&](int height) { return pixels_of(height, scale); }, scale);
}

float nearest_row(float row) { return std::floor(row + 0.5F); }

// The round small letters and the capitals stand on whole rows, and what ends elsewhere above moves with the capitals.
height_map browser_lines(const letter_lines& font, float scale) {
    // Browsers thicken a letter by this part of the size before they fit it.
    const float thicker = browser_growth * static_cast<float>(font.em) * scale;
    const float exact_small = pixels_of(font.round_small, scale) + thicker;
    const float exact_capital = pixels_of(font.capital, scale) + thicker;
    const float small = std::floor(exact_small + 0.625F);
    // The capitals are stretched like the small letters only when that ends near a whole row.
    const float stretched = exact_capital * small / exact_small;
    const bool follows = std::abs(stretched - nearest_row(stretched)) <= 0.2F;
    const float capital = over_small(nearest_row(follows ? stretched : exact_capital), small,
                                     pixels_of(font.capital - font.flat_small, scale));
    const auto row = [&](int height) {
        if (height < 0)
            return pixels_of(height, scale);
        return height == font.round_small ? small : capital + pixels_of(height - font.capital, scale);
    };
    return held_lines(font, font.round_small, row, scale);
}

// Every line stands on a whole row.
height_map whole_lines(const letter_lines& font, float scale) {
    // No size has fewer rows than a smaller one.
    const height_map least = browser_lines(font, browser_size / static_cast<float>(font.em));
    const float size = static_cast<float>(font.em) * scale;
    // Reach full growth at 20 pixels without raising a new row at the browser fitting boundary.
    const float thicker = browser_growth * size * std::min(1.0F, (size - browser_size) * 0.5F);
    const auto nearest = [&](int height) {
        return std::max(std::floor(pixels_of(height, scale) + thicker + 0.625F), nearest_row(least.pixels(height)));
    };
    const auto row = [&](int height) {
        if (height < 0)
            return nearest_row(pixels_of(height, scale));
        return over_small(nearest(height), nearest(font.flat_small), pixels_of(height - font.flat_small, scale));
    };
    return held_lines(font, font.flat_small, row, scale);
}

height_map row_lines(const letter_lines& font, float scale) {
    // The size times the scale of the display is seldom exact.
    const bool browser = static_cast<float>(font.em) * scale <= browser_size * 1.0001F;
    return browser ? browser_lines(font, scale) : whole_lines(font, scale);
}

// Holds the rows of the largest fitted size until the letter itself has grown to them.
height_map outgrown_lines(const letter_lines& font, const height_map& fitted, float scale) {
    const auto row = [&](int height) {
        const float exact = pixels_of(height, scale);
        const float held = fitted.pixels(height);
        return height < 0 ? std::min(exact, held) : std::max(exact, held);
    };
    return held_lines(font, font.flat_small, row, scale);
}

height_map fitted_lines(const letter_lines& font, float scale, bool grows) {
    const int tallest = std::max({font.flat_small, font.figure, font.capital, font.ascender});
    const float rows = pixels_of(tallest, scale);
    if (font.flat_small == 0)
        return height_map{scale};
    if (rows < 1)
        return grows ? exact_lines(font, scale) : height_map{scale};
    if (rows <= most_rows)
        return row_lines(font, scale);
    const height_map held = outgrown_lines(font, row_lines(font, most_rows / static_cast<float>(tallest)), scale);
    const bool exact =
        std::ranges::all_of(held.lines(), [&](const auto& line) { return line.row == pixels_of(line.height, scale); });
    return exact && !grows ? height_map{scale} : held;
}

} // namespace

void height_map::hold(int height, float row) noexcept { lines_[count_++] = {height, row}; }

float height_map::pixels(int height) const noexcept {
    if (count_ == 0)
        return pixels_of(height, scale_);
    const auto next = std::ranges::lower_bound(lines(), height, {}, &held_line::height);
    if (next == lines().begin())
        return next->row - pixels_of(next->height - height, scale_);
    const held_line& below = *std::prev(next);
    if (next == lines().end())
        return below.row + pixels_of(height - below.height, scale_);
    const float part = static_cast<float>(height - below.height) / static_cast<float>(next->height - below.height);
    return below.row + part * (next->row - below.row);
}

height_fit::height_fit(const letter_lines& font, float scale, float growth) noexcept
    : lines_(fitted_lines(font, scale, growth != 0)), reach_(font.reach), growth_(growth * scale) {}

float height_fit::farthest() const noexcept {
    float result = 0;
    for (const auto& line : lines_.lines())
        result = std::max(result, std::abs(line.row - pixels_of(line.height, scale())));
    return result;
}

height_map height_fit::map(std::span<const int> ends) const noexcept {
    height_map result{scale()};
    for (const auto& [height, row] : lines_.lines()) {
        const auto on_line = [&](int end) { return std::abs(end - height) <= reach_; };
        const bool ends_here = std::ranges::any_of(ends, on_line);
        if (height == 0 || ends_here)
            result.hold(height, row + (ends_here ? (height > 0 ? -growth_ : growth_) : 0));
    }
    return result;
}

} // namespace khaoz::render::text
