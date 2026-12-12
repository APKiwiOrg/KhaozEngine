#pragma once

#include "gpu_test_device.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <thread>

namespace khaoz::gpu::test {

inline khaoz_gpu_framebuffer_info framebuffer_info() {
    khaoz_gpu_framebuffer_info info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    std::ranges::fill(info.color_formats, UINT32_MAX);
    return info;
}

inline void check_framebuffer_info(const khaoz_gpu_framebuffer_info& info, std::span<const uint32_t> colors,
                                   uint32_t depth = UINT32_MAX, uint32_t samples = 1) {
    CHECK(info.size == sizeof(info));
    CHECK(info.version == KHAOZ_GPU_DESCRIPTOR_VERSION);
    REQUIRE(info.color_count == colors.size());
    const std::span formats(info.color_formats);
    CHECK(std::ranges::equal(formats.first(info.color_count), colors));
    CHECK(std::ranges::all_of(formats.subspan(info.color_count), [](uint32_t format) { return format == 0; }));
    CHECK(info.depth_format == depth);
    CHECK(info.sample_count == samples);
}

inline void check_window_framebuffer(const khaoz_gpu_handle owner, const khaoz_gpu_presentation_snapshot& frame) {
    auto info = framebuffer_info();
    ok(khaoz_gpu_framebuffer_describe(owner, frame.framebuffer, &info, nullptr));
    check_framebuffer_info(info, std::array{frame.format});
}

class framebuffer_fixture {
  public:
    explicit framebuffer_fixture(khaoz_gpu_handle owner) : owner_(owner) {}

    khaoz_gpu_handle create(std::span<const uint32_t> formats, uint32_t depth = UINT32_MAX,
                            uint32_t samples = 1) const {
        std::array<khaoz_gpu_handle, 2> colors{};
        std::ranges::transform(formats, colors.begin(), [&](uint32_t format) {
            return texture(format, KHAOZ_GPU_TEXTURE_RENDER_TARGET, samples);
        });
        const khaoz_gpu_framebuffer_desc desc{
            sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, colors.data(), static_cast<uint32_t>(formats.size()),
            depth == UINT32_MAX ? 0 : texture(depth, KHAOZ_GPU_TEXTURE_DEPTH_STENCIL, samples)};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(owner_, &desc, &framebuffer, nullptr));
        return framebuffer;
    }

    void check_pipelines(khaoz_gpu_handle program) const {
        std::array<uint32_t, 2> colors{KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_GPU_FORMAT_BGRA8_UNORM};
        std::size_t count{1};
        uint32_t depth = UINT32_MAX;
        uint32_t samples = 1;
        SUBCASE("single color") {}
        SUBCASE("two ordered colors") { count = colors.size(); }
        SUBCASE("color and depth") { depth = KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT; }
        SUBCASE("multisampled color") {
            khaoz_gpu_device_info_v3 caps{};
            caps.size = sizeof(caps);
            caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            ok(khaoz_gpu_device_describe_v3(owner_, &caps, nullptr));
            const auto multisampling = caps.sample_count_mask & ~1u;
            REQUIRE(multisampling != 0);
            samples = multisampling & (0u - multisampling);
        }
        const auto formats = std::span(colors).first(count);
        const auto framebuffer = create(formats, depth, samples);
        auto info = framebuffer_info();
        ok(khaoz_gpu_framebuffer_describe(owner_, framebuffer, &info, nullptr));
        check_framebuffer_info(info, formats, depth, samples);
        const auto compatible = pipeline(program, info);
        if (samples != 1)
            info.sample_count = 1;
        else if (depth != UINT32_MAX)
            info.depth_format = UINT32_MAX;
        else if (count == 2)
            std::swap(info.color_formats[0], info.color_formats[1]);
        else
            info.color_formats[0] = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
        const auto incompatible = pipeline(program, info);

        khaoz_gpu_handle list{};
        ok(khaoz_gpu_commands_create(owner_, &list, nullptr));
        ok(khaoz_gpu_commands_begin(owner_, list, nullptr));
        auto peer_info = framebuffer_info();
        khaoz_status peer_status{};
        std::thread peer(
            [&] { peer_status = khaoz_gpu_framebuffer_describe(owner_, framebuffer, &peer_info, nullptr); });
        peer.join();
        REQUIRE(peer_status == KHAOZ_OK);
        check_framebuffer_info(peer_info, formats, depth, samples);
        ok(khaoz_gpu_commands_set_framebuffer(owner_, list, framebuffer, nullptr, nullptr));
        const khaoz_gpu_draw_desc draw{sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
        ok(khaoz_gpu_commands_set_pipeline(owner_, list, incompatible, nullptr));
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_draw(owner_, list, &draw, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER);
        ok(khaoz_gpu_commands_set_pipeline(owner_, list, compatible, nullptr));
        ok(khaoz_gpu_commands_draw(owner_, list, &draw, nullptr));
        ok(khaoz_gpu_commands_end(owner_, list, nullptr));
    }

    void check_refusals(khaoz_gpu_handle other_owner) const {
        const auto framebuffer = create(std::array<uint32_t, 1>{KHAOZ_GPU_FORMAT_RGBA8_UNORM});
        auto owner = owner_;
        auto subject = framebuffer;
        auto info = framebuffer_info();
        auto* output = &info;
        khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
        khaoz_gpu_refusal expected{};
        expected.reason = KHAOZ_GPU_REASON_DESCRIPTOR;
        SUBCASE("null output") { output = nullptr; }
        SUBCASE("undersized output") { info.size = sizeof(info.size); }
        SUBCASE("unknown output version") { ++info.version; }
        SUBCASE("foreign framebuffer") {
            owner = other_owner;
            status = KHAOZ_ERROR_WRONG_OWNER;
            expected.reason = KHAOZ_GPU_REASON_OWNER;
            expected.expected_owner = other_owner;
            expected.actual_owner = owner_;
            expected.expected_kind = expected.actual_kind = KHAOZ_GPU_KIND_FRAMEBUFFER;
        }
        SUBCASE("destroyed framebuffer") {
            ok(khaoz_gpu_resource_destroy(owner, framebuffer, nullptr));
            status = KHAOZ_ERROR_STALE_HANDLE;
            expected.reason = KHAOZ_GPU_REASON_STALE;
            expected.expected_kind = KHAOZ_GPU_KIND_FRAMEBUFFER;
        }
        SUBCASE("texture instead of framebuffer") {
            subject = texture(KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_GPU_TEXTURE_RENDER_TARGET, 1);
            status = KHAOZ_ERROR_WRONG_KIND;
            expected.reason = KHAOZ_GPU_REASON_KIND;
            expected.expected_kind = KHAOZ_GPU_KIND_FRAMEBUFFER;
            expected.actual_kind = KHAOZ_GPU_KIND_TEXTURE;
        }
        const auto before = info;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_framebuffer_describe(owner, subject, output, &refusal) == status);
        CHECK(refusal.reason == expected.reason);
        CHECK(refusal.subject == subject);
        CHECK(refusal.expected_owner == expected.expected_owner);
        CHECK(refusal.actual_owner == expected.actual_owner);
        CHECK(refusal.expected_kind == expected.expected_kind);
        CHECK(refusal.actual_kind == expected.actual_kind);
        CHECK(info.size == before.size);
        CHECK(info.version == before.version);
        CHECK(info.color_count == before.color_count);
        CHECK(std::ranges::equal(info.color_formats, before.color_formats));
        CHECK(info.depth_format == before.depth_format);
        CHECK(info.sample_count == before.sample_count);
    }

  private:
    khaoz_gpu_handle texture(uint32_t format, khaoz_gpu_texture_usage usage, uint32_t samples) const {
        const khaoz_gpu_texture_desc desc{
            sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4, 4, 1, 1, format, abi_u32(usage), samples, 0};
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_texture_create(owner_, &desc, &id, nullptr));
        return id;
    }

    khaoz_gpu_handle pipeline(khaoz_gpu_handle program, const khaoz_gpu_framebuffer_info& shape) const {
        std::array<khaoz_gpu_pipeline_attachment, 2> colors{};
        for (uint32_t index = 0; index < shape.color_count; ++index)
            colors[index] = {
                sizeof(colors[index]), KHAOZ_GPU_DESCRIPTOR_VERSION, shape.color_formats[index], 0, 0, 0, 0, 0, 0, 0};
        khaoz_gpu_graphics_pipeline_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        desc.program = program;
        desc.colors = colors.data();
        desc.color_count = shape.color_count;
        desc.sample_count = shape.sample_count;
        desc.depth_clip = 1;
        desc.has_depth = shape.depth_format != UINT32_MAX ? 1u : 0u;
        desc.depth_format = shape.depth_format;
        desc.topology = KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST;
        desc.cull = KHAOZ_GPU_CULL_NONE;
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_graphics_pipeline_create(owner_, &desc, &id, nullptr));
        return id;
    }

    khaoz_gpu_handle owner_;
};

} // namespace khaoz::gpu::test
