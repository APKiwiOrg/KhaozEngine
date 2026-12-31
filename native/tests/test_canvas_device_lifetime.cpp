#if defined(__APPLE__)
#include "gpu_metal_fixture.hpp"
#else
#include "gpu_test_device.hpp"
#endif
#include "gpu/handles.hpp"
#include "render/canvas/canvas_images.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render/text/font_registry.hpp"
#include "render/text/letter_pages.hpp"
#include "text_test_font.hpp"

#include <algorithm>
#include <array>

namespace {

using namespace khaoz::render::canvas;
namespace gfx = khaoz::render::gfx;

#if defined(__APPLE__)
using canvas_device = khaoz::gpu::test::metal_fixture;
khaoz_gpu_handle owner_of(const canvas_device& device) { return device.owner; }
#else
using canvas_device = khaoz::gpu::test::headless;
khaoz_gpu_handle owner_of(const canvas_device& device) { return device.id; }
#endif

TEST_SUITE("CanvasLifetime") {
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
