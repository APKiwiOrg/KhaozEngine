#pragma once

#include <array>
#include <cstddef>
#include <span>

namespace khaoz::render::text {

// The heights in font units at which the letters of a font end. One that the font does not have is zero.
struct letter_lines {
    int em{};
    int descender{};
    // An "x" ends flat and an "o" a little higher.
    int flat_small{};
    int round_small{};
    int figure{};
    int capital{};
    int ascender{};
    // How far a letter may end from its line.
    int reach{};
};

// Turns the heights of one letter into pixels. A height between two lines moves in proportion, one outside moves with
// the nearest line, so that a round letter still reaches a little over it.
class height_map {
  public:
    struct held_line {
        int height;
        float row;
    };

    explicit height_map(float scale) noexcept : scale_(scale) {}

    // The lines come from the lowest up.
    void hold(int height, float row) noexcept;
    [[nodiscard]] float pixels(int height) const noexcept;
    [[nodiscard]] std::span<const held_line> lines() const noexcept { return std::span{lines_}.first(count_); }
    [[nodiscard]] float scale() const noexcept { return scale_; }

  private:
    std::array<held_line, 6> lines_{};
    size_t count_{};
    float scale_;
};

// Puts the lines of a font at one small size on whole pixels. The baseline stays.
class height_fit {
  public:
    // The scale is pixels in one font unit. Without small letters nothing is fitted. A letter that grows by a number of
    // font units on every side afterwards ends on the same rows as one that does not.
    height_fit(const letter_lines& font, float scale, float growth = 0) noexcept;

    [[nodiscard]] bool active() const noexcept { return !lines_.lines().empty(); }
    [[nodiscard]] float scale() const noexcept { return lines_.scale(); }
    // The most pixels by which a height moves.
    [[nodiscard]] float farthest() const noexcept;
    // Holds only the lines on which the outline of the letter ends. A capital has nothing at the height of small
    // letters, and would be bent there.
    [[nodiscard]] height_map map(std::span<const int> ends) const noexcept;

  private:
    height_map lines_;
    int reach_;
    float growth_;
};

} // namespace khaoz::render::text
