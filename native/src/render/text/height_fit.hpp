#pragma once

#include <array>
#include <cstddef>
#include <span>

namespace khaoz::render::text {

// The heights in font units at which the letters of a font end, from the lowest up.
struct letter_lines {
    static constexpr size_t most = 6;

    std::array<int, most> height{};
    size_t count{};
    // How far a round letter may end from its line.
    int reach{};

    // Leaves out a line that round letters could not tell from the one before it.
    void add(int line) noexcept;
};

// Turns the heights of one letter into pixels. A height between two lines moves in proportion, one outside moves with
// the nearest line, so that a round letter still reaches a little over it.
class height_map {
  public:
    explicit height_map(float scale) noexcept : scale_(scale) {}

    void hold(int height, float row) noexcept;
    [[nodiscard]] float pixels(int height) const noexcept;

  private:
    struct held_line {
        int height;
        float row;
    };

    std::array<held_line, letter_lines::most> lines_{};
    size_t count_{};
    float scale_;
};

// Puts the lines of a font at one small size on whole pixels. The baseline stays.
class height_fit {
  public:
    // The scale is pixels in one font unit. Without a line nothing is fitted. A letter that grows by a number of font
    // units on every side afterwards ends on the same rows as one that does not.
    height_fit(const letter_lines& lines, float scale, float growth = 0) noexcept;

    [[nodiscard]] bool active() const noexcept { return lines_.count != 0; }
    [[nodiscard]] float scale() const noexcept { return scale_; }
    // Holds only the lines on which the outline of the letter ends. A capital has nothing at the height of small
    // letters, and would be bent there.
    [[nodiscard]] height_map map(std::span<const int> ends) const noexcept;

  private:
    letter_lines lines_;
    std::array<float, letter_lines::most> rows_{};
    float scale_;
    float growth_;
};

} // namespace khaoz::render::text
