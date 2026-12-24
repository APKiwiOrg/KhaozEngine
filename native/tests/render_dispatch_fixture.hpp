#pragma once

#include "gpu_draw_shader_fixture.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "render/program_table.hpp"

#include <array>
#include <span>
#include <string_view>

namespace khaoz::render::test {

// Assembled from render_dispatch_fixture.spvasm with spirv-as --target-env vulkan1.1.
inline constexpr std::array<uint32_t, 677> dispatch_shader_words{
    0x07230203u, 0x00010300u, 0x00070000u, 0x00000073u, 0x00000000u, 0x00020011u, 0x00000001u, 0x0003000eu, 0x00000000u,
    0x00000001u, 0x0006000fu, 0x00000005u, 0x00000001u, 0x64656573u, 0x00000000u, 0x00000002u, 0x0006000fu, 0x00000005u,
    0x00000003u, 0x6e696170u, 0x00000074u, 0x00000002u, 0x0007000fu, 0x00000004u, 0x00000004u, 0x776f6873u, 0x00000000u,
    0x00000005u, 0x00000006u, 0x0006000fu, 0x00000004u, 0x00000007u, 0x746e6974u, 0x00000000u, 0x00000006u, 0x00060010u,
    0x00000001u, 0x00000011u, 0x00000001u, 0x00000001u, 0x00000001u, 0x00060010u, 0x00000003u, 0x00000011u, 0x00000001u,
    0x00000001u, 0x00000001u, 0x00030010u, 0x00000004u, 0x00000007u, 0x00030010u, 0x00000007u, 0x00000007u, 0x00040047u,
    0x00000002u, 0x0000000bu, 0x0000001cu, 0x00040047u, 0x00000005u, 0x0000000bu, 0x0000000fu, 0x00040047u, 0x00000006u,
    0x0000001eu, 0x00000000u, 0x00030047u, 0x00000008u, 0x00000002u, 0x00050048u, 0x00000008u, 0x00000000u, 0x00000023u,
    0x00000000u, 0x00040047u, 0x00000009u, 0x00000022u, 0x00000000u, 0x00040047u, 0x00000009u, 0x00000021u, 0x00000000u,
    0x00040047u, 0x0000000au, 0x00000006u, 0x00000004u, 0x00030047u, 0x0000000bu, 0x00000002u, 0x00050048u, 0x0000000bu,
    0x00000000u, 0x00000023u, 0x00000000u, 0x00040047u, 0x0000000cu, 0x00000022u, 0x00000000u, 0x00040047u, 0x0000000cu,
    0x00000021u, 0x00000001u, 0x00040047u, 0x0000000du, 0x00000022u, 0x00000000u, 0x00040047u, 0x0000000du, 0x00000021u,
    0x00000002u, 0x00030047u, 0x0000000du, 0x00000019u, 0x00040047u, 0x0000000eu, 0x00000022u, 0x00000000u, 0x00040047u,
    0x0000000eu, 0x00000021u, 0x00000000u, 0x00040047u, 0x0000000fu, 0x00000022u, 0x00000000u, 0x00040047u, 0x0000000fu,
    0x00000021u, 0x00000001u, 0x00030047u, 0x00000010u, 0x00000002u, 0x00050048u, 0x00000010u, 0x00000000u, 0x00000023u,
    0x00000000u, 0x00040047u, 0x00000011u, 0x00000022u, 0x00000001u, 0x00040047u, 0x00000011u, 0x00000021u, 0x00000000u,
    0x00020013u, 0x00000012u, 0x00030021u, 0x00000013u, 0x00000012u, 0x00040015u, 0x00000014u, 0x00000020u, 0x00000000u,
    0x00030016u, 0x00000015u, 0x00000020u, 0x00040017u, 0x00000016u, 0x00000015u, 0x00000002u, 0x00040017u, 0x00000017u,
    0x00000015u, 0x00000003u, 0x00040017u, 0x00000018u, 0x00000015u, 0x00000004u, 0x00040017u, 0x00000019u, 0x00000014u,
    0x00000003u, 0x00040017u, 0x0000001au, 0x00000014u, 0x00000004u, 0x00020014u, 0x0000001bu, 0x00040017u, 0x0000001cu,
    0x0000001bu, 0x00000003u, 0x0003001eu, 0x00000008u, 0x0000001au, 0x0003001eu, 0x00000010u, 0x00000018u, 0x0003001du,
    0x0000000au, 0x00000014u, 0x0003001eu, 0x0000000bu, 0x0000000au, 0x00090019u, 0x0000001du, 0x00000015u, 0x00000001u,
    0x00000000u, 0x00000001u, 0x00000000u, 0x00000002u, 0x00000004u, 0x00090019u, 0x0000001eu, 0x00000015u, 0x00000001u,
    0x00000000u, 0x00000001u, 0x00000000u, 0x00000001u, 0x00000000u, 0x0002001au, 0x0000001fu, 0x0003001bu, 0x00000020u,
    0x0000001eu, 0x00040020u, 0x00000021u, 0x00000001u, 0x00000019u, 0x00040020u, 0x00000022u, 0x00000001u, 0x00000018u,
    0x00040020u, 0x00000023u, 0x00000003u, 0x00000018u, 0x00040020u, 0x00000024u, 0x00000002u, 0x00000008u, 0x00040020u,
    0x00000025u, 0x00000002u, 0x0000001au, 0x00040020u, 0x00000026u, 0x00000002u, 0x00000010u, 0x00040020u, 0x00000027u,
    0x00000002u, 0x00000018u, 0x00040020u, 0x00000028u, 0x0000000cu, 0x0000000bu, 0x00040020u, 0x00000029u, 0x0000000cu,
    0x00000014u, 0x00040020u, 0x0000002au, 0x00000000u, 0x0000001du, 0x00040020u, 0x0000002bu, 0x00000000u, 0x0000001eu,
    0x00040020u, 0x0000002cu, 0x00000000u, 0x0000001fu, 0x0004003bu, 0x00000021u, 0x00000002u, 0x00000001u, 0x0004003bu,
    0x00000022u, 0x00000005u, 0x00000001u, 0x0004003bu, 0x00000023u, 0x00000006u, 0x00000003u, 0x0004003bu, 0x00000024u,
    0x00000009u, 0x00000002u, 0x0004003bu, 0x00000026u, 0x00000011u, 0x00000002u, 0x0004003bu, 0x00000028u, 0x0000000cu,
    0x0000000cu, 0x0004003bu, 0x0000002au, 0x0000000du, 0x00000000u, 0x0004003bu, 0x0000002bu, 0x0000000eu, 0x00000000u,
    0x0004003bu, 0x0000002cu, 0x0000000fu, 0x00000000u, 0x0004002bu, 0x00000014u, 0x0000002du, 0x00000000u, 0x0004002bu,
    0x00000014u, 0x0000002eu, 0x00000001u, 0x0004002bu, 0x00000015u, 0x0000002fu, 0x00000000u, 0x0004002bu, 0x00000015u,
    0x00000030u, 0x3f800000u, 0x0004002bu, 0x00000015u, 0x00000031u, 0x437f0000u, 0x0004002bu, 0x00000015u, 0x00000032u,
    0x40800000u, 0x0004002bu, 0x00000015u, 0x00000033u, 0x40000000u, 0x00050036u, 0x00000012u, 0x00000001u, 0x00000000u,
    0x00000013u, 0x000200f8u, 0x00000034u, 0x00050041u, 0x00000025u, 0x00000035u, 0x00000009u, 0x0000002du, 0x0004003du,
    0x0000001au, 0x00000036u, 0x00000035u, 0x00050051u, 0x00000014u, 0x00000037u, 0x00000036u, 0x00000000u, 0x00050051u,
    0x00000014u, 0x00000038u, 0x00000036u, 0x00000001u, 0x00050051u, 0x00000014u, 0x00000039u, 0x00000036u, 0x00000003u,
    0x0004003du, 0x00000019u, 0x0000003au, 0x00000002u, 0x0008004fu, 0x00000019u, 0x0000003bu, 0x00000036u, 0x00000036u,
    0x00000000u, 0x00000001u, 0x00000002u, 0x000500b0u, 0x0000001cu, 0x0000003cu, 0x0000003au, 0x0000003bu, 0x0004009bu,
    0x0000001bu, 0x0000003du, 0x0000003cu, 0x000300f7u, 0x0000003eu, 0x00000000u, 0x000400fau, 0x0000003du, 0x0000003fu,
    0x0000003eu, 0x000200f8u, 0x0000003fu, 0x00050051u, 0x00000014u, 0x00000040u, 0x0000003au, 0x00000000u, 0x00050051u,
    0x00000014u, 0x00000041u, 0x0000003au, 0x00000001u, 0x00050051u, 0x00000014u, 0x00000042u, 0x0000003au, 0x00000002u,
    0x00050084u, 0x00000014u, 0x00000043u, 0x00000042u, 0x00000038u, 0x00050080u, 0x00000014u, 0x00000044u, 0x00000043u,
    0x00000041u, 0x00050084u, 0x00000014u, 0x00000045u, 0x00000044u, 0x00000037u, 0x00050080u, 0x00000014u, 0x00000046u,
    0x00000045u, 0x00000040u, 0x00050080u, 0x00000014u, 0x00000047u, 0x00000046u, 0x0000002eu, 0x00050084u, 0x00000014u,
    0x00000048u, 0x00000047u, 0x00000039u, 0x00060041u, 0x00000029u, 0x00000049u, 0x0000000cu, 0x0000002du, 0x00000046u,
    0x0003003eu, 0x00000049u, 0x00000048u, 0x000200f9u, 0x0000003eu, 0x000200f8u, 0x0000003eu, 0x000100fdu, 0x00010038u,
    0x00050036u, 0x00000012u, 0x00000003u, 0x00000000u, 0x00000013u, 0x000200f8u, 0x0000004au, 0x00050041u, 0x00000025u,
    0x0000004bu, 0x00000009u, 0x0000002du, 0x0004003du, 0x0000001au, 0x0000004cu, 0x0000004bu, 0x00050051u, 0x00000014u,
    0x0000004du, 0x0000004cu, 0x00000000u, 0x00050051u, 0x00000014u, 0x0000004eu, 0x0000004cu, 0x00000001u, 0x0004003du,
    0x00000019u, 0x0000004fu, 0x00000002u, 0x0008004fu, 0x00000019u, 0x00000050u, 0x0000004cu, 0x0000004cu, 0x00000000u,
    0x00000001u, 0x00000002u, 0x000500b0u, 0x0000001cu, 0x00000051u, 0x0000004fu, 0x00000050u, 0x0004009bu, 0x0000001bu,
    0x00000052u, 0x00000051u, 0x000300f7u, 0x00000053u, 0x00000000u, 0x000400fau, 0x00000052u, 0x00000054u, 0x00000053u,
    0x000200f8u, 0x00000054u, 0x00050051u, 0x00000014u, 0x00000055u, 0x0000004fu, 0x00000000u, 0x00050051u, 0x00000014u,
    0x00000056u, 0x0000004fu, 0x00000001u, 0x00050051u, 0x00000014u, 0x00000057u, 0x0000004fu, 0x00000002u, 0x00050084u,
    0x00000014u, 0x00000058u, 0x00000057u, 0x0000004eu, 0x00050080u, 0x00000014u, 0x00000059u, 0x00000058u, 0x00000056u,
    0x00050084u, 0x00000014u, 0x0000005au, 0x00000059u, 0x0000004du, 0x00050080u, 0x00000014u, 0x0000005bu, 0x0000005au,
    0x00000055u, 0x00060041u, 0x00000029u, 0x0000005cu, 0x0000000cu, 0x0000002du, 0x0000005bu, 0x0004003du, 0x00000014u,
    0x0000005du, 0x0000005cu, 0x00040070u, 0x00000015u, 0x0000005eu, 0x0000005du, 0x00050088u, 0x00000015u, 0x0000005fu,
    0x0000005eu, 0x00000031u, 0x00070050u, 0x00000018u, 0x00000060u, 0x0000005fu, 0x0000002fu, 0x0000002fu, 0x00000030u,
    0x0004003du, 0x0000001du, 0x00000061u, 0x0000000du, 0x00040063u, 0x00000061u, 0x0000004fu, 0x00000060u, 0x000200f9u,
    0x00000053u, 0x000200f8u, 0x00000053u, 0x000100fdu, 0x00010038u, 0x00050036u, 0x00000012u, 0x00000004u, 0x00000000u,
    0x00000013u, 0x000200f8u, 0x00000062u, 0x0004003du, 0x00000018u, 0x00000063u, 0x00000005u, 0x00050051u, 0x00000015u,
    0x00000064u, 0x00000063u, 0x00000000u, 0x00050051u, 0x00000015u, 0x00000065u, 0x00000063u, 0x00000001u, 0x00050088u,
    0x00000015u, 0x00000066u, 0x00000064u, 0x00000032u, 0x00050088u, 0x00000015u, 0x00000067u, 0x00000065u, 0x00000033u,
    0x0004006du, 0x00000014u, 0x00000068u, 0x00000067u, 0x00040070u, 0x00000015u, 0x00000069u, 0x00000068u, 0x00050083u,
    0x00000015u, 0x0000006au, 0x00000067u, 0x00000069u, 0x00060050u, 0x00000017u, 0x0000006bu, 0x00000066u, 0x0000006au,
    0x00000069u, 0x0004003du, 0x0000001eu, 0x0000006cu, 0x0000000eu, 0x0004003du, 0x0000001fu, 0x0000006du, 0x0000000fu,
    0x00050056u, 0x00000020u, 0x0000006eu, 0x0000006cu, 0x0000006du, 0x00070058u, 0x00000018u, 0x0000006fu, 0x0000006eu,
    0x0000006bu, 0x00000002u, 0x0000002fu, 0x0003003eu, 0x00000006u, 0x0000006fu, 0x000100fdu, 0x00010038u, 0x00050036u,
    0x00000012u, 0x00000007u, 0x00000000u, 0x00000013u, 0x000200f8u, 0x00000070u, 0x00050041u, 0x00000027u, 0x00000071u,
    0x00000011u, 0x0000002du, 0x0004003du, 0x00000018u, 0x00000072u, 0x00000071u, 0x0003003eu, 0x00000006u, 0x00000072u,
    0x000100fdu, 0x00010038u,
};

inline constexpr std::string_view dispatch_msl = R"(
#include <metal_stdlib>
using namespace metal;
uint cell_index(uint4 grid, uint3 at) { return (at.z * grid.y + at.y) * grid.x + at.x; }
kernel void seed(constant uint4& grid [[buffer(0)]], device uint* cells [[buffer(1)]],
                 uint3 at [[thread_position_in_grid]]) {
    if (any(at >= grid.xyz)) return;
    const uint index = cell_index(grid, at);
    cells[index] = (index + 1) * grid.w;
}
kernel void paint(constant uint4& grid [[buffer(0)]], device uint* cells [[buffer(1)]],
                  texture2d_array<float, access::write> map [[texture(0)]], uint3 at [[thread_position_in_grid]]) {
    if (any(at >= grid.xyz)) return;
    map.write(float4(float(cells[cell_index(grid, at)]) / 255, 0, 0, 1), at.xy, at.z);
}
fragment float4 show(float4 at [[position]], texture2d_array<float> painted [[texture(0)]],
                     sampler nearest [[sampler(0)]]) {
    const float2 place = at.xy / float2(4, 2);
    return painted.sample(nearest, float2(place.x, fract(place.y)), uint(place.y), level(0));
}
fragment float4 tint(constant float4& chosen [[buffer(0)]]) { return chosen; }
)";

// The seed program fills one cell per texel, none with zero. Paint copies the cells into the layers and show samples
// them stacked. The tint program draws the uniform of its set 1.
struct dispatch_grid {
    uint32_t width{4};
    uint32_t height{2};
    uint32_t layers{3};
    uint32_t step{1};

    [[nodiscard]] constexpr uint32_t cells() const noexcept { return width * height * layers; }
    [[nodiscard]] constexpr uint32_t value(uint32_t cell) const noexcept { return (cell + 1) * step; }
};

inline void register_dispatch_programs(program_table& programs, gfx::payload_kind format) {
    using khaoz::gpu::abi_u32;
    const bool metal = format == gfx::payload_kind::msl;
    const auto payload = [&](khaoz_gpu_shader_stage stage, std::string_view entry, std::span<const std::byte> spirv,
                             std::string_view msl) {
        const auto bytes = metal ? std::as_bytes(std::span{msl}) : spirv;
        return khaoz_gpu_shader_payload{sizeof(khaoz_gpu_shader_payload),
                                        KHAOZ_GPU_DESCRIPTOR_VERSION,
                                        abi_u32(stage),
                                        static_cast<uint32_t>(format),
                                        bytes.data(),
                                        entry.data(),
                                        static_cast<uint32_t>(bytes.size()),
                                        static_cast<uint32_t>(entry.size()),
                                        0};
    };
    const auto words = std::as_bytes(std::span{dispatch_shader_words});
    const auto seed = payload(KHAOZ_GPU_SHADER_COMPUTE, "seed", words, dispatch_msl);
    const auto paint = payload(KHAOZ_GPU_SHADER_COMPUTE, "paint", words, dispatch_msl);
    const auto show = payload(KHAOZ_GPU_SHADER_FRAGMENT, "show", words, dispatch_msl);
    const auto tint = payload(KHAOZ_GPU_SHADER_FRAGMENT, "tint", words, dispatch_msl);
    const auto corners = payload(KHAOZ_GPU_SHADER_VERTEX, metal ? "triangle" : "vert",
                                 std::as_bytes(std::span{draw_shader_words}), khaoz::gpu::test::fullscreen_msl);

    const auto reflected = [](uint32_t binding, khaoz_gpu_resource_kind kind, khaoz_gpu_shader_stage stage,
                              khaoz_gpu_metal_namespace space, uint32_t index) {
        return khaoz_gpu_shader_binding_v2{sizeof(khaoz_gpu_shader_binding_v2),
                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           0,
                                           binding,
                                           abi_u32(kind),
                                           abi_u32(stage),
                                           index,
                                           abi_u32(space)};
    };
    const std::array written{
        reflected(0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, KHAOZ_GPU_SHADER_COMPUTE, KHAOZ_GPU_METAL_NAMESPACE_BUFFER, 0),
        reflected(1, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE, KHAOZ_GPU_SHADER_COMPUTE,
                  KHAOZ_GPU_METAL_NAMESPACE_BUFFER, 1),
        reflected(2, KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE, KHAOZ_GPU_SHADER_COMPUTE, KHAOZ_GPU_METAL_NAMESPACE_TEXTURE,
                  0)};
    const std::array sampled{
        reflected(0, KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_SHADER_FRAGMENT, KHAOZ_GPU_METAL_NAMESPACE_TEXTURE,
                  0),
        reflected(1, KHAOZ_GPU_RESOURCE_SAMPLER, KHAOZ_GPU_SHADER_FRAGMENT, KHAOZ_GPU_METAL_NAMESPACE_SAMPLER, 0)};
    auto chosen =
        reflected(0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, KHAOZ_GPU_SHADER_FRAGMENT, KHAOZ_GPU_METAL_NAMESPACE_BUFFER, 0);
    chosen.set = 1;
    const std::array rows{
        khaoz_render_program_record{{"seed", nullptr, 4, 0}, nullptr, nullptr, &seed, written.data(), 2, 1, 1, 1},
        khaoz_render_program_record{{"paint", nullptr, 5, 0}, nullptr, nullptr, &paint, written.data(), 3, 1, 1, 1},
        khaoz_render_program_record{{"show", nullptr, 4, 0}, &corners, &show, nullptr, sampled.data(), 2, 0, 0, 0},
        khaoz_render_program_record{{"tint", nullptr, 4, 0}, &corners, &tint, nullptr, &chosen, 1, 0, 0, 0}};
    const khaoz_render_program_table table{sizeof(table),
                                           KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                           rows.data(),
                                           static_cast<uint32_t>(rows.size()),
                                           static_cast<uint32_t>(format),
                                           0};
    khaoz_render_program_refusal refusal{};
    khaoz::gpu::test::ok(programs.register_programs(&table, nullptr, 0, refusal));
}

} // namespace khaoz::render::test
