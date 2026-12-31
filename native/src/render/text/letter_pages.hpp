#pragma once

#include "font.hpp"

#include "render/gfx/device.hpp"

#include <array>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <unordered_map>
#include <vector>

namespace khaoz::render::text {

// A font at one size. The scales are device pixels in one font unit, the others are the ones of letter_shape.
struct letter_size {
    khaoz_text_font_token font;
    float scale_x;
    float scale_y;
    float growth;
    float outline;
    float blur;
    bool exact_heights{};

    auto operator<=>(const letter_size&) const = default;
};

// A letter on its page, and its upper left corner from the whole pixel of the pen on the baseline.
struct placed_letter {
    uint32_t page{};
    uint32_t generation{};
    uint32_t x{};
    uint32_t y{};
    letter_box box{};
};

struct page_use {
    uint64_t bytes;
    uint32_t pages;
    uint32_t over_limit;
};

// Keeps the drawn letters in textures of one byte a pixel. No place of a page is written twice: a page that was idle
// goes back as a whole, and the frames that still show it hold its texture.
class letter_pages {
  public:
    static constexpr uint32_t page_extent = 1024;
    static constexpr uint32_t page_limit = 16;
    static constexpr uint32_t shifts = 4;

    class letters {
      public:
        letters(std::shared_ptr<const font> face, const letter_size& size) noexcept
            : face_(std::move(face)), size_(size),
              heights_(size.exact_heights ? letter_lines{} : face_->lines(), size.scale_y, size.growth) {}

        // Covers the letter, and is cheap enough for one that does not show.
        [[nodiscard]] letter_box rough_box(glyph shape, uint32_t quarter) const {
            return face_->outlines().rough_box(drawn(shape, quarter));
        }

      private:
        friend class letter_pages;

        [[nodiscard]] letter_shape drawn(glyph shape, uint32_t quarter) const noexcept {
            return {.index = shape.index,
                    .scale_x = size_.scale_x,
                    .heights = heights_,
                    .shift = static_cast<float>(quarter) / shifts,
                    .growth = size_.growth,
                    .outline = size_.outline,
                    .blur = size_.blur};
        }

        std::shared_ptr<const font> face_;
        letter_size size_;
        height_fit heights_;
        std::unordered_map<uint32_t, placed_letter> places_;
        uint64_t last_use_{};
    };

    [[nodiscard]] letters& open(const letter_size& size, const std::shared_ptr<const font>& face);
    // The letter if it is on a page, which then stays for this recording.
    [[nodiscard]] const placed_letter* find(const letters& from, glyph shape, uint32_t quarter);
    [[nodiscard]] const placed_letter& add(letters& to, glyph shape, uint32_t quarter);

    // Ends a call into the given recording: old pages go back, and the pages above the limit that no longer matter.
    void retire(uint64_t recording);
    using texture_factory = std::function<gfx::owned_handle<gfx::object_kind::texture>(const gfx::texture_desc&)>;
    void upload(const gfx::device& device, const texture_factory& create = {});
    [[nodiscard]] gfx::texture_handle picture(uint32_t page) const { return pages_[page].picture.borrow(); }
    [[nodiscard]] page_use use() const noexcept;
    void abandon() noexcept;

  private:
    struct shelf {
        uint32_t y;
        uint32_t height;
        uint32_t end;
    };

    struct page {
        gfx::owned_handle<gfx::object_kind::texture> picture;
        std::vector<shelf> shelves;
        uint32_t extent{};
        uint32_t generation{};
        uint64_t last_use{};

        [[nodiscard]] bool open() const noexcept { return extent != 0; }
        [[nodiscard]] uint32_t bottom() const noexcept {
            return shelves.empty() ? 0 : shelves.back().y + shelves.back().height;
        }
    };

    struct fresh_letter {
        placed_letter place;
        size_t first_pixel;
    };

    [[nodiscard]] placed_letter reserve(const letter_box& box);
    [[nodiscard]] std::optional<placed_letter> place_on_shelf(uint32_t width, uint32_t height);
    [[nodiscard]] uint32_t open_page(uint32_t extent);
    [[nodiscard]] uint32_t open_pages() const noexcept;
    void close(page& entry);
    // The page above all others that a new letter may push out.
    [[nodiscard]] page* oldest_idle();
    void upload_shelf(const gfx::device& device, std::span<const fresh_letter> letters, const texture_factory& create);

    std::vector<page> pages_;
    std::map<letter_size, letters> sizes_;
    std::vector<fresh_letter> fresh_;
    std::vector<uint8_t> fresh_pixels_;
    std::vector<uint8_t> strip_;
    uint64_t recording_{};
};

} // namespace khaoz::render::text
