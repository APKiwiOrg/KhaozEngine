#pragma once

#include "gpu_draw_shader_fixture.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "khaoz/khaoz_render.h"

#include <span>
#include <string>

namespace khaoz::render::test {

struct program_fixture {
    std::string id{"fixture"};
    std::string variant{"variant"};
    khaoz_gpu_shader_payload vertex{sizeof(vertex),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    KHAOZ_GPU_SHADER_VERTEX,
                                    KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                    draw_shader_words.data(),
                                    "vert",
                                    sizeof(draw_shader_words),
                                    4,
                                    0};
    khaoz_gpu_shader_payload fragment{sizeof(fragment),
                                      KHAOZ_GPU_DESCRIPTOR_VERSION,
                                      KHAOZ_GPU_SHADER_FRAGMENT,
                                      KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                      draw_shader_words.data(),
                                      "frag",
                                      sizeof(draw_shader_words),
                                      4,
                                      0};
    khaoz_gpu_shader_binding_v2 binding{sizeof(binding),
                                        KHAOZ_GPU_DESCRIPTOR_VERSION,
                                        0,
                                        0,
                                        KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                        KHAOZ_GPU_SHADER_FRAGMENT,
                                        0,
                                        KHAOZ_GPU_METAL_NAMESPACE_BUFFER};
    khaoz_render_program_record record{
        {id.data(), variant.data(), 7, 7}, &vertex, &fragment, nullptr, &binding, 1, 0, 0, 0};
    void use_msl() {
        constexpr auto source = khaoz::gpu::test::fullscreen_msl;
        for (auto* stage : {&vertex, &fragment}) {
            stage->kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL;
            stage->bytes = source.data();
            stage->byte_count = static_cast<uint32_t>(source.size());
        }
        vertex.entry_point = "triangle";
        vertex.entry_point_bytes = 8;
        fragment.entry_point = "shade";
        fragment.entry_point_bytes = 5;
    }
};

inline khaoz_render_program_table table(std::span<const khaoz_render_program_record> records, uint32_t options = 0) {
    return {sizeof(khaoz_render_program_table),    KHAOZ_RENDER_DESCRIPTOR_VERSION, records.data(),
            static_cast<uint32_t>(records.size()), KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,  options};
}

inline khaoz_render_resource_token resolve_program(khaoz_renderer_token renderer) {
    const program_fixture fixture;
    const auto request = table(std::span{&fixture.record, 1});
    khaoz::gpu::test::ok(khaoz_render_programs_register(renderer, &request, nullptr, 0, nullptr));
    khaoz_render_resource_token program{};
    khaoz::gpu::test::ok(khaoz_render_program_resolve(renderer, &fixture.record.key, &program, nullptr));
    REQUIRE(program != 0);
    return program;
}

} // namespace khaoz::render::test
