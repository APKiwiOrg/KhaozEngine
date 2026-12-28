#include "render/frame_recording.hpp"
#include "render/gfx/error.hpp"
#include "render/interior_cut_pass.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <span>
#include <utility>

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

khaoz_render_interior_cut window_request() {
    khaoz_render_interior_cut cut{};
    cut.field_key = field_key;
    cut.window_min[0] = -12.5F;
    cut.window_min[1] = 7.25F;
    cut.inverse_cell_size = 4.0F;
    cut.base_height = -3.0F;
    cut.inverse_height_step = 128.0F;
    return cut;
}

constexpr frame_vec4 window_lanes{-12.5F, 7.25F, 4.0F, 96.0F};
constexpr frame_vec4 height_lanes{-3.0F, 128.0F, 0.0F, 0.0F};

constexpr interior_field_lookup one_field{nullptr, [](const void*, uint64_t key) noexcept {
                                              return key == field_key ? interior_field_facts{9, 96}
                                                                      : interior_field_facts{};
                                          }};

std::array<frame_vec4, 2> model_lanes(const packed_frame_images& images) {
    std::array<frame_vec4, 2> lanes{};
    std::ranges::copy(std::span{images.model}.subspan(336, 4), lanes[0].begin());
    std::ranges::copy(std::span{images.model}.subspan(340, 4), lanes[1].begin());
    return lanes;
}

struct cut_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(cut_packet), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(cut_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_INTERIOR_CUT, offsetof(cut_packet, cut), sizeof(cut), 1, sizeof(cut), 0},
        {KHAOZ_RENDER_BLOCK_SILHOUETTES, offsetof(cut_packet, hull), sizeof(hull), 1, sizeof(hull), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_interior_cut cut = window_request();
    khaoz_render_silhouette hull{};
};

// Reads the interior row as a pass outside set 0 does, and refuses the record on request.
class reading_pass final : public recording_pass {
  public:
    explicit reading_pass(gfx::layout_handle layout) : recording_pass(recording_slot::after_opaque), layout_(layout) {}

    [[nodiscard]] pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context&) override {}
    void bind_shared_rows(pass_context& context) override {
        set_ = interior_cut_set(context, "test.interior", layout_);
    }
    void record(record_context& context) override {
        if (refuses)
            context.commands.set_framebuffer({});
    }
    void abandon() noexcept override {}
    [[nodiscard]] gfx::set_handle set() const noexcept { return set_; }

    bool refuses{};

  private:
    gfx::layout_handle layout_;
    gfx::set_handle set_{};
};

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

    TEST_CASE("AFieldReleasedAfterThePreparationTakesItsWindowOutOfTheRecord") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            khaoz_render_resource_token field{};
            const auto desc = field_request();
            ok(khaoz_assets_interior_field_create(scene.renderer, &desc, &field, nullptr));
            cut_packet packet;
            packet.view.display_width = packet.view.internal_width = 8;
            packet.view.display_height = packet.view.internal_height = 8;
            packet.hull.flags = KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;
            khaoz_render_prepare_results prepared{};
            ok(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &prepared, nullptr));
            const auto window = [&](uint32_t kind, std::size_t offset) {
                std::array<float, 512> image{};
                uint32_t size{};
                ok(khaoz_render_copy_packed_image(scene.renderer, image.data(), sizeof(image), &size, kind, nullptr));
                REQUIRE(size >= (offset + 4) * sizeof(float));
                frame_vec4 lanes{};
                std::ranges::copy(std::span{image}.subspan(offset, 4), lanes.begin());
                return lanes;
            };
            const frame_vec4 expected{window_lanes[0], window_lanes[1], window_lanes[2], 2.0F};
            CHECK(window(KHAOZ_RENDER_IMAGE_MODEL_FRAME, 336) == expected);
            CHECK(window(KHAOZ_RENDER_IMAGE_SILHOUETTES, 40) == expected);

            ok(khaoz_assets_release(scene.renderer, field, nullptr));
            khaoz_render_record_results recorded{};
            CHECK(khaoz_render_record(scene.renderer, 0, 0, 0, &recorded, nullptr) != KHAOZ_OK);
            CHECK(window(KHAOZ_RENDER_IMAGE_MODEL_FRAME, 336) == frame_vec4{});
            CHECK(window(KHAOZ_RENDER_IMAGE_SILHOUETTES, 40) == frame_vec4{});
        }
        device.verify_and_close();
    }
}

TEST_SUITE("RenderInteriorCut") {
    TEST_CASE("AWindowOnlyReachesAShaderWithItsField") {
        frame_packet packet;
        packet.interior_cut = window_request();
        packet.interior_fields = one_field;
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        CHECK(frame.images.interior.field == 9);
        CHECK(model_lanes(frame.images) == std::array{window_lanes, height_lanes});

        frame.images.drop_interior_cut();
        CHECK(frame.images.interior.field == 0);
        CHECK(model_lanes(frame.images) == std::array<frame_vec4, 2>{});

        std::array cuts{window_request(), window_request(), window_request()};
        cuts[0].field_key = field_key + 1;
        cuts[1].window_min[1] = std::numeric_limits<float>::quiet_NaN();
        cuts[2].inverse_height_step = std::numeric_limits<float>::infinity();
        for (const auto& cut : cuts) {
            packet.interior_cut = window_request();
            packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            REQUIRE(frame.images.interior.field == 9);
            packet.interior_cut = cut;
            packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            CHECK(frame.images.interior.field == 0);
            CHECK(model_lanes(frame.images) == std::array<frame_vec4, 2>{});
        }
    }
}

TEST_SUITE("RenderRecordingPass") {
    TEST_CASE("TheInteriorRowHoldsTheFieldOfTheLastDeliveredRecord") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& renderer = resolve(scene.renderer);
            const auto list = renderer.gpu.create_commands();
            const auto layout = renderer.gpu.create_layout(
                std::array{gfx::layout_element{gfx::resource_kind::sampled_texture, gfx::shader_stage::fragment},
                           gfx::layout_element{gfx::resource_kind::sampler, gfx::shader_stage::fragment}});
            std::array<khaoz_render_resource_token, 2> fields{};
            for (std::size_t index = 0; index < fields.size(); ++index) {
                const auto desc = field_request(index + 1);
                ok(khaoz_assets_interior_field_create(scene.renderer, &desc, &fields.at(index), nullptr));
            }

            pass_list passes;
            passes.push_back(std::make_unique<interior_cut_pass>());
            const auto& owner = static_cast<const interior_cut_pass&>(*passes.back());
            passes.push_back(std::make_unique<reading_pass>(layout.borrow()));
            auto& reader = static_cast<reading_pass&>(*passes.back());
            const khaoz_render_renderer_desc desc{sizeof(desc),
                                                  KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                                  device.id,
                                                  KHAOZ_GPU_BACKEND_VULKAN,
                                                  1,
                                                  {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                                  KHAOZ_RENDER_NO_DEPTH,
                                                  1,
                                                  0,
                                                  0};
            frame_recording recording{desc, std::move(passes), {}};
            const auto record = [&](khaoz_render_resource_token field) {
                prepared_frame frame;
                frame.view.internal_width = frame.view.internal_height = 6;
                frame.view.display_width = frame.view.display_height = 6;
                frame.images.interior.field = field;
                const gfx::recorder commands{renderer.gpu.borrow(), list.borrow()};
                commands.begin();
                bool delivered = true;
                try {
                    recording.record(renderer, frame, list.borrow(), {});
                } catch (const gfx::error&) {
                    delivered = false;
                }
                commands.end();
                renderer.gpu.submit(list.borrow());
                REQUIRE(renderer.gpu.drain());
                return delivered;
            };
            const auto row = [&] { return renderer.rigid.bindings().shared(interior_cut_pass::row).resource; };
            const auto texels = [&](khaoz_render_resource_token field) {
                return renderer.assets.interior_fields().texels(field).id();
            };
            const auto nothing = renderer.rigid.placeholder(interior_cut_pass::row).id();

            REQUIRE(record(0));
            CHECK(row() == nothing);
            CHECK(owner.version() == 0);
            REQUIRE(record(fields[0]));
            CHECK(row() == texels(fields[0]));
            CHECK(owner.version() == 1);
            const auto first = reader.set().id();
            REQUIRE(record(fields[0]));
            CHECK(reader.set().id() == first);
            CHECK(owner.version() == 1);

            reader.refuses = true;
            CHECK_FALSE(record(fields[1]));
            CHECK(row() == texels(fields[0]));
            CHECK(owner.version() == 1);
            reader.refuses = false;
            REQUIRE(record(fields[1]));
            CHECK(row() == texels(fields[1]));
            CHECK(reader.set().id() != first);
            CHECK(owner.version() == 2);

            ok(khaoz_assets_release(scene.renderer, fields[1], nullptr));
            REQUIRE(record(fields[1]));
            CHECK(row() == nothing);
            CHECK(owner.version() == 3);
        }
        device.verify_and_close();
    }
}
