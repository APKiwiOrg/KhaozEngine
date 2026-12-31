#include "render/text/font_registry.hpp"
#include "render/text/letter_pages.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <memory>
#include <string_view>
#include <tuple>
#include <vector>

namespace {

namespace text = khaoz::render::text;
using khaoz::test::text::open_font;
using khaoz::test::text::shipped_file;
using text::letter_pages;

constexpr std::u32string_view alphabet = U"ABCDEFGHIJKLMNOPQRSTUVWXYZ";

// Letters so large that only a few of them fit on a page.
struct large_text {
    std::shared_ptr<const text::font> face;
    letter_pages pages;

    explicit large_text(const open_font& font) : face(text::fonts().get(font.token())) {}

    letter_pages::letters& letters(float outline = 0, float blur = 0) {
        const float scale = face->scale(500);
        return pages.open({1, scale, scale, 0, outline / scale, blur / scale}, face);
    }
    void add(letter_pages::letters& to, char32_t code) {
        for (uint32_t quarter = 0; quarter < letter_pages::shifts; ++quarter)
            if (!pages.find(to, face->find(code), quarter))
                static_cast<void>(pages.add(to, face->find(code), quarter));
    }
    [[nodiscard]] const text::placed_letter* find(const letter_pages::letters& from, char32_t code) {
        return pages.find(from, face->find(code), 0);
    }
};

} // namespace

TEST_SUITE("TextPages") {
    TEST_CASE("Idle sizes release their font after the page lifetime") {
        auto face = std::make_shared<const text::font>(shipped_file());
        const std::weak_ptr<const text::font> cached = face;
        const float scale = face->scale(20);
        letter_pages pages;
        pages.retire(1);
        static_cast<void>(pages.open({1, scale, scale, 0, 0, 0}, face));
        face.reset();
        pages.retire(241);
        CHECK_FALSE(cached.expired());
        pages.retire(242);
        CHECK(cached.expired());
    }

    TEST_CASE("A letter larger than one shelf page gets a page that can hold it") {
        const auto face = std::make_shared<const text::font>(shipped_file());
        const float scale = face->scale(1600);
        letter_pages pages;
        auto& letters = pages.open({1, scale, scale, 0, 0, 0}, face);
        const auto place = pages.add(letters, face->find(U'W'), 0);
        const auto width = static_cast<uint64_t>(place.box.width());
        REQUIRE(width > letter_pages::page_extent);
        CHECK(pages.use().bytes >= width * width);
    }

    TEST_CASE("A frame gets more pages than the pool holds and gives them back later") {
        const open_font font{shipped_file()};
        large_text large{font};
        large.pages.retire(1);
        for (const char32_t code : alphabet)
            large.add(large.letters(), code);
        const auto plain = large.pages.use();
        // An outline and a shadow take room like every other letter.
        for (const char32_t code : alphabet)
            large.add(large.letters(2, 6), code);
        const auto all = large.pages.use();
        CHECK(plain.pages > 10);
        CHECK(all.pages >= 2 * plain.pages);
        CHECK(all.pages > letter_pages::page_limit);
        CHECK(all.over_limit == all.pages - letter_pages::page_limit);
        CHECK(all.bytes == uint64_t{all.pages} * letter_pages::page_extent * letter_pages::page_extent);
        std::vector<std::tuple<uint32_t, uint32_t, uint32_t>> places;
        for (const char32_t code : alphabet) {
            const auto* place = large.find(large.letters(), code);
            REQUIRE(place != nullptr);
            places.emplace_back(place->page, place->x, place->y);
        }
        std::ranges::sort(places);
        CHECK(std::ranges::adjacent_find(places) == places.end());

        // The frames of the moment keep what they had, in case that they draw it again.
        uint64_t recording = 1;
        const auto next_frame = [&] {
            large.pages.retire(++recording);
            REQUIRE(large.find(large.letters(), U'A') != nullptr);
        };
        for (int frame = 0; frame < 4; ++frame)
            next_frame();
        CHECK(large.pages.use().pages == all.pages);
        for (int frame = 0; frame < 10; ++frame)
            next_frame();
        CHECK(large.pages.use().pages == letter_pages::page_limit);
        CHECK(large.pages.use().over_limit == 0);
        for (int frame = 0; frame < 250; ++frame)
            next_frame();
        CHECK(large.pages.use().pages == 1);
        CHECK(large.find(large.letters(), U'Z') == nullptr);
    }

    TEST_CASE("At the limit the page that waited longest makes room") {
        const open_font font{shipped_file()};
        large_text large{font};
        auto& letters = large.letters();
        large.pages.retire(1);
        char32_t kept = 0;
        for (const char32_t code : std::u32string_view{U"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"}) {
            if (large.pages.use().pages == letter_pages::page_limit)
                break;
            large.add(letters, code);
            kept = code;
        }
        REQUIRE(large.pages.use().pages == letter_pages::page_limit);
        const auto waits = [&](char32_t code, uint64_t until) {
            for (uint64_t recording = until - 12; recording <= until; ++recording) {
                large.pages.retire(recording);
                REQUIRE(large.find(letters, code) != nullptr);
            }
        };
        // Of the pages that wait, the one of the "A" was used last.
        waits(U'A', 14);
        waits(kept, 40);
        for (const char32_t code : std::u32string_view{U"0123456789"})
            large.add(letters, code);
        CHECK(large.pages.use().pages == letter_pages::page_limit);
        CHECK(large.find(letters, U'E') == nullptr);
        CHECK(large.find(letters, U'A') != nullptr);
        CHECK(large.find(letters, kept) != nullptr);
    }
}
