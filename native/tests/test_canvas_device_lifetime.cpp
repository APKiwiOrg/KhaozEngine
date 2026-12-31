#if defined(__APPLE__)
#include "gpu_metal_fixture.hpp"
#else
#include "gpu_test_device.hpp"
#endif
#include "gpu/handles.hpp"
#include "render/canvas/canvas_images.hpp"
#include "render/canvas/canvas_state.hpp"
#include "render/gfx/error.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render/text/font_registry.hpp"
#include "render/text/letter_pages.hpp"
#include "text_test_font.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <utility>

namespace {

using namespace khaoz::render::canvas;
namespace gfx = khaoz::render::gfx;

#if defined(__APPLE__)
using canvas_device = khaoz::gpu::test::metal_fixture;
constexpr auto canvas_payload = gfx::payload_kind::msl;
constexpr uint32_t canvas_backend = KHAOZ_GPU_BACKEND_METAL;
khaoz_gpu_handle owner_of(const canvas_device& device) { return device.owner; }
#else
using canvas_device = khaoz::gpu::test::headless;
constexpr auto canvas_payload = gfx::payload_kind::spirv;
constexpr uint32_t canvas_backend = KHAOZ_GPU_BACKEND_VULKAN;
khaoz_gpu_handle owner_of(const canvas_device& device) { return device.id; }
#endif

TEST_SUITE("CanvasLifetime") {
    TEST_CASE("Canvas recording gives its idle letter pages back") {
        const canvas_device device;
        const gfx::device gpu{gfx::device_handle{owner_of(device)}};
        state canvas{gpu, canvas_payload};
        const khaoz::test::text::open_font font{khaoz::test::text::shipped_file()};
        const auto texture =
            gpu.create_texture({48, 32, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target});
        const auto target = gpu.create_framebuffer(std::array{texture.borrow()});
        const auto commands = gpu.create_commands();
        const gfx::recorder record{gpu.borrow(), commands.borrow()};
        const khaoz_canvas_text text{font.token(), {16, 0, 0, 0}, 0, 1};
        const uint16_t letter = 'H';
        khaoz_canvas_row row{};
        row.kind = KHAOZ_CANVAS_TEXT;
        row.data = 1;
        row.color[3] = 1;
        khaoz_canvas_record_desc desc{};
        desc.commands = commands.borrow().id();
        desc.framebuffer = target.borrow().id();
        desc.width = 48;
        desc.height = 32;
        desc.rows = &row;
        desc.row_count = 1;
        desc.text_count = 1;
        desc.texts = &text;
        desc.units = &letter;
        desc.unit_count = 1;
        record.begin();
        khaoz_canvas_result result{};
        try {
            canvas.record(desc, result);
            FAIL_CHECK("Recorded letters without a pipeline program");
        } catch (const input_failure& failure) {
            REQUIRE(failure.reason == KHAOZ_CANVAS_REASON_PROGRAM);
        }
        REQUIRE(result.letter_pages > 0);
        record.end();

        desc.row_count = 0;
        desc.text_count = 0;
        desc.unit_count = 0;
        for (unsigned number = 0; number < 241; ++number) {
            record.begin();
            canvas.record(desc, result);
            record.end();
        }
        CHECK(result.letter_pages == 0);
    }

    TEST_CASE("A refused texture discards the unfinished letter page") {
        const canvas_device device;
        const gfx::device gpu{gfx::device_handle{owner_of(device)}};
        const khaoz::test::text::open_font font{khaoz::test::text::shipped_file()};
        const auto face = khaoz::render::text::fonts().get(font.token());
        const float scale = face->scale(20);
        khaoz::render::text::letter_pages pages;
        auto& letters = pages.open({font.token(), scale, scale, 0, 0, 0}, face);
        const auto shape = face->find(U'A');
        static_cast<void>(pages.add(letters, shape, 0));
        bool release_before_upload = false;
        SUBCASE("Texture creation is refused") {}
        SUBCASE("Upload is refused after the texture is created") { release_before_upload = true; }

        bool refuse = true;
        const auto create = [&](gfx::texture_desc desc) {
            const bool fails = std::exchange(refuse, false);
            if (fails && !release_before_upload)
                desc.width = 0;
            auto picture = gpu.create_texture(desc);
            if (fails && release_before_upload)
                REQUIRE(khaoz_gpu_resource_destroy(gpu.borrow().id(), picture.borrow().id(), nullptr) == KHAOZ_OK);
            return picture;
        };

        try {
            pages.upload(gpu, create);
            FAIL_CHECK("Accepted a refused atlas texture");
        } catch (const gfx::error& failure) {
            const auto expected =
                release_before_upload ? gfx::operation::upload_texture : gfx::operation::create_texture;
            CHECK(failure.action == expected);
        }
        CHECK(pages.use().pages == 0);
        CHECK(pages.find(letters, shape, 0) == nullptr);

        const auto recovered = pages.add(letters, shape, 0);
        CHECK_NOTHROW(pages.upload(gpu, create));
        CHECK(pages.picture(recovered.page).id() != 0);
        CHECK(pages.find(letters, shape, 0) != nullptr);
    }

    TEST_CASE("A refused second page leaves the first one and its letters") {
        const canvas_device device;
        const gfx::device gpu{gfx::device_handle{owner_of(device)}};
        const khaoz::test::text::open_font font{khaoz::test::text::shipped_file()};
        const auto face = khaoz::render::text::fonts().get(font.token());
        khaoz::render::text::letter_pages pages;
        const auto shape = face->find(U'A');
        const float small_scale = face->scale(20);
        const float large_scale = face->scale(1600);
        auto& small = pages.open({font.token(), small_scale, small_scale, 0, 0, 0}, face);
        const auto kept = pages.add(small, shape, 0);
        pages.upload(gpu);
        const auto picture = pages.picture(kept.page).id();

        auto& large = pages.open({font.token(), large_scale, large_scale, 0, 0, 0}, face);
        static_cast<void>(pages.add(large, shape, 0));
        REQUIRE(pages.use().pages == 2);
        const auto refuse = [&](gfx::texture_desc desc) {
            desc.width = 0;
            return gpu.create_texture(desc);
        };
        CHECK_THROWS_AS(pages.upload(gpu, refuse), gfx::error);

        CHECK(pages.use().pages == 1);
        CHECK(pages.picture(kept.page).id() == picture);
        CHECK(pages.find(small, shape, 0) != nullptr);
        CHECK(pages.find(large, shape, 0) == nullptr);
    }

    TEST_CASE("An older record descriptor leaves the caller's result untouched") {
        const canvas_device device;
        const khaoz_canvas_desc creation{sizeof(creation), KHAOZ_CANVAS_DESCRIPTOR_VERSION, owner_of(device),
                                         canvas_backend};
        khaoz_canvas_token token{};
        REQUIRE(khaoz_canvas_create(&creation, &token, nullptr) == KHAOZ_OK);
        khaoz_canvas_record_desc desc{};
        desc.size = static_cast<uint32_t>(offsetof(khaoz_canvas_record_desc, texts));
        desc.version = KHAOZ_CANVAS_DESCRIPTOR_VERSION;
        khaoz_canvas_result result{};
        result.draws = 23;
        result.letter_pages = 7;
        khaoz_canvas_refusal refusal{};

        CHECK(khaoz_canvas_record(token, &desc, &result, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_CANVAS_REASON_DESCRIPTOR);
        CHECK(result.draws == 23);
        CHECK(result.letter_pages == 7);
        CHECK(khaoz_canvas_destroy(token, nullptr) == KHAOZ_OK);
    }

    TEST_CASE("Releasing a picture drops its cached texture binding without another draw") {
        const canvas_device device;
        const auto owner = owner_of(device);
        const gfx::device gpu{gfx::device_handle{owner}};
        const auto texture_bytes = [owner] {
            khaoz_gpu_device_memory memory{};
            memory.size = sizeof(memory);
            memory.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            REQUIRE(khaoz_gpu_device_read_memory(owner, &memory, nullptr) == KHAOZ_OK);
            return memory.texture_payload_bytes;
        };
        images bindings(gpu);
        const auto baseline = texture_bytes();
        auto texture = gpu.create_texture({4, 4, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::sampled});
        REQUIRE(bindings.prepare({.texture = texture.borrow().id()}, 0)->borrow().id() != 0);
        REQUIRE(gpu.drain());
        REQUIRE(texture_bytes() > baseline);

        texture.reset();

        CHECK(texture_bytes() == baseline);
    }

    TEST_CASE("Two unfinished lists that can split do not share a layer") {
        const canvas_device device;
        const gfx::device gpu{gfx::device_handle{owner_of(device)}};
        images bindings(gpu);
        layer_targets pool(gpu);
        const auto layer = [&](const std::shared_ptr<int>& recording) {
            pool.begin(bindings, {.token = recording, .direct_uploads = true});
            return pool.acquire({64, 64}, gfx::pixel_format::rgba8_unorm).picture.id();
        };
        auto first = std::make_shared<int>();
        const auto second = std::make_shared<int>();
        const auto held = layer(first);

        CHECK(layer(first) == held);
        CHECK(layer(second) != held);

        first.reset();
        CHECK(layer(std::make_shared<int>()) == held);
    }

    TEST_CASE("A lost device ends no call about letters and a new one gets them drawn again") {
        const khaoz::test::text::open_font font{khaoz::test::text::shipped_file()};
        const auto face = khaoz::render::text::fonts().get(font.token());
        const float scale = face->scale(20);
        const auto draw = [&](khaoz::render::text::letter_pages& pages, char32_t code) {
            auto& letters = pages.open({font.token(), scale, scale, 0, 0, 0}, face);
            static_cast<void>(pages.add(letters, face->find(code), 0));
        };
        const canvas_device lost;
        const gfx::device gone{gfx::device_handle{owner_of(lost)}};
        khaoz::render::text::letter_pages pages;
        draw(pages, U'A');
        CHECK_NOTHROW(pages.upload(gone));
        khaoz::gpu::registry().set_device_fault(owner_of(lost), {7, true, "completion"});
        draw(pages, U'B');
        // The frames after a loss are dropped as a whole, so nothing here has to refuse.
        CHECK_NOTHROW(pages.upload(gone));
        for (uint64_t recording = 1; recording < 260; ++recording)
            CHECK_NOTHROW(pages.retire(recording));
        CHECK(pages.use().pages == 0);

        const canvas_device other;
        khaoz::render::text::letter_pages again;
        draw(again, U'B');
        CHECK_NOTHROW(again.upload(gfx::device{gfx::device_handle{owner_of(other)}}));
        CHECK(again.picture(0).id() != 0);
        CHECK(again.use().pages == 1);
    }

    TEST_CASE("Evicting an idle layer preserves work already recorded against it") {
        const canvas_device device;
        const gfx::device gpu{gfx::device_handle{owner_of(device)}};
        images bindings(gpu);
        layer_targets pool(gpu);
        pool.begin(bindings);
        const auto layer = pool.acquire({64, 64}, gfx::pixel_format::rgba8_unorm);
        const gfx::texture_desc color{64, 64, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target};
        const auto output = gpu.create_texture(color);
        const auto commands = gpu.create_commands();
        const gfx::recorder record{gpu.borrow(), commands.borrow()};
        record.begin();
        record.set_framebuffer(layer.framebuffer);
        record.clear_color(0, {0, 0, 1, 1});
        record.copy_texture(layer.picture, output.borrow());
        record.end();

        for (unsigned age = 0; age < 30; ++age)
            pool.begin(bindings);
        CHECK(pool.bytes() == 0);

        gpu.submit(commands.borrow());
        const auto pixels = gfx::read_rgba(gpu, output.borrow(), color);
        REQUIRE(pixels.size() >= 4);
        const std::array<uint8_t, 4> blue{0, 0, 255, 255};
        CHECK(std::ranges::equal(std::span{pixels}.first<4>(), blue));
    }
}

} // namespace
