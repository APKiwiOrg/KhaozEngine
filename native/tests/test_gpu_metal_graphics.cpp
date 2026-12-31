#include "gpu/metal/api.hpp"
#include "gpu_framebuffer_fixture.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_command_witness.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <array>
#include <future>
#include <span>
#include <string>
#include <string_view>
#include <vector>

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
    std::span<const khaoz_gpu_vertex_binding> streams{};
    std::span<const khaoz_gpu_vertex_attribute> attributes{};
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
    desc.vertex_bindings = inputs.streams.data();
    desc.vertex_binding_count = static_cast<uint32_t>(inputs.streams.size());
    desc.vertex_attributes = inputs.attributes.data();
    desc.vertex_attribute_count = static_cast<uint32_t>(inputs.attributes.size());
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

using pixel = std::array<uint8_t, 4>;

void check_cells(khaoz_gpu_handle owner, khaoz_gpu_handle staging, const std::array<pixel, 16>& expected) {
    khaoz_gpu_texture_mapping mapped{};
    ok(khaoz_gpu_texture_try_map(owner, staging, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped.data != nullptr);
    const auto* pixels = static_cast<const uint8_t*>(mapped.data);
    for (size_t cell = 0; cell < expected.size(); ++cell) {
        CAPTURE(cell);
        const auto* bytes = pixels + cell / 4 * mapped.row_pitch + cell % 4 * 4;
        CHECK((pixel{bytes[0], bytes[1], bytes[2], bytes[3]} == expected.at(cell)));
    }
    ok(khaoz_gpu_texture_unmap(owner, staging, nullptr));
}

void check_pixels(khaoz_gpu_handle owner, khaoz_gpu_handle staging, pixel expected) {
    std::array<pixel, 16> cells{};
    cells.fill(expected);
    check_cells(owner, staging, cells);
}

khaoz_gpu_handle floats(khaoz_gpu_handle owner, khaoz_gpu_buffer_usage usage, std::span<const float> values) {
    auto desc = record<khaoz_gpu_buffer_desc>();
    desc.size_bytes = static_cast<uint32_t>(values.size_bytes());
    desc.usage = abi_u32(usage);
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_buffer_create(owner, &desc, &id, nullptr));
    ok(khaoz_gpu_buffer_update(owner, id, 0, values.data(), desc.size_bytes, nullptr));
    return id;
}

khaoz_gpu_handle halves(khaoz_gpu_handle owner, std::array<uint8_t, 2> values) {
    const auto id = image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED)});
    std::array<uint8_t, 64> texels{};
    for (size_t index = 0; index < texels.size(); ++index)
        texels.at(index) = values.at(index / 8 % 2);
    auto region = record<khaoz_gpu_texture_region>();
    region.width = region.height = 4;
    ok(khaoz_gpu_texture_update(owner, id, &region, texels.data(), sizeof(texels), nullptr));
    return id;
}

khaoz_gpu_handle point_sampler(khaoz_gpu_handle owner, khaoz_gpu_sampler_address address) {
    auto desc = record<khaoz_gpu_sampler_desc>();
    desc.filter = abi_u32(KHAOZ_GPU_FILTER_POINT);
    desc.address_u = desc.address_v = desc.address_w = abi_u32(address);
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_sampler_create(owner, &desc, &id, nullptr));
    return id;
}

// Each channel of a pixel reads one binding: red the tint, green the mask, blue the vertex shade, alpha the texture.
struct channel_scene {
    static constexpr uint32_t second_tint = 256;
    static constexpr uint32_t second_shade = 3 * sizeof(float);

    metal_fixture device;
    khaoz_gpu_handle owner{device.owner};
    khaoz_gpu_handle tints{};
    khaoz_gpu_handle tint_set{};
    khaoz_gpu_handle clamped{};
    khaoz_gpu_handle retextured{};
    khaoz_gpu_handle wrapped{};
    std::array<khaoz_gpu_handle, 2> shades{};
    std::array<khaoz_gpu_handle, 2> pipelines{};
    khaoz_gpu_handle target{image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)})};
    khaoz_gpu_handle staging{image(owner, {.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING)})};
    khaoz_gpu_handle target_framebuffer{framebuffer(owner, {.color = target})};
    khaoz_gpu_handle list{device.list()};

    channel_scene() {
        std::array<float, second_tint / sizeof(float) + 4> tint_windows{};
        tint_windows.front() = 1.f;
        tint_windows.at(second_tint / sizeof(float)) = 0.8f;
        tints = floats(owner, KHAOZ_GPU_BUFFER_UNIFORM, tint_windows);
        const auto mask = floats(owner, KHAOZ_GPU_BUFFER_UNIFORM, std::array{0.2f, 0.f, 0.f, 0.f});
        shades = {floats(owner, KHAOZ_GPU_BUFFER_VERTEX, std::array{1.f, 1.f, 1.f, 0.4f, 0.4f, 0.4f}),
                  floats(owner, KHAOZ_GPU_BUFFER_VERTEX, std::array{1.f, 1.f, 1.f, 0.6f, 0.6f, 0.6f})};

        const std::array layouts{layout({&uniform_kind, 1}, true), layout(material_kinds, false)};
        const auto clamp = point_sampler(owner, KHAOZ_GPU_ADDRESS_CLAMP);
        const auto first = halves(owner, {0x40, 0x80});
        tint_set = set(layouts[0], std::array{tints});
        clamped = set(layouts[1], std::array{mask, first, clamp});
        retextured = set(layouts[1], std::array{mask, halves(owner, {0xa0, 0xc0}), clamp});
        wrapped = set(layouts[1], std::array{mask, first, point_sampler(owner, KHAOZ_GPU_ADDRESS_WRAP)});
        pipelines = {pipeline_with(layouts, {.tint = 0, .mask = 1, .color = 0, .filter = 0}),
                     pipeline_with(layouts, {.tint = 1, .mask = 0, .color = 1, .filter = 1})};
    }

    void begin() const {
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, target_framebuffer, nullptr, nullptr));
        const auto clear = record<khaoz_gpu_color_clear_desc>();
        ok(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr));
    }

    void bind_pipeline(uint32_t index) const {
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, target_framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(owner, list, pipelines.at(index), nullptr));
    }

    void bind_tint(uint32_t offset) const {
        ok(khaoz_gpu_commands_set_graphics_resource_set(owner, list, tint_set, 0, offset, nullptr));
    }

    void bind_material(khaoz_gpu_handle material) const {
        ok(khaoz_gpu_commands_set_graphics_resource_set(owner, list, material, 1, 0, nullptr));
    }

    void bind_shade(uint32_t index, uint32_t offset) const {
        ok(khaoz_gpu_commands_set_vertex_buffer(owner, list, shades.at(index), 0, offset, nullptr));
    }

    void clip_to_cell(uint32_t cell) const {
        auto rect = record<khaoz_gpu_scissor_desc>();
        rect.x = cell % 4;
        rect.y = cell / 4;
        rect.width = rect.height = 1;
        ok(khaoz_gpu_commands_set_scissor(owner, list, &rect, nullptr));
    }

    void clip_to_target() const {
        auto rect = record<khaoz_gpu_scissor_desc>();
        rect.width = rect.height = 4;
        ok(khaoz_gpu_commands_set_scissor(owner, list, &rect, nullptr));
    }

    void submit() const {
        ok(khaoz_gpu_commands_copy_texture(owner, list, target, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
    }

  private:
    struct argument_indices {
        uint32_t tint;
        uint32_t mask;
        uint32_t color;
        uint32_t filter;
    };

    static constexpr auto uniform_kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    static constexpr std::array material_kinds{KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                               KHAOZ_GPU_RESOURCE_SAMPLER};

    khaoz_gpu_handle layout(std::span<const khaoz_gpu_resource_kind> kinds, bool dynamic) const {
        std::vector<khaoz_gpu_resource_layout_element> elements;
        for (const auto kind : kinds) {
            auto& element = elements.emplace_back(record<khaoz_gpu_resource_layout_element>());
            element.kind = abi_u32(kind);
            element.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
            element.dynamic_offset = dynamic ? 1u : 0u;
        }
        auto desc = record<khaoz_gpu_resource_layout_desc>();
        desc.elements = elements.data();
        desc.element_count = static_cast<uint32_t>(elements.size());
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_resource_layout_create(owner, &desc, &id, nullptr));
        return id;
    }

    khaoz_gpu_handle set(khaoz_gpu_handle layout, std::span<const khaoz_gpu_handle> resources) const {
        std::vector<khaoz_gpu_resource_binding> bindings;
        for (const auto resource : resources) {
            auto& binding = bindings.emplace_back(record<khaoz_gpu_resource_binding>());
            binding.resource = resource;
        }
        bindings.front().range_bytes = 4 * sizeof(float);
        auto desc = record<khaoz_gpu_resource_set_desc>();
        desc.layout = layout;
        desc.bindings = bindings.data();
        desc.binding_count = static_cast<uint32_t>(bindings.size());
        khaoz_gpu_handle id{};
        ok(khaoz_gpu_resource_set_create(owner, &desc, &id, nullptr));
        return id;
    }

    khaoz_gpu_handle pipeline_with(std::span<const khaoz_gpu_handle> layouts, const argument_indices& indices) const {
        const auto define = [](std::string_view name, uint32_t value) {
            return "#define " + std::string(name) + " " + std::to_string(value) + "\n";
        };
        const auto source = define("TINT", indices.tint) + define("MASK", indices.mask) +
                            define("COLOR", indices.color) + define("FILTER", indices.filter) + R"(
#include <metal_stdlib>
using namespace metal;
struct shaded_vertex { float shade [[attribute(0)]]; };
struct shaded_point { float4 position [[position]]; float shade; };
vertex shaded_point triangle(shaded_vertex input [[stage_in]], uint id [[vertex_id]]) {
    const float2 corners[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
    return { float4(corners[id % 3], 0, 1), input.shade };
}
fragment float4 shade(shaded_point input [[stage_in]], constant float4& tint [[buffer(TINT)]],
                      constant float4& mask [[buffer(MASK)]], texture2d<float> color [[texture(COLOR)]],
                      sampler filtered [[sampler(FILTER)]]) {
    return float4(tint.x, mask.x, input.shade, color.sample(filtered, float2(1.3, 0.5)).x);
}
)";
        struct layout_slot {
            uint32_t set;
            uint32_t binding;
        };
        const auto declare = [](layout_slot slot, khaoz_gpu_resource_kind kind, khaoz_gpu_metal_namespace space,
                                uint32_t index) {
            auto row = record<khaoz_gpu_shader_binding_v2>();
            row.set = slot.set;
            row.binding = slot.binding;
            row.kind = abi_u32(kind);
            row.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
            row.metal_namespace = abi_u32(space);
            row.metal_index = index;
            return row;
        };
        const std::array declared{
            declare({0, 0}, uniform_kind, KHAOZ_GPU_METAL_NAMESPACE_BUFFER, indices.tint),
            declare({1, 0}, material_kinds[0], KHAOZ_GPU_METAL_NAMESPACE_BUFFER, indices.mask),
            declare({1, 1}, material_kinds[1], KHAOZ_GPU_METAL_NAMESPACE_TEXTURE, indices.color),
            declare({1, 2}, material_kinds[2], KHAOZ_GPU_METAL_NAMESPACE_SAMPLER, indices.filter),
        };
        khaoz_gpu_handle shader{};
        khaoz_gpu_refusal refusal{};
        ok(program(owner, shader, refusal, {.vertex_source = source, .fragment_source = source, .bindings = declared}));
        auto stream = record<khaoz_gpu_vertex_binding>();
        stream.stride = sizeof(float);
        auto attribute = record<khaoz_gpu_vertex_attribute>();
        attribute.format = abi_u32(KHAOZ_GPU_VERTEX_FORMAT_FLOAT1);
        return pipeline(owner,
                        {.shader = shader, .layouts = layouts, .streams = {&stream, 1}, .attributes = {&attribute, 1}});
    }
};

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
        layout_desc.element_count = static_cast<uint32_t>(elements.size());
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
        set_desc.binding_count = static_cast<uint32_t>(bindings.size());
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

    TEST_CASE("MetalDrawsUseTheStateBoundSinceThePreviousDraw") {
        const channel_scene scene;
        const auto owner = scene.owner;
        std::array<pixel, 16> expected{};
        pixel bound{255, 51, 255, 0x80};
        uint32_t cell = 0;
        const auto paint_next_cell = [&] {
            scene.clip_to_cell(cell);
            draw_triangle(owner, scene.list);
            expected.at(cell++) = bound;
        };
        scene.begin();
        scene.bind_pipeline(0);
        scene.bind_tint(0);
        scene.bind_material(scene.clamped);
        scene.bind_shade(0, 0);
        paint_next_cell();

        scene.bind_pipeline(1);
        paint_next_cell();

        scene.bind_shade(0, channel_scene::second_shade);
        bound[2] = 102;
        paint_next_cell();
        scene.bind_shade(1, channel_scene::second_shade);
        bound[2] = 153;
        paint_next_cell();

        scene.bind_material(scene.retextured);
        bound[3] = 0xc0;
        paint_next_cell();
        scene.bind_material(scene.clamped);
        bound[3] = 0x80;
        paint_next_cell();
        scene.bind_material(scene.wrapped);
        bound[3] = 0x40;
        paint_next_cell();
        paint_next_cell();

        // The recorded copy ends the pass, and the next draw binds nothing again.
        constexpr float darker = 0.6f;
        ok(khaoz_gpu_commands_update_buffer(owner, scene.list, scene.tints, 0, &darker, sizeof(darker), nullptr));
        bound[0] = 153;
        draw_triangle(owner, scene.list);
        expected.at(cell - 1) = bound;

        scene.submit();
        check_cells(owner, scene.staging, expected);
    }

    TEST_CASE("MetalRepeatedBindsAndInstancesRecordNoExtraCommands") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        const channel_scene scene;
        const auto owner = scene.owner;
        const auto bind_sets = [&](uint32_t offset) {
            scene.bind_tint(offset);
            scene.bind_material(scene.clamped);
        };
        scene.begin();
        scene.bind_pipeline(0);
        bind_sets(0);
        scene.bind_shade(0, 0);
        scene.clip_to_target();
        draw_triangle(owner, scene.list);
        {
            auto& work = *khaoz::metal::list_for(owner, scene.list)->work;
            metal_command_witness witness(work.render.pass.prepare(work.buffer()));
            const auto draw_after = [&](auto change, uint32_t instances = 1) {
                auto draw = record<khaoz_gpu_draw_desc>();
                draw.vertex_count = 3;
                draw.instance_count = instances;
                return witness.count([&] {
                    change();
                    ok(khaoz_gpu_commands_draw(owner, scene.list, &draw, nullptr));
                });
            };
            CHECK(draw_after([] {}) == 1);
            CHECK(draw_after([&] { scene.bind_pipeline(0); }) == 1);
            CHECK(draw_after([&] { bind_sets(0); }) == 1);
            CHECK(draw_after([&] { scene.bind_shade(0, 0); }) == 1);
            CHECK(draw_after([&] { scene.clip_to_target(); }) == 1);
            CHECK(draw_after([] {}, 64) == 1);
            CHECK(draw_after([&] { bind_sets(channel_scene::second_tint); }) == 2);
        }
        scene.submit();
        check_pixels(owner, scene.staging, {204, 51, 255, 0x80});
    }

    TEST_CASE("MetalRepeatedDrawRefusesABufferMappedSinceTheLastOne") {
        const channel_scene scene;
        const auto owner = scene.owner;
        scene.begin();
        scene.bind_pipeline(0);
        scene.bind_tint(0);
        scene.bind_material(scene.clamped);
        scene.bind_shade(0, 0);
        draw_triangle(owner, scene.list);
        draw_triangle(owner, scene.list);

        auto draw = record<khaoz_gpu_draw_desc>();
        draw.vertex_count = 3;
        draw.instance_count = 1;
        for (const auto buffer : {scene.tints, scene.shades[0]}) {
            CAPTURE(buffer);
            void* mapped{};
            khaoz_gpu_refusal refusal{};
            ok(khaoz_gpu_buffer_map(owner, buffer, abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, nullptr));
            CHECK(khaoz_gpu_commands_draw(owner, scene.list, &draw, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
            CHECK(refusal.subject == buffer);
            CHECK(refusal.existing_map_mode == abi_u32(KHAOZ_GPU_MAP_WRITE));
            ok(khaoz_gpu_buffer_unmap(owner, buffer, nullptr));
            ok(khaoz_gpu_commands_draw(owner, scene.list, &draw, nullptr));
        }
        ok(khaoz_gpu_commands_copy_texture(owner, scene.list, scene.target, scene.staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(owner, scene.list, nullptr));
        void* mapped{};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_buffer_map(owner, scene.shades[0], abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, nullptr));
        CHECK(khaoz_gpu_submit(owner, scene.list, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == scene.shades[0]);
        ok(khaoz_gpu_buffer_unmap(owner, scene.shades[0], nullptr));
        ok(khaoz_gpu_submit(owner, scene.list, nullptr, 0, nullptr));
        check_pixels(owner, scene.staging, {255, 51, 255, 0x80});
    }

    TEST_CASE("MetalRepeatedDrawRefusesABufferInAFencedRead") {
        const channel_scene scene;
        const auto owner = scene.owner;
        const auto shades = scene.device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX) | abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        constexpr std::array full{1.f, 1.f, 1.f};
        ok(khaoz_gpu_buffer_update(owner, shades, 0, full.data(), sizeof(full), nullptr));
        const auto completed = scene.device.fence();
        const auto empty = scene.device.list();
        ok(khaoz_gpu_commands_begin(owner, empty, nullptr));
        ok(khaoz_gpu_commands_end(owner, empty, nullptr));
        ok(khaoz_gpu_submit(owner, empty, &completed, 1, nullptr));
        scene.device.wait();

        scene.begin();
        scene.bind_pipeline(0);
        scene.bind_tint(0);
        scene.bind_material(scene.clamped);
        ok(khaoz_gpu_commands_set_vertex_buffer(owner, scene.list, shades, 0, 0, nullptr));
        draw_triangle(owner, scene.list);
        draw_triangle(owner, scene.list);

        const khaoz::metal::completion_checkpoint_test_gate reserved(
            khaoz::metal::device_for(owner)->test_checkpoints().buffer_read_reserved);
        float value{};
        uint32_t complete{};
        auto read = std::async(std::launch::async, [&] {
            return khaoz_gpu_buffer_try_read(owner, shades, completed, 0, &value, sizeof(value), &complete, nullptr);
        });
        reserved.wait_until_entered();
        auto draw = record<khaoz_gpu_draw_desc>();
        draw.vertex_count = 3;
        draw.instance_count = 1;
        khaoz_gpu_refusal refusal{};
        const auto drawn = khaoz_gpu_commands_draw(owner, scene.list, &draw, &refusal);
        reserved.release();
        ok(read.get());
        CHECK(complete == 1);
        CHECK(value == full[0]);
        CHECK(drawn == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == shades);
        CHECK(refusal.existing_map_mode == abi_u32(KHAOZ_GPU_MAP_READ));

        draw_triangle(owner, scene.list);
        scene.submit();
        check_pixels(owner, scene.staging, {255, 51, 255, 0x80});
    }

    TEST_CASE("MetalEveryWindowARepeatedDrawReadsStaysProtected") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        const channel_scene scene;
        const auto owner = scene.owner;
        const auto indices = floats(owner, KHAOZ_GPU_BUFFER_INDEX, std::array<float, 6>{});
        shared_event_gate gate(khaoz::metal::device_for(owner)->adapter());
        scene.begin();
        auto& work = *khaoz::metal::list_for(owner, scene.list)->work;
        work.buffer().encodeWait(gate.event.get(), 1);
        scene.bind_pipeline(0);
        scene.bind_tint(0);
        scene.bind_material(scene.clamped);
        scene.bind_shade(0, 0);
        ok(khaoz_gpu_commands_set_index_buffer(owner, scene.list, indices, abi_u32(KHAOZ_GPU_INDEX_UINT32), 0,
                                               nullptr));

        auto vertices = record<khaoz_gpu_draw_desc>();
        vertices.vertex_count = 3;
        vertices.instance_count = 1;
        auto elements = record<khaoz_gpu_draw_indexed_desc>();
        elements.index_count = 3;
        elements.instance_count = 1;
        scene.clip_to_cell(0);
        ok(khaoz_gpu_commands_draw(owner, scene.list, &vertices, nullptr));
        vertices.first_vertex = 3;
        ok(khaoz_gpu_commands_draw(owner, scene.list, &vertices, nullptr));
        // An indexed draw reads its whole vertex buffer, so it takes the other one.
        scene.bind_shade(1, 0);
        ok(khaoz_gpu_commands_draw_indexed(owner, scene.list, &elements, nullptr));
        elements.first_index = 3;
        ok(khaoz_gpu_commands_draw_indexed(owner, scene.list, &elements, nullptr));
        scene.bind_tint(channel_scene::second_tint);
        scene.bind_shade(0, 0);
        vertices.first_vertex = 0;
        scene.clip_to_cell(1);
        ok(khaoz_gpu_commands_draw(owner, scene.list, &vertices, nullptr));
        scene.submit();

        constexpr float changed = 0.f;
        const auto refuses_write = [&](khaoz_gpu_handle buffer, uint32_t element) {
            CAPTURE(buffer);
            CAPTURE(element);
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_buffer_update(owner, buffer, element * sizeof(changed), &changed, sizeof(changed),
                                          &refusal) == KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
            CHECK(refusal.subject == buffer);
        };
        for (const uint32_t element : {0u, 5u}) {
            refuses_write(scene.shades[0], element);
            refuses_write(indices, element);
        }
        void* mapped{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_buffer_map(owner, scene.shades[0], abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, &refusal) ==
              KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
        ok(khaoz_gpu_buffer_update(owner, scene.tints, channel_scene::second_tint, &changed, sizeof(changed), nullptr));
        for (const auto released : {scene.shades[0], scene.shades[1], indices, scene.tint_set, scene.tints})
            ok(khaoz_gpu_resource_destroy(owner, released, nullptr));
        gate.release();
        std::array<pixel, 16> expected{};
        expected[0] = {255, 51, 102, 0x80};
        expected[1] = {204, 51, 255, 0x80};
        check_cells(owner, scene.staging, expected);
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
