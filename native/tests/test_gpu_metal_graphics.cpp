#include "gpu/metal/api.hpp"
#include "gpu_framebuffer_fixture.hpp"
#include "gpu_metal_command_witness.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <array>
#include <span>
#include <string_view>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

namespace {

khaoz_gpu_shader_payload stage(khaoz_gpu_shader_stage kind, std::string_view entry, std::string_view msl) {
    auto payload = record<khaoz_gpu_shader_payload>();
    payload.stage = abi_u32(kind);
    payload.kind = abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL);
    payload.bytes = msl.data();
    payload.byte_count = static_cast<uint32_t>(msl.size());
    payload.entry_point = entry.data();
    payload.entry_point_bytes = static_cast<uint32_t>(entry.size());
    return payload;
}

struct program_sources {
    std::string_view vertex_entry = "triangle";
    std::string_view vertex_source = fullscreen_msl;
    std::string_view fragment_source = fullscreen_msl;
    std::span<const khaoz_gpu_shader_binding_v2> bindings{};
};

khaoz_status program(khaoz_gpu_handle owner, khaoz_gpu_handle& id, khaoz_gpu_refusal& refusal,
                     const program_sources& inputs = {}) {
    const auto vertex = stage(KHAOZ_GPU_SHADER_VERTEX, inputs.vertex_entry, inputs.vertex_source);
    const auto fragment = stage(KHAOZ_GPU_SHADER_FRAGMENT, "shade", inputs.fragment_source);
    auto desc = record<khaoz_gpu_graphics_program_desc>();
    desc.vertex = &vertex;
    desc.fragment = &fragment;
    desc.bindings = inputs.bindings.data();
    desc.binding_count = static_cast<uint32_t>(inputs.bindings.size());
    return khaoz_gpu_graphics_program_create(owner, &desc, &id, &refusal);
}

struct image_profile {
    uint32_t usage;
    uint32_t mips = 1;
    khaoz_gpu_pixel_format format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
};

khaoz_gpu_handle image(khaoz_gpu_handle owner, image_profile profile) {
    auto desc = record<khaoz_gpu_texture_desc>();
    desc.width = desc.height = 4;
    desc.array_layers = desc.sample_count = 1;
    desc.mip_levels = profile.mips;
    desc.format = abi_u32(profile.format);
    desc.usage = profile.usage;
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_texture_create(owner, &desc, &id, nullptr));
    return id;
}

struct attachments {
    khaoz_gpu_handle color;
    khaoz_gpu_handle depth{};
};

khaoz_gpu_handle framebuffer(khaoz_gpu_handle owner, const attachments& images) {
    auto desc = record<khaoz_gpu_framebuffer_desc>();
    desc.colors = &images.color;
    desc.color_count = 1;
    desc.depth = images.depth;
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_framebuffer_create(owner, &desc, &id, nullptr));
    return id;
}

struct pipeline_inputs {
    khaoz_gpu_handle shader;
    std::span<const khaoz_gpu_handle> layouts{};
    bool use_depth{};
};

khaoz_status create_pipeline(khaoz_gpu_handle owner, const pipeline_inputs& inputs, khaoz_gpu_handle& id,
                             khaoz_gpu_refusal* refusal, const khaoz_gpu_pipeline_witness_desc* witness = nullptr) {
    auto attachment = record<khaoz_gpu_pipeline_attachment>();
    attachment.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
    auto desc = record<khaoz_gpu_graphics_pipeline_desc>();
    desc.program = inputs.shader;
    desc.colors = &attachment;
    desc.color_count = desc.sample_count = desc.depth_clip = 1;
    desc.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
    if (inputs.use_depth) {
        desc.has_depth = desc.depth_test = desc.depth_write = 1;
        desc.depth_format = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
        desc.depth_compare = abi_u32(KHAOZ_GPU_COMPARE_LESS);
    }
    desc.layouts = inputs.layouts.data();
    desc.layout_count = static_cast<uint32_t>(inputs.layouts.size());
    return witness == nullptr ? khaoz_gpu_graphics_pipeline_create(owner, &desc, &id, refusal)
                              : khaoz_gpu_graphics_pipeline_create_v2(owner, &desc, witness, &id, refusal);
}

khaoz_gpu_handle pipeline(khaoz_gpu_handle owner, const pipeline_inputs& inputs) {
    khaoz_gpu_handle id{};
    ok(create_pipeline(owner, inputs, id, nullptr));
    return id;
}

void draw_triangle(khaoz_gpu_handle owner, khaoz_gpu_handle list) {
    auto draw = record<khaoz_gpu_draw_desc>();
    draw.vertex_count = 3;
    draw.instance_count = 1;
    ok(khaoz_gpu_commands_draw(owner, list, &draw, nullptr));
}

void check_pixels(khaoz_gpu_handle owner, khaoz_gpu_handle staging, std::array<uint8_t, 4> expected) {
    khaoz_gpu_texture_mapping mapped{};
    ok(khaoz_gpu_texture_try_map(owner, staging, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped.data != nullptr);
    const auto* pixels = static_cast<const uint8_t*>(mapped.data);
    for (size_t y = 0; y < 4; ++y) {
        for (size_t x = 0; x < 4; ++x) {
            const auto* pixel = pixels + y * mapped.row_pitch + x * 4;
            CHECK((std::array{pixel[0], pixel[1], pixel[2], pixel[3]} == expected));
        }
    }
    ok(khaoz_gpu_texture_unmap(owner, staging, nullptr));
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalFramebufferDescriptionMatchesPipelineCompatibility") {
        const metal_fixture device;
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(device.owner, shader, refusal));
        framebuffer_fixture(device.owner).check_pipelines(shader);
    }

    TEST_CASE("MetalFramebufferDescriptionRefusesInvalidInputs") {
        const metal_fixture device;
        const metal_fixture other;
        framebuffer_fixture(device.owner).check_refusals(other.owner);
    }

    TEST_CASE("MetalPipelineCopiesItsWitnessAndBoundsDiagnosticEnumeration") {
        const metal_fixture device;
        khaoz_gpu_handle shader{}, id{};
        khaoz_gpu_refusal refusal{};
        ok(program(device.owner, shader, refusal));
        const std::string_view expected = R"({"CompilerFlags":"\"\n\\\u03a9\ud83d\ude00"})";
        std::vector<uint8_t> input(expected.begin(), expected.end());
        auto witness = record<khaoz_gpu_pipeline_witness_desc>();
        witness.json = input.data();
        witness.json_bytes = static_cast<uint32_t>(input.size());
        ok(create_pipeline(device.owner, {.shader = shader}, id, &refusal, &witness));
        ok(khaoz_gpu_resource_destroy(device.owner, shader, nullptr));
        std::ranges::fill(input, uint8_t{});

        std::array<uint8_t, 8192> bytes;
        bytes.fill(0xa5);
        auto request = record<khaoz_gpu_diagnostic_read_desc>();
        request.kind = abi_u32(KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY);
        request.max_executables = 1;
        request.max_text_utf8_bytes = 128;
        request.max_compiler_flags_utf8_bytes = 9;
        request.max_enumeration_attempts = 1;
        auto result = record<khaoz_gpu_diagnostic_read_result>();
        ok(khaoz_gpu_pipeline_read_diagnostics(device.owner, id, &request, &result, &refusal));
        CHECK(result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED));
        CHECK(result.required_bytes == expected.size());

        request.bytes = bytes.data();
        request.byte_capacity = static_cast<uint32_t>(bytes.size());
        ok(khaoz_gpu_pipeline_read_diagnostics(device.owner, id, &request, &result, &refusal));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
        REQUIRE(result.written_bytes == expected.size());
        CHECK(std::ranges::equal(std::span(bytes).first(result.written_bytes), expected));
        CHECK(bytes[result.written_bytes] == 0xa5);

        bytes.fill(0xa5);
        --request.max_compiler_flags_utf8_bytes;
        ok(khaoz_gpu_pipeline_read_diagnostics(device.owner, id, &request, &result, &refusal));
        CHECK(result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED));
        CHECK(result.written_bytes == 0);
        CHECK(std::ranges::all_of(bytes, [](uint8_t value) { return value == 0xa5; }));

        bytes.fill(0xa5);
        request.kind = abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA);
        request.max_statistics_per_executable = 256;
        request.max_total_statistics = 256;
        request.max_text_utf8_bytes = 256;
        ok(khaoz_gpu_pipeline_read_diagnostics(device.owner, id, &request, &result, &refusal));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_INVALID));
        CHECK(result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED));
        CHECK(result.written_bytes == 0);
        CHECK(std::ranges::all_of(bytes, [](uint8_t value) { return value == 0xa5; }));
    }

    TEST_CASE("MetalRawAndBudgetedReadsNameTheSameFrozenHardwareSchema") {
        const metal_fixture device(device_open_options{0, abi_u32(KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS)});
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(device.owner, shader, refusal));
        const auto id = pipeline(device.owner, {.shader = shader});

        constexpr std::string_view schema = R"({"schema":"khaoz.metal.hardware-metadata/1"})";
        std::array<uint8_t, 128> bytes{};
        auto request = record<khaoz_gpu_diagnostic_read_desc>();
        request.kind = abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA);
        request.bytes = bytes.data();
        request.byte_capacity = static_cast<uint32_t>(bytes.size());
        request.max_executables = 2;
        request.max_text_utf8_bytes = 128;
        request.max_compiler_flags_utf8_bytes = 128;
        request.max_enumeration_attempts = 1;
        auto result = record<khaoz_gpu_diagnostic_read_result>();
        ok(khaoz_gpu_pipeline_read_diagnostics(device.owner, id, &request, &result, &refusal));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
        REQUIRE(result.written_bytes == schema.size());
        CHECK(std::ranges::equal(std::span(bytes).first(result.written_bytes), schema));

        bytes.fill(0xa5);
        auto counts = record<khaoz_gpu_compiler_read_counts>();
        ok(khaoz_gpu_pipeline_read_budgeted_diagnostics(device.owner, id, &request, &result, &counts, &refusal));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
        REQUIRE(result.written_bytes == schema.size());
        CHECK(std::ranges::equal(std::span(bytes).first(result.written_bytes), schema));
        CHECK(bytes[result.written_bytes] == 0xa5);
        CHECK(counts.executable_count == 2);
        CHECK(counts.total_statistics == 0);
    }

    TEST_CASE("MetalMslProgramDistinguishesSourceEntryAndStage") {
        metal_fixture device;
        khaoz_gpu_handle id{};
        khaoz_gpu_refusal refusal{};
        ok(program(device.owner, id, refusal));
        ok(khaoz_gpu_resource_destroy(device.owner, id, nullptr));
        const auto previous = id;

        CHECK(program(device.owner, id, refusal, {.vertex_source = "not valid MSL"}) != KHAOZ_OK);
        CHECK(id == previous);
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_VERTEX));
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_METAL_LIBRARY_REJECTED));
        CHECK(refusal.invalid_value == 1);

        CHECK(program(device.owner, id, refusal, {.vertex_entry = "absent"}) != KHAOZ_OK);
        CHECK(id == previous);
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_VERTEX));
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_METAL_FUNCTION_MISSING));

        CHECK(program(device.owner, id, refusal, {.vertex_entry = "shade"}) != KHAOZ_OK);
        CHECK(id == previous);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SHADER_STAGE));
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        CHECK(refusal.expected_kind == abi_u32(KHAOZ_GPU_SHADER_VERTEX));
        ok(program(device.owner, id, refusal));
    }

    TEST_CASE("MetalUndeclaredFragmentTextureReportsItsArgumentIdentity") {
        const metal_fixture device;
        constexpr std::string_view fragment = R"(
#include <metal_stdlib>
using namespace metal;
fragment float4 shade(texture2d<float> color [[texture(5)]]) { return color.read(uint2(0)); }
)";
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(device.owner, shader, refusal, {.fragment_source = fragment}));

        khaoz_gpu_handle rejected{};
        CHECK(create_pipeline(device.owner, {.shader = shader}, rejected, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(rejected == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS));
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        CHECK(refusal.expected_kind == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE));
        CHECK(refusal.invalid_value == 5);
        CHECK(refusal.binding == 0);
        CHECK(refusal.expected_owner == 0);
    }

    TEST_CASE("MetalReflectedArgumentsSampleMipsWithTheRecordedUniformSegment") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_fixture device(2);
        const auto candidate = khaoz::metal::device_for(device.owner);
        shared_event_gate gate(candidate->adapter());
        const auto owner = device.owner;
        constexpr std::array kinds{KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                   KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                   KHAOZ_GPU_RESOURCE_SAMPLER,
                                   KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
                                   KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
                                   KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY};
        std::array<khaoz_gpu_resource_layout_element, kinds.size()> elements{};
        for (size_t slot = 0; slot < kinds.size(); ++slot) {
            elements[slot] = record<khaoz_gpu_resource_layout_element>();
            elements[slot].kind = abi_u32(kinds[slot]);
            elements[slot].stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        }
        elements[0].dynamic_offset = 1;
        auto layout_desc = record<khaoz_gpu_resource_layout_desc>();
        layout_desc.elements = elements.data();
        layout_desc.element_count = elements.size();
        khaoz_gpu_handle layout{};
        ok(khaoz_gpu_resource_layout_create(owner, &layout_desc, &layout, nullptr));

        auto sampler_desc = record<khaoz_gpu_sampler_desc>();
        sampler_desc.filter = abi_u32(KHAOZ_GPU_FILTER_ANISOTROPIC);
        sampler_desc.max_anisotropy = 4;
        sampler_desc.address_u = sampler_desc.address_v = sampler_desc.address_w = abi_u32(KHAOZ_GPU_ADDRESS_CLAMP);
        khaoz_gpu_handle sampler{};
        ok(khaoz_gpu_sampler_create(owner, &sampler_desc, &sampler, nullptr));
        const auto sampled =
            image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED) | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS),
                          .mips = 3});
        auto uniform_desc = record<khaoz_gpu_buffer_desc>();
        uniform_desc.usage = abi_u32(KHAOZ_GPU_BUFFER_UNIFORM);
        constexpr uint32_t dynamic_offset = 256;
        uniform_desc.size_bytes = dynamic_offset + 16;
        khaoz_gpu_handle uniform{};
        ok(khaoz_gpu_buffer_create(owner, &uniform_desc, &uniform, nullptr));
        std::array<khaoz_gpu_resource_binding, kinds.size()> bindings{};
        for (auto& binding : bindings)
            binding = record<khaoz_gpu_resource_binding>();
        bindings[0].resource = uniform;
        bindings[0].range_bytes = 16;
        bindings[1].resource = sampled;
        bindings[2].resource = sampler;
        const std::array storage{
            device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ)),
            device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ)),
            device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ)),
        };
        constexpr std::array factors{1.f, 1.f, 1.f, 1.f};
        for (std::size_t i = 0; i < storage.size(); ++i) {
            ok(khaoz_gpu_buffer_update(owner, storage[i], 0, factors.data(), sizeof(factors), nullptr));
            bindings[i + 3].resource = storage[i];
            bindings[i + 3].range_bytes = sizeof(factors);
        }
        auto set_desc = record<khaoz_gpu_resource_set_desc>();
        set_desc.layout = layout;
        set_desc.bindings = bindings.data();
        set_desc.binding_count = bindings.size();
        khaoz_gpu_handle set{};
        ok(khaoz_gpu_resource_set_create(owner, &set_desc, &set, nullptr));

        auto region = record<khaoz_gpu_texture_region>();
        region.width = region.height = 4;
        std::array<std::uint32_t, 16> pixels;
        pixels.fill(0xffffffffu);
        ok(khaoz_gpu_texture_update(owner, sampled, &region, pixels.data(), sizeof(pixels), nullptr));
        constexpr std::string_view fragment = R"(
#include <metal_stdlib>
using namespace metal;
fragment float4 shade(constant float4& tint [[buffer(3)]], texture2d<float> color [[texture(5)]],
                      sampler filtered [[sampler(8)]], const device float4* first [[buffer(4)]],
                      const device float4* second [[buffer(5)]], const device float4* third [[buffer(7)]]) {
    return color.sample(filtered, float2(0.5), level(2.0)) * tint * first[0] * second[0] * third[0];
}
)";
        constexpr std::array spaces{KHAOZ_GPU_METAL_NAMESPACE_BUFFER,  KHAOZ_GPU_METAL_NAMESPACE_TEXTURE,
                                    KHAOZ_GPU_METAL_NAMESPACE_SAMPLER, KHAOZ_GPU_METAL_NAMESPACE_BUFFER,
                                    KHAOZ_GPU_METAL_NAMESPACE_BUFFER,  KHAOZ_GPU_METAL_NAMESPACE_BUFFER};
        constexpr std::array indices{3u, 5u, 8u, 4u, 5u, 7u};
        std::array<khaoz_gpu_shader_binding_v2, kinds.size()> reflected{};
        for (uint32_t slot = 0; slot < kinds.size(); ++slot) {
            auto& row = reflected[slot];
            row = record<khaoz_gpu_shader_binding_v2>();
            row.binding = slot;
            row.kind = abi_u32(kinds[slot]);
            row.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
            row.metal_namespace = abi_u32(spaces[slot]);
            row.metal_index = indices[slot];
        }
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(owner, shader, refusal, {.fragment_source = fragment, .bindings = reflected}));
        auto omitted_fragment = elements;
        omitted_fragment[0].stages = abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        auto invalid_layout_desc = layout_desc;
        invalid_layout_desc.elements = omitted_fragment.data();
        khaoz_gpu_handle invalid_layout{};
        ok(khaoz_gpu_resource_layout_create(owner, &invalid_layout_desc, &invalid_layout, nullptr));
        khaoz_gpu_handle invalid_pipeline{};
        CHECK(create_pipeline(owner, {.shader = shader, .layouts = {&invalid_layout, 1}}, invalid_pipeline, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(invalid_pipeline == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY));
        CHECK(refusal.expected_owner == 0);
        CHECK(refusal.binding == 0);
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        CHECK(refusal.invalid_value == abi_u32(KHAOZ_GPU_SHADER_VERTEX));

        const auto pso = pipeline(owner, {.shader = shader, .layouts = {&layout, 1}});
        const auto target = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto fb = framebuffer(owner, {.color = target});

        const auto list = device.list();
        const auto rotation = device.list();
        const auto fence = device.fence();
        constexpr std::array initial{1.f, 0.f, 0.f, 1.f};
        constexpr std::array tint{0.f, 1.f, 0.f, 1.f};
        constexpr std::array patched{0.f, 0.f, 1.f, 1.f};
        ok(khaoz_gpu_buffer_update(owner, uniform, dynamic_offset, initial.data(), sizeof(initial), nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        khaoz::metal::list_for(owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_update_buffer(owner, list, uniform, dynamic_offset, tint.data(), sizeof(tint), nullptr));
        ok(khaoz_gpu_commands_generate_mipmaps(owner, list, sampled, nullptr));
        ok(khaoz_gpu_commands_begin(owner, rotation, nullptr));
        ok(khaoz_gpu_commands_end(owner, rotation, nullptr));

        auto draw_sampled = [&](khaoz_gpu_handle commands) {
            ok(khaoz_gpu_commands_set_framebuffer(owner, commands, fb, nullptr, nullptr));
            ok(khaoz_gpu_commands_set_pipeline(owner, commands, pso, nullptr));
            ok(khaoz_gpu_commands_set_graphics_resource_set(owner, commands, set, 0, dynamic_offset, nullptr));
            draw_triangle(owner, commands);
            ok(khaoz_gpu_commands_copy_texture(owner, commands, target, staging, nullptr, nullptr));
            ok(khaoz_gpu_commands_end(owner, commands, nullptr));
        };
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, fb, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(owner, list, pso, nullptr));
        auto scissor = record<khaoz_gpu_scissor_desc>();
        scissor.index = 1;
        CHECK(khaoz_gpu_commands_set_scissor(owner, list, &scissor, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SCISSOR_INDEX));
        CHECK(refusal.invalid_value == scissor.index);
        scissor.index = 0;
        ok(khaoz_gpu_commands_set_scissor(owner, list, &scissor, nullptr));
        auto draw = record<khaoz_gpu_draw_desc>();
        draw.vertex_count = 3;
        draw.instance_count = 1;
        CHECK(khaoz_gpu_commands_draw(owner, list, &draw, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_MISSING));
        CHECK(refusal.binding == 0);
        ok(khaoz_gpu_commands_set_full_scissor(owner, list, nullptr));
        draw_sampled(list);
        ok(khaoz_gpu_submit(owner, list, &fence, 1, nullptr));
        uint32_t complete{};
        ok(khaoz_gpu_fence_signaled(owner, fence, &complete, nullptr));
        REQUIRE(complete == 0);
        ok(khaoz_gpu_buffer_update(owner, uniform, dynamic_offset, patched.data(), sizeof(patched), nullptr));
        gate.release();
        check_pixels(owner, staging, {0, 255, 0, 255});

        ok(khaoz_gpu_commands_begin(owner, rotation, nullptr));
        draw_sampled(rotation);
        ok(khaoz_gpu_submit(owner, rotation, nullptr, 0, nullptr));
        check_pixels(owner, staging, {0, 0, 255, 255});
    }

    TEST_CASE("MetalRepeatedBindsAndInstancesRecordNoExtraCommands") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_fixture device;
        const auto owner = device.owner;
        constexpr std::string_view source = R"(
#include <metal_stdlib>
using namespace metal;
fragment float4 shade(constant float4& tint [[buffer(0)]], constant float4& mask [[buffer(1)]]) {
    return tint * mask;
}
)";
        constexpr uint32_t second_window = 256;
        constexpr std::array red{1.f, 0.f, 1.f, 1.f};
        constexpr std::array green{0.f, 1.f, 1.f, 1.f};
        constexpr std::array without_blue{1.f, 1.f, 0.f, 1.f};
        auto buffer_desc = record<khaoz_gpu_buffer_desc>();
        buffer_desc.size_bytes = second_window + sizeof(green);
        buffer_desc.usage = abi_u32(KHAOZ_GPU_BUFFER_UNIFORM);
        std::array<khaoz_gpu_handle, 2> uniforms{};
        ok(khaoz_gpu_buffer_create(owner, &buffer_desc, uniforms.data(), nullptr));
        uniforms[1] = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        ok(khaoz_gpu_buffer_update(owner, uniforms[0], 0, red.data(), sizeof(red), nullptr));
        ok(khaoz_gpu_buffer_update(owner, uniforms[0], second_window, green.data(), sizeof(green), nullptr));
        ok(khaoz_gpu_buffer_update(owner, uniforms[1], 0, without_blue.data(), sizeof(without_blue), nullptr));

        std::array<khaoz_gpu_shader_binding_v2, 2> declared{};
        std::array<khaoz_gpu_handle, 2> layouts{};
        std::array<khaoz_gpu_handle, 2> sets{};
        for (uint32_t slot = 0; slot < sets.size(); ++slot) {
            declared[slot] = record<khaoz_gpu_shader_binding_v2>();
            declared[slot].set = slot;
            declared[slot].kind = abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER);
            declared[slot].stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
            declared[slot].metal_namespace = abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
            declared[slot].metal_index = slot;
            auto element = record<khaoz_gpu_resource_layout_element>();
            element.kind = declared[slot].kind;
            element.stages = declared[slot].stages;
            element.dynamic_offset = slot == 0 ? 1u : 0u;
            auto layout_desc = record<khaoz_gpu_resource_layout_desc>();
            layout_desc.elements = &element;
            layout_desc.element_count = 1;
            ok(khaoz_gpu_resource_layout_create(owner, &layout_desc, &layouts[slot], nullptr));
            auto binding = record<khaoz_gpu_resource_binding>();
            binding.resource = uniforms[slot];
            binding.range_bytes = sizeof(red);
            auto set_desc = record<khaoz_gpu_resource_set_desc>();
            set_desc.layout = layouts[slot];
            set_desc.bindings = &binding;
            set_desc.binding_count = 1;
            ok(khaoz_gpu_resource_set_create(owner, &set_desc, &sets[slot], nullptr));
        }
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(owner, shader, refusal, {.fragment_source = source, .bindings = declared}));
        const auto pso = pipeline(owner, {.shader = shader, .layouts = layouts});
        const auto target = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto fb = framebuffer(owner, {.color = target});

        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        const auto bind_pipeline = [&] {
            ok(khaoz_gpu_commands_set_framebuffer(owner, list, fb, nullptr, nullptr));
            ok(khaoz_gpu_commands_set_pipeline(owner, list, pso, nullptr));
        };
        const auto bind_sets = [&](uint32_t offset) {
            ok(khaoz_gpu_commands_set_graphics_resource_set(owner, list, sets[0], 0, offset, nullptr));
            ok(khaoz_gpu_commands_set_graphics_resource_set(owner, list, sets[1], 1, 0, nullptr));
        };
        bind_pipeline();
        bind_sets(0);
        draw_triangle(owner, list);
        {
            auto& work = *khaoz::metal::list_for(owner, list)->work;
            metal_command_witness witness(work.render.pass.prepare(work.buffer()));
            const auto draw_after = [&](auto change, uint32_t instances = 1) {
                auto draw = record<khaoz_gpu_draw_desc>();
                draw.vertex_count = 3;
                draw.instance_count = instances;
                return witness.count([&] {
                    change();
                    ok(khaoz_gpu_commands_draw(owner, list, &draw, nullptr));
                });
            };
            CHECK(draw_after([] {}) == 1);
            CHECK(draw_after(bind_pipeline) == 1);
            CHECK(draw_after([&] { bind_sets(0); }) == 1);
            CHECK(draw_after([] {}, 64) == 1);
            CHECK(draw_after([&] { bind_sets(second_window); }) == 2);
        }
        ok(khaoz_gpu_commands_copy_texture(owner, list, target, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        check_pixels(owner, staging, {0, 255, 0, 255});
    }

    TEST_CASE("MetalWholeTextureCopyRequiresMatchingMipCounts") {
        metal_fixture device;
        const auto owner = device.owner;
        const auto source = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED), .mips = 2});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_texture(owner, list, source, staging, nullptr, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));
        CHECK(refusal.subject == staging);
        CHECK(refusal.expected_owner == source);
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
    }

    TEST_CASE("MetalAttachmentClearStateRequiresAnOpenOrSealedRecording") {
        metal_fixture device;
        const auto owner = device.owner;
        const auto list = device.list();
        auto state = record<khaoz_gpu_attachment_clear_state>();
        state.consumed_batches = 0xcafeu;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
        CHECK(refusal.subject == list);
        CHECK(state.consumed_batches == 0xcafeu);

        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, nullptr));
        CHECK(state.consumed_batches == 0);
        CHECK(state.pending_color_mask == 0);
        CHECK(state.pending_depth_stencil == 0);
    }

    TEST_CASE("MetalClearOnlyPassStoresBeforeChangingTheAttachment") {
        metal_fixture device;
        const auto owner = device.owner;
        const auto first = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto second = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto first_fb = framebuffer(owner, {.color = first});
        const auto second_fb = framebuffer(owner, {.color = second});
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, first_fb, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.red = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr));
        auto state = record<khaoz_gpu_attachment_clear_state>();
        ok(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, nullptr));
        CHECK(state.consumed_batches == 0);
        CHECK(state.pending_color_mask == 1);
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, second_fb, nullptr, nullptr));
        ok(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, nullptr));
        CHECK(state.consumed_batches == 1);
        CHECK(state.pending_color_mask == 0);
        clear.red = 0;
        clear.green = 1;
        ok(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr));
        ok(khaoz_gpu_commands_copy_texture(owner, list, first, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, nullptr));
        CHECK(state.consumed_batches == 2);
        CHECK(state.pending_color_mask == 0);
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        check_pixels(owner, staging, {255, 0, 0, 255});
    }

    TEST_CASE("MetalOffscreenDrawReadsBackAfterResourcesAreRevoked") {
        metal_fixture device;
        const auto owner = device.owner;
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(owner, shader, refusal));
        const auto target = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto fb = framebuffer(owner, {.color = target});
        const auto pso = pipeline(owner, {.shader = shader});
        ok(khaoz_gpu_resource_destroy(owner, shader, nullptr));

        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, fb, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.blue = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(owner, list, pso, nullptr));
        draw_triangle(owner, list);
        ok(khaoz_gpu_commands_copy_texture(owner, list, target, staging, nullptr, nullptr));
        draw_triangle(owner, list);
        auto state = record<khaoz_gpu_attachment_clear_state>();
        ok(khaoz_gpu_commands_read_attachment_clear_state(owner, list, &state, nullptr));
        CHECK(state.consumed_batches == 1);
        CHECK(state.pending_color_mask == 0);
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        for (auto id : {pso, fb, target})
            ok(khaoz_gpu_resource_destroy(owner, id, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));

        check_pixels(owner, staging, {255, 0, 0, 255});
    }

    TEST_CASE("MetalDepthClearControlsAnOffscreenDraw") {
        metal_fixture device;
        const auto owner = device.owner;
        const auto target = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)});
        const auto depth = image(
            owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL), .format = KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT});
        const auto staging = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)});
        const auto fb = framebuffer(owner, {.color = target, .depth = depth});
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(owner, shader, refusal));
        const auto pso = pipeline(owner, {.shader = shader, .use_depth = true});
        const auto commands = device.list();
        float depth_clear{};
        std::array<uint8_t, 4> expected{};
        SUBCASE("depth rejects the triangle") {
            depth_clear = 0;
            expected = {0, 0, 255, 255};
        }
        SUBCASE("depth admits the triangle") {
            depth_clear = 1;
            expected = {255, 0, 0, 255};
        }
        ok(khaoz_gpu_commands_begin(owner, commands, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, commands, fb, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.blue = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(owner, commands, &clear, nullptr));
        ok(khaoz_gpu_commands_clear_depth(owner, commands, depth_clear, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, pso, nullptr));
        draw_triangle(owner, commands);
        ok(khaoz_gpu_commands_copy_texture(owner, commands, target, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(owner, commands, nullptr));
        ok(khaoz_gpu_submit(owner, commands, nullptr, 0, nullptr));
        check_pixels(owner, staging, expected);
    }
}
