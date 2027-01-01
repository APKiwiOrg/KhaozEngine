#pragma once

#include "folder_squares.hpp"

#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// What a window takes out of a square, in the order of the digests in section 7 of the format. The last one is the
/// digest of what reaches into it.
enum class square_part : std::uint8_t { ground, solid, water, rooms, looks, plants, paint, lights, game, reach };

class square_parts {
  public:
    constexpr square_parts() noexcept = default;
    constexpr square_parts(square_part part) noexcept // An answer names one part as well as many.
        : bits_(static_cast<std::uint16_t>(1U << static_cast<unsigned>(part))) {}

    [[nodiscard]] constexpr square_parts operator|(square_parts other) const noexcept {
        square_parts both;
        both.bits_ = static_cast<std::uint16_t>(bits_ | other.bits_);
        return both;
    }
    [[nodiscard]] constexpr bool has(square_part part) const noexcept {
        return (bits_ & square_parts(part).bits_) != 0;
    }
    bool operator==(const square_parts&) const = default;

  private:
    std::uint16_t bits_ = 0;
};

/// The exact bytes that a page has for a name.
[[nodiscard]] std::string page_text(std::string_view name);

struct square_read {
    square_place place;
    square_parts parts;

    bool operator==(const square_read&) const = default;
};

/// A rectangle in which a window has looked for squares. One without a row in its region counts as well, because a
/// square that comes in later changes the window.
struct asked_squares {
    square_window window;
    square_parts parts;
};

/// The way of one window to the squares of its map, and the only one. It notes each square that it hands out with what
/// is taken from it, also a square that is empty or damaged, because a change of either one changes the window.
class folder_reading {
  public:
    /// Both outlive this. The budget keeps the charge for the list.
    folder_reading(folder_squares& squares, folder_budget& budget) noexcept : squares_(squares), budget_(budget) {}
    folder_reading(const folder_reading&) = delete;
    folder_reading& operator=(const folder_reading&) = delete;
    ~folder_reading() { budget_.release(charged_); }

    [[nodiscard]] const square_store* store() const noexcept { return squares_.store(); }
    [[nodiscard]] bool finished() const noexcept { return finished_; }
    [[nodiscard]] square_state state(square_place square) const noexcept { return squares_.state(square); }
    /// The square for these parts. Nothing when it is empty, and nothing is noted while nobody has loaded it. Throws
    /// budget_exceeded, and folder_refused for a damaged square.
    [[nodiscard]] const loaded_square* take(square_place square, square_parts parts);
    /// Notes that a window looks for these parts in every square of a rectangle. Throws budget_exceeded.
    void look(const square_window& window, square_parts parts);
    /// Whether the rows that lead to other squares have been read for this one.
    [[nodiscard]] bool reach_read(square_place square) const noexcept;
    /// Keeps the reach rows that this window asked for.
    void keep_reach();

    /// What reaches into a square. Nothing when no page says anything about it.
    [[nodiscard]] std::span<const reach_entry> reaching(square_place square);
    /// The square to which a row of any square leads for a name that it uses, when this window has read such a row. The
    /// name is the exact bytes of the page.
    [[nodiscard]] std::optional<square_place> led_to(thing_kind kind, std::string_view id) const noexcept;
    /// The row that a building or an object of another square has in any square that this window has read. All its rows
    /// have the same box.
    [[nodiscard]] const reach_entry* reaching_from(square_place owner, thing_kind kind,
                                                   std::string_view id) const noexcept;
    /// The owners and masks of other squares that keep plants out of this one. Nothing when no page says anything.
    [[nodiscard]] std::span<const plant_entry> plants_of(square_place square);
    /// Who leads back to the things of a square. Nothing when no page says anything about it.
    [[nodiscard]] std::span<const back_entry> backs_of(square_place square);
    /// The page of a region, which says which squares there are. Nothing before it has been read.
    [[nodiscard]] const loaded_region* region(square_place region) const noexcept { return squares_.region(region); }

    /// Every square that was handed out, by z and then x.
    [[nodiscard]] std::span<const square_read> read() const noexcept { return read_; }
    /// Every rectangle that was searched, without those that lie in another one.
    [[nodiscard]] std::span<const asked_squares> searched() const noexcept { return asked_; }

  private:
    void note(square_place square, square_parts parts);
    void charge(std::uint64_t bytes);

    folder_squares& squares_;
    folder_budget& budget_;
    std::uint64_t charged_ = 0;
    std::vector<square_read> read_;
    std::vector<asked_squares> asked_;
    bool finished_ = false;
};

} // namespace khaoz::worlddata::map
