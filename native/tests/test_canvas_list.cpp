#include "canvas_test_list.hpp"
#include "render/canvas/canvas_rows.hpp"

#include <algorithm>
#include <array>
#include <thread>
#include <utility>

namespace {

using khaoz::test::canvas::owned_list;

khaoz_canvas_row numbered(uint32_t number) {
    khaoz_canvas_row row{};
    row.kind = KHAOZ_CANVAS_BOX;
    row.data = number;
    return row;
}

TEST_SUITE("CanvasList") {
    TEST_CASE("A full list grows, keeps what was written and stays at its address") {
        const owned_list list;
        const auto* const address = list.arrays;
        CHECK(list.arrays->size == sizeof(khaoz_canvas_list));
        CHECK(list.arrays->version == KHAOZ_CANVAS_LIST_VERSION);
        REQUIRE(list.reserve({.rows = 1, .fills = 1, .texts = 1, .units = 1}) == KHAOZ_OK);
        const auto room = list.arrays->row_room;
        REQUIRE(room >= 1);
        while (list.arrays->row_count < room)
            list.add(numbered(list.arrays->row_count));
        list.arrays->fills[0] = {.kind = KHAOZ_CANVAS_FILL_RADIAL};
        list.arrays->fill_count = 1;
        list.arrays->texts[0] = {.font = 7, .style = {}, .start = 0, .unit_count = 1};
        list.arrays->text_count = 1;
        list.arrays->units[0] = u'H';
        list.arrays->unit_count = 1;

        list.add(numbered(room));
        REQUIRE(list.reserve({.fills = 1000, .texts = 1000, .units = 1000}) == KHAOZ_OK);

        CHECK(list.arrays == address);
        CHECK(list.arrays->row_room > room);
        CHECK(std::min({list.arrays->fill_room, list.arrays->text_room, list.arrays->unit_room}) >= 1000);
        REQUIRE(list.arrays->row_count == room + 1);
        for (uint32_t row = 0; row <= room; ++row)
            CHECK(list.arrays->rows[row].data == row);
        CHECK(list.arrays->fills[0].kind == KHAOZ_CANVAS_FILL_RADIAL);
        CHECK(list.arrays->texts[0].font == 7);
        CHECK(list.arrays->units[0] == u'H');
    }

    TEST_CASE("Room that is there already moves nothing") {
        const owned_list list;
        list.add(numbered(1));
        const auto before = *list.arrays;
        REQUIRE(list.reserve({.rows = before.row_room}) == KHAOZ_OK);
        CHECK(list.arrays->rows == before.rows);
        CHECK(list.arrays->row_room == before.row_room);
    }

    TEST_CASE("A cleared list is empty, keeps its room and counts pictures from one again") {
        const owned_list list;
        list.add(numbered(1));
        REQUIRE(list.reserve({.fills = 1, .texts = 1, .units = 1}) == KHAOZ_OK);
        list.arrays->fill_count = list.arrays->text_count = list.arrays->unit_count = 1;
        CHECK(list.picture(21) == 1);
        CHECK(list.picture(22) == 2);
        const auto before = *list.arrays;

        list.clear();

        CHECK(list.arrays->row_count == 0);
        CHECK(list.arrays->fill_count == 0);
        CHECK(list.arrays->text_count == 0);
        CHECK(list.arrays->unit_count == 0);
        CHECK(list.arrays->picture_count == 0);
        CHECK(list.arrays->rows == before.rows);
        CHECK(list.arrays->row_room == before.row_room);
        CHECK(list.picture(22) == 1);
        CHECK(list.arrays->pictures[0].texture == 22);
    }

    TEST_CASE("A texture with its sampler has one number however many others there are") {
        const owned_list list;
        constexpr uint32_t textures = 500;
        for (uint32_t texture = 0; texture < textures; ++texture) {
            REQUIRE(list.picture(texture, KHAOZ_CANVAS_POINT) == 2 * texture + 1);
            REQUIRE(list.picture(texture, KHAOZ_CANVAS_LINEAR) == 2 * texture + 2);
        }
        for (uint32_t texture = 0; texture < textures; ++texture) {
            CHECK(list.picture(texture, KHAOZ_CANVAS_LINEAR) == 2 * texture + 2);
            CHECK(list.picture(texture, KHAOZ_CANVAS_POINT) == 2 * texture + 1);
            CHECK(list.arrays->pictures[2 * texture + 1].texture == texture);
            CHECK(list.arrays->pictures[2 * texture + 1].sampler == KHAOZ_CANVAS_LINEAR);
        }
        CHECK(list.arrays->picture_count == 2 * textures);
    }

    TEST_CASE("A count above the room is refused before anything is read") {
        khaoz::render::canvas::row_list list;
        khaoz_canvas_list_room room{};
        room.rows = room.fills = room.texts = room.units = 1;
        list.reserve(room);
        static_cast<void>(list.picture({5, KHAOZ_CANVAS_POINT, 0}));
        auto& arrays = *list.arrays();
        const auto refused = [&](uint32_t& count, uint32_t wrong) {
            const auto right = std::exchange(count, wrong);
            CHECK_THROWS_AS(static_cast<void>(list.read()), khaoz::render::canvas::input_failure);
            count = right;
            CHECK_NOTHROW(static_cast<void>(list.read()));
        };
        refused(arrays.row_count, arrays.row_room + 1);
        refused(arrays.fill_count, arrays.fill_room + 1);
        refused(arrays.text_count, arrays.text_room + 1);
        refused(arrays.unit_count, arrays.unit_room + 1);
        refused(arrays.picture_count, arrays.picture_room + 1);
        refused(arrays.picture_count, 2);

        const auto rows = arrays.row_room;
        arrays.row_room = arrays.row_count = 10 * rows;
        CHECK_THROWS_AS(static_cast<void>(list.read()), khaoz::render::canvas::input_failure);
        room.rows = 20 * rows;
        CHECK_THROWS_AS(list.reserve(room), khaoz::render::canvas::input_failure);
        arrays.picture_count = 0;
        CHECK_THROWS_AS(static_cast<void>(list.picture({6, KHAOZ_CANVAS_POINT, 0})),
                        khaoz::render::canvas::input_failure);
    }

    TEST_CASE("More entries than one recording takes are refused only when it reads them") {
        khaoz::render::canvas::row_list list;
        khaoz_canvas_list_room room{};
        room.rows = KHAOZ_CANVAS_MAX_ROWS + 1;
        list.reserve(room);
        std::ranges::fill_n(list.arrays()->rows, KHAOZ_CANVAS_MAX_ROWS + 1, khaoz_canvas_row{});
        list.arrays()->row_count = KHAOZ_CANVAS_MAX_ROWS;
        CHECK(list.read().rows.size() == KHAOZ_CANVAS_MAX_ROWS);
        list.arrays()->row_count = KHAOZ_CANVAS_MAX_ROWS + 1;
        CHECK_THROWS_AS(static_cast<void>(list.read()), khaoz::render::canvas::input_failure);
    }

    TEST_CASE("Two lists share nothing, and the end of one leaves the other") {
        const owned_list kept;
        owned_list ended;
        const auto token = ended.token;
        kept.add(numbered(1));
        ended.add(numbered(2));
        ended.add(numbered(3));
        CHECK(kept.picture(31) == 1);
        CHECK(ended.picture(32) == 1);
        ended.destroy();

        CHECK(kept.arrays->row_count == 1);
        CHECK(kept.arrays->rows[0].data == 1);
        CHECK(kept.arrays->pictures[0].texture == 31);
        kept.add(numbered(4));
        khaoz_canvas_refusal refusal{};
        CHECK(khaoz_canvas_list_clear(token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_CANVAS_REASON_LIST);
        CHECK(refusal.row == KHAOZ_CANVAS_NO_ROW);
        CHECK(khaoz_canvas_list_destroy(token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_CANVAS_REASON_LIST);
    }

    TEST_CASE("Another thread can neither change nor end a list") {
        owned_list list;
        list.add(numbered(9));
        khaoz_canvas_list_room room{};
        room.size = sizeof(room);
        room.version = KHAOZ_CANVAS_LIST_VERSION;
        room.rows = 1000;
        const khaoz_canvas_picture picture{1, KHAOZ_CANVAS_POINT, 0};
        uint32_t number{5};
        std::array<khaoz_status, 4> answers{};
        std::array<khaoz_canvas_refusal, 4> refusals{};
        std::thread([&] {
            answers = {khaoz_canvas_list_reserve(list.token, &room, refusals.data()),
                       khaoz_canvas_list_picture(list.token, &picture, &number, &refusals[1]),
                       khaoz_canvas_list_clear(list.token, &refusals[2]),
                       khaoz_canvas_list_destroy(list.token, &refusals[3])};
        }).join();

        for (size_t call = 0; call < answers.size(); ++call) {
            CAPTURE(call);
            CHECK(answers[call] == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusals[call].reason == KHAOZ_CANVAS_REASON_THREAD);
        }
        CHECK(number == 0);
        CHECK(list.arrays->row_count == 1);
        CHECK(list.arrays->picture_count == 0);
        list.clear();
        CHECK(list.arrays->row_count == 0);
    }

    TEST_CASE("A call of another form is refused and names the descriptor") {
        const owned_list list;
        khaoz_canvas_refusal refusal{};
        khaoz_canvas_list_token token{5};
        khaoz_canvas_list_room room{};
        room.size = sizeof(room);
        room.version = KHAOZ_CANVAS_LIST_VERSION + 1;
        uint32_t number{};
        const auto refused = [&](khaoz_status status) {
            CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_CANVAS_REASON_DESCRIPTOR);
        };
        refused(khaoz_canvas_list_create(&token, nullptr, &refusal));
        CHECK(token == 0);
        refused(khaoz_canvas_list_reserve(list.token, &room, &refusal));
        room.version = KHAOZ_CANVAS_LIST_VERSION;
        room.size = 4;
        refused(khaoz_canvas_list_reserve(list.token, &room, &refusal));
        refused(khaoz_canvas_list_reserve(list.token, nullptr, &refusal));
        refused(khaoz_canvas_list_picture(list.token, nullptr, &number, &refusal));
    }
}

} // namespace
