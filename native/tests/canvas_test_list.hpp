#pragma once

#include "khaoz/khaoz_canvas.h"

#include <doctest/doctest.h>

namespace khaoz::test::canvas {

struct owned_list {
    khaoz_canvas_list_token token{};
    khaoz_canvas_list* arrays{};

    owned_list() { REQUIRE(khaoz_canvas_list_create(&token, &arrays, nullptr) == KHAOZ_OK); }
    owned_list(const owned_list&) = delete;
    owned_list& operator=(const owned_list&) = delete;
    ~owned_list() { destroy(); }

    void destroy() {
        if (token != 0)
            khaoz_canvas_list_destroy(token, nullptr);
        token = 0;
        arrays = nullptr;
    }

    [[nodiscard]] khaoz_status reserve(khaoz_canvas_list_room room, khaoz_canvas_refusal* refusal = nullptr) const {
        room.size = sizeof(room);
        room.version = KHAOZ_CANVAS_LIST_VERSION;
        return khaoz_canvas_list_reserve(token, &room, refusal);
    }

    khaoz_canvas_row& add(const khaoz_canvas_row& row) const {
        if (arrays->row_count == arrays->row_room)
            REQUIRE(reserve({.rows = arrays->row_count + 1}) == KHAOZ_OK);
        return arrays->rows[arrays->row_count++] = row;
    }

    [[nodiscard]] uint32_t picture(khaoz_gpu_handle texture, uint32_t sampler = KHAOZ_CANVAS_POINT) const {
        const khaoz_canvas_picture wanted{texture, sampler, 0};
        uint32_t number{};
        REQUIRE(khaoz_canvas_list_picture(token, &wanted, &number, nullptr) == KHAOZ_OK);
        return number;
    }

    void clear() const { REQUIRE(khaoz_canvas_list_clear(token, nullptr) == KHAOZ_OK); }
};

} // namespace khaoz::test::canvas
