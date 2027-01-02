#include "canvas_test_list.hpp"
#include "gpu_test_device.hpp"
#include "khaoz/khaoz_canvas.h"
#include "render/gfx/device.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <thread>

namespace {

namespace gfx = khaoz::render::gfx;

using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;
using khaoz::test::canvas::owned_list;

struct owned_canvas {
    khaoz_canvas_token token{};

    explicit owned_canvas(gfx::device_handle device) {
        const khaoz_canvas_desc desc{sizeof(desc), KHAOZ_CANVAS_DESCRIPTOR_VERSION, device.id(),
                                     KHAOZ_GPU_BACKEND_VULKAN};
        ok(khaoz_canvas_create(&desc, &token, nullptr));
    }

    ~owned_canvas() {
        if (token)
            khaoz_canvas_destroy(token, nullptr);
    }

    owned_canvas(const owned_canvas&) = delete;
    owned_canvas& operator=(const owned_canvas&) = delete;
};

} // namespace

TEST_SUITE("CanvasDeviceInputs") {
    TEST_CASE("A canvas packet reports its descriptor, owner or graphics refusal") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const owned_canvas canvas(gpu.borrow());
            const auto commands = gpu.create_commands();
            const gfx::recorder record{gpu.borrow(), commands.borrow()};
            const auto target =
                gpu.create_texture({4, 3, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target});
            const auto output = gpu.create_framebuffer(std::array{target.borrow()});
            owned_list list;
            khaoz_canvas_record_desc packet{};
            packet.size = sizeof(packet);
            packet.version = KHAOZ_CANVAS_RECORD_VERSION;
            packet.commands = commands.borrow().id();
            packet.framebuffer = output.borrow().id();
            packet.list = list.token;
            packet.width = 4;
            packet.height = 3;
            khaoz_canvas_result result{};
            khaoz_canvas_refusal refusal{};

            CHECK(khaoz_canvas_record(canvas.token, &packet, &result, &refusal) != KHAOZ_OK);
            CHECK(refusal.reason == KHAOZ_CANVAS_REASON_GPU);
            CHECK(refusal.gpu.reason == KHAOZ_GPU_REASON_NOT_RECORDING);
            CHECK(refusal.row == KHAOZ_CANVAS_NO_ROW);

            record.begin();
            ok(khaoz_canvas_record(canvas.token, &packet, &result, &refusal));
            const auto check_packet = [&](khaoz_canvas_token token, const khaoz_canvas_record_desc& input,
                                          khaoz_canvas_reason reason) {
                CHECK(khaoz_canvas_record(token, &input, &result, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == reason);
                CHECK(refusal.row == KHAOZ_CANVAS_NO_ROW);
                CHECK(refusal.canvas == token);
            };
            check_packet(0, packet, KHAOZ_CANVAS_REASON_TOKEN);
            auto invalid = packet;
            invalid.version = 0;
            check_packet(canvas.token, invalid, KHAOZ_CANVAS_REASON_DESCRIPTOR);
            invalid = packet;
            invalid.exact = 2;
            check_packet(canvas.token, invalid, KHAOZ_CANVAS_REASON_DESCRIPTOR);
            invalid = packet;
            invalid.list = 0;
            check_packet(canvas.token, invalid, KHAOZ_CANVAS_REASON_LIST);
            list.arrays->row_count = list.arrays->row_room + 1;
            check_packet(canvas.token, packet, KHAOZ_CANVAS_REASON_COUNT);
            list.clear();
            invalid = packet;
            invalid.width = 0;
            check_packet(canvas.token, invalid, KHAOZ_CANVAS_REASON_TARGET);

            khaoz_status wrong_thread{};
            khaoz_canvas_refusal thread_refusal{};
            std::thread worker([&] {
                khaoz_canvas_result unused{};
                wrong_thread = khaoz_canvas_record(canvas.token, &packet, &unused, &thread_refusal);
            });
            worker.join();
            CHECK(wrong_thread == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(thread_refusal.reason == KHAOZ_CANVAS_REASON_THREAD);
            CHECK(thread_refusal.row == KHAOZ_CANVAS_NO_ROW);
            CHECK(thread_refusal.canvas == canvas.token);

            khaoz_canvas_row box{};
            box.kind = KHAOZ_CANVAS_BOX;
            box.bounds[2] = box.bounds[3] = 1;
            list.add(box);
            check_packet(canvas.token, packet, KHAOZ_CANVAS_REASON_PROGRAM);
            list.clear();
            ok(khaoz_canvas_record(canvas.token, &packet, &result, &refusal));
            list.destroy();
            check_packet(canvas.token, packet, KHAOZ_CANVAS_REASON_LIST);
            record.end();
        }
        host.verify_and_close();
    }

    TEST_CASE("Dead and foreign canvas textures name the input row before encoding") {
        headless host;
        headless other;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const gfx::device foreign_gpu{gfx::device_handle{other.id}};
            const owned_canvas canvas(gpu.borrow());
            const auto commands = gpu.create_commands();
            const gfx::recorder record{gpu.borrow(), commands.borrow()};
            constexpr gfx::texture_desc destination{4, 3, gfx::pixel_format::rgba8_unorm,
                                                    gfx::texture_usage::render_target};
            constexpr gfx::texture_desc source{1, 1, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::sampled};
            const auto target = gpu.create_texture(destination);
            const auto output = gpu.create_framebuffer(std::array{target.borrow()});
            const auto valid = gpu.create_texture(source);
            auto released = gpu.create_texture(source);
            const auto stale_token = released.borrow().id();
            released.reset();
            const auto foreign = foreign_gpu.create_texture(source);

            khaoz_canvas_row box{};
            box.kind = KHAOZ_CANVAS_BOX;
            box.bounds[2] = 4;
            box.bounds[3] = 3;
            box.color[0] = box.color[3] = 1;

            khaoz_canvas_row picture{};
            picture.kind = KHAOZ_CANVAS_PICTURE;
            picture.data = 1;
            picture.bounds[2] = picture.bounds[3] = 1;

            const owned_list list;
            khaoz_canvas_record_desc packet{};
            packet.size = sizeof(packet);
            packet.version = KHAOZ_CANVAS_RECORD_VERSION;
            packet.commands = commands.borrow().id();
            packet.framebuffer = output.borrow().id();
            packet.width = destination.width;
            packet.height = destination.height;
            packet.list = list.token;

            record.begin();
            record.set_framebuffer(output.borrow());
            record.clear_color(0, {0, 0, 1, 1});
            khaoz_canvas_result result{};
            khaoz_canvas_refusal refusal{};
            for (const auto token : std::array{stale_token, foreign.borrow().id()}) {
                list.clear();
                REQUIRE(list.picture(token) == 1);
                list.add(box);
                list.add(picture);
                CHECK(khaoz_canvas_record(canvas.token, &packet, &result, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_CANVAS_REASON_TEXTURE);
                CHECK(refusal.row == 1);
                CHECK(result.draws == 0);
            }

            list.clear();
            REQUIRE(list.picture(valid.borrow().id()) == 1);
            picture.bounds[2] = 0;
            list.add(picture);
            ok(khaoz_canvas_record(canvas.token, &packet, &result, &refusal));
            CHECK(result.draws == 0);

            record.end();
            gpu.submit(commands.borrow());
            const auto pixels = gfx::read_rgba(gpu, target.borrow(), destination);
            REQUIRE(pixels.size() >= 4);
            const std::array<uint8_t, 4> blue{0, 0, 255, 255};
            CHECK(std::ranges::equal(std::span{pixels}.first<4>(), blue));
        }
        other.verify_and_close();
        host.verify_and_close();
    }
}
