#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint64_t field_key = 42;
constexpr std::array<uint8_t, 16> spans{0x00, 0x01, 0x10, 0x02, 0,    0,    0,    0,
                                        0xff, 0xfe, 0xff, 0xff, 0x7f, 0x03, 0x80, 0x04};

khaoz_assets_interior_field_desc field_request(uint64_t key = field_key) {
    return {
        sizeof(khaoz_assets_interior_field_desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, key, spans.data(), sizeof(spans), 2};
}

} // namespace

TEST_SUITE("RenderAssets") {
    TEST_CASE("AFieldIsFoundByItsKeyWhilePublishedAndKeepsItsTexelsUntilItsRelease") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto& store = resolve(scene.renderer).assets.interior_fields();
            const auto lookup = store.lookup();
            khaoz_render_resource_token first{}, second{};
            khaoz_render_refusal refusal{};
            using bounds = std::array<uint64_t, 2>;
            const auto refuses = [&](auto edit, khaoz_assets_field field) {
                auto desc = field_request();
                edit(desc);
                refusal = {};
                CHECK(khaoz_assets_interior_field_create(scene.renderer, &desc, &first, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(first == 0);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_INTERIOR_FIELD);
                CHECK(refusal.block_index == field);
                return bounds{refusal.expected, refusal.actual};
            };
            constexpr uint64_t widest = KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE;
            CHECK(refuses([](auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            CHECK(refuses([](auto& desc) { desc.cells = 0; }, KHAOZ_ASSETS_WIDTH) == bounds{1, 0});
            CHECK(refuses([](auto& desc) { desc.cells = widest + 1; }, KHAOZ_ASSETS_WIDTH) ==
                  bounds{widest, widest + 1});
            CHECK(refuses([](auto& desc) { desc.pixels = nullptr; }, KHAOZ_ASSETS_PIXELS) == bounds{1, 0});
            CHECK(refuses([](auto& desc) { desc.pixel_bytes -= 4; }, KHAOZ_ASSETS_PIXEL_BYTES) == bounds{16, 12});
            CHECK(lookup(field_key).token == 0);

            const auto desc = field_request();
            ok(khaoz_assets_interior_field_create(scene.renderer, &desc, &first, nullptr));
            CHECK(lookup(field_key).token == first);
            CHECK(lookup(field_key).cells == 2);
            CHECK(lookup(field_key + 1).token == 0);
            CHECK(khaoz_assets_interior_field_create(scene.renderer, &desc, &second, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(second == 0);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == field_key);

            ok(khaoz_assets_interior_field_unpublish(scene.renderer, first, nullptr));
            CHECK(lookup(field_key).token == 0);
            auto read = spans;
            read.fill(0);
            ok(khaoz_assets_interior_field_read(scene.renderer, first, read.data(), sizeof(read), nullptr));
            CHECK(read == spans);
            CHECK(khaoz_assets_interior_field_read(scene.renderer, first, read.data(), sizeof(read) - 4, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.expected == sizeof(spans));

            ok(khaoz_assets_interior_field_create(scene.renderer, &desc, &second, nullptr));
            ok(khaoz_assets_release(scene.renderer, first, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_INTERIOR_FIELD, first);
            CHECK(store.texels(first).id() == 0);
            CHECK(store.texels(second).id() != 0);
            CHECK(lookup(field_key).token == second);
            ok(khaoz_assets_release(scene.renderer, second, nullptr));
            CHECK(lookup(field_key).token == 0);
        }
        device.verify_and_close();
    }
}
