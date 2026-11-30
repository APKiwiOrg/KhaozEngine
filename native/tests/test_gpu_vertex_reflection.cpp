#include "gpu/abi.hpp"
#include "gpu/abi_u32.hpp"
#include "gpu/vulkan/vertex_shader_inputs.hpp"
#include "gpu_geometry_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "gpu_vertex_specialization_fixture.hpp"
#include "gpu_vertex_specialization_overflow_fixture.hpp"

#include <array>
#include <limits>
#include <span>
#include <string_view>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

struct vertex_stage {
    std::span<const uint32_t> words;
    std::string_view entry_point;
};

khaoz_status create_program(khaoz_gpu_handle device, vertex_stage source, khaoz_gpu_handle& program,
                            khaoz_gpu_refusal& refusal) {
    const khaoz_gpu_shader_stage_desc vertex{sizeof(vertex),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             source.words.data(),
                                             source.entry_point.data(),
                                             static_cast<uint32_t>(source.words.size_bytes()),
                                             static_cast<uint32_t>(source.entry_point.size()),
                                             0};
    auto fragment = vertex;
    fragment.entry_point = "frag";
    fragment.entry_point_bytes = 4;
    const khaoz_gpu_shader_program_desc desc{
        sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, nullptr, 0};
    return khaoz_gpu_shader_program_create(device, &desc, &program, &refusal);
}

struct array_pipeline {
    static constexpr uint32_t float4 = abi_u32(KHAOZ_GPU_VERTEX_FORMAT_FLOAT4);
    const khaoz_gpu_vertex_binding stream{sizeof(stream), KHAOZ_GPU_DESCRIPTOR_VERSION, 32, 0};
    const std::array<khaoz_gpu_vertex_attribute, 2> inputs{{
        {sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, float4},
        {sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 16, float4},
    }};
    const khaoz_gpu_pipeline_attachment color{
        sizeof(color), KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM), 0, 0, 0, 0, 0, 0, 0};

    khaoz_gpu_graphics_pipeline_desc describe(khaoz_gpu_handle program) const {
        khaoz_gpu_graphics_pipeline_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        desc.program = program;
        desc.vertex_bindings = &stream;
        desc.vertex_binding_count = 1;
        desc.vertex_attributes = inputs.data();
        desc.vertex_attribute_count = static_cast<uint32_t>(inputs.size());
        desc.colors = &color;
        desc.color_count = 1;
        desc.depth_clip = 1;
        desc.sample_count = 1;
        desc.topology = abi_u32(KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST);
        desc.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
        return desc;
    }
};

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("VertexArrayLengthUsesTheDefaultSpecializationExpression") {
        headless device{headless_request()};
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        REQUIRE(create_program(device.id, {vertex_specialization_words, "vert"}, program, refusal) == KHAOZ_OK);
        REQUIRE(program != 0u);

        const array_pipeline layout;
        auto desc = layout.describe(program);
        auto short_layout = desc;
        short_layout.vertex_attribute_count = 1;
        khaoz_gpu_handle pipeline{};
        REQUIRE(khaoz_gpu_graphics_pipeline_create(device.id, &short_layout, &pipeline, &refusal) ==
                KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING));
        CHECK(refusal.binding == 1u);

        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        REQUIRE(pipeline != 0u);
        device.verify_and_close();
    }

    TEST_CASE("VertexArrayReportsAnUnsupportedSpecializationOperation") {
        headless device{headless_request()};
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        REQUIRE(create_program(device.id, {vertex_specialization_words, "composite"}, program, refusal) ==
                KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED));
        CHECK(refusal.invalid_value == 81u);

        ok(create_program(device.id, {vertex_specialization_words, "vert"}, program, refusal));
        device.verify_and_close();
    }

    TEST_CASE("VertexReflectionRejectsAnUnrepresentableLocation") {
        headless device{headless_request()};
        auto malformed = geometry_shader_words;
        bool amended{};
        for (size_t offset = 5; offset < malformed.size();) {
            const auto count = malformed[offset] >> 16u;
            constexpr uint32_t decorate = 71;
            constexpr uint32_t location = 30;
            if (count == 4 && (malformed[offset] & 0xffffu) == decorate && malformed[offset + 2] == location) {
                malformed[offset + 3] = static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) + 1u;
                amended = true;
                break;
            }
            offset += count;
        }
        REQUIRE(amended);
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        REQUIRE(create_program(device.id, {malformed, "vert"}, program, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));

        ok(create_program(device.id, {geometry_shader_words, "vert"}, program, refusal));
        device.verify_and_close();
    }
}

TEST_SUITE("GpuAbi") {
    TEST_CASE("VertexReflectionEvaluatesSignedAndBooleanDefaults") {
        const auto inputs = khaoz::vulkan::reflect_vertex_inputs(vertex_specialization_words, "logical", 16);
        REQUIRE(inputs.size() == 2u);
        CHECK(inputs[0].location == 0u);
        CHECK(inputs[1].location == 1u);
        CHECK(inputs[0].numeric == khaoz::vulkan::vertex_numeric_class::floating);
        CHECK(inputs[1].numeric == khaoz::vulkan::vertex_numeric_class::floating);

        const auto refused = [](std::string_view entry_point) {
            try {
                (void)khaoz::vulkan::reflect_vertex_inputs(vertex_specialization_overflow_words, entry_point, 16);
            } catch (const khaoz::gpu::refusal_error& refusal) {
                return refusal.status == KHAOZ_ERROR_INVALID_ARGUMENT &&
                       refusal.details.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT);
            }
            return false;
        };
        CHECK(refused("srem_overflow"));
        CHECK(refused("smod_overflow"));
    }
}
