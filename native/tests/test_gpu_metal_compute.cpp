#include "gpu/metal/api.hpp"
#include "gpu_metal_command_witness.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <array>
#include <string_view>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

namespace khaoz::metal {
class compute_recording_test_access {
  public:
    static MTL::ComputeCommandEncoder* encoder(const compute_recording& work) { return work.encoder_.get(); }
};
} // namespace khaoz::metal

namespace {
constexpr auto compute = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
constexpr auto uniform_kind = abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER);
constexpr auto storage_kind = abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);

constexpr std::string_view source = R"(
#include <metal_stdlib>
using namespace metal;
kernel void seed(constant uint& input [[buffer(3)]], device uint& output [[buffer(6)]]) {
    output = input + 1;
}
kernel void step(device uint& output [[buffer(6)]]) {
    output *= 2;
}
)";

struct declared_buffer {
    uint32_t kind;
    uint32_t binding;
    uint32_t index;
};

struct compute_fixture : metal_fixture {
    using metal_fixture::metal_fixture;

    khaoz_status program(khaoz_gpu_handle& id, khaoz_gpu_refusal* refusal, dispatch_groups local = {1, 1, 1},
                         bool declared = true, std::string_view entry = "seed") const {
        auto stage = record<khaoz_gpu_shader_payload>();
        stage.kind = abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL);
        stage.stage = compute;
        stage.bytes = source.data();
        stage.byte_count = static_cast<uint32_t>(source.size());
        stage.entry_point = entry.data();
        stage.entry_point_bytes = static_cast<uint32_t>(entry.size());
        const std::array rows{
            row({.kind = uniform_kind, .binding = 0, .index = 3}),
            row({.kind = storage_kind, .binding = 1, .index = 6}),
        };
        auto desc = record<khaoz_gpu_compute_program_desc>();
        desc.shader = &stage;
        desc.bindings = rows.data();
        desc.binding_count = declared ? static_cast<uint32_t>(rows.size()) : 0u;
        desc.workgroup_x = local[0];
        desc.workgroup_y = local[1];
        desc.workgroup_z = local[2];
        return khaoz_gpu_compute_program_create(owner, &desc, &id, refusal);
    }

    khaoz_gpu_handle layout(bool dynamic = true, uint32_t visibility = compute) const {
        auto first = record<khaoz_gpu_resource_layout_element>();
        first.kind = uniform_kind;
        first.stages = visibility;
        first.dynamic_offset = dynamic ? 1u : 0u;
        auto second = record<khaoz_gpu_resource_layout_element>();
        second.kind = storage_kind;
        second.stages = compute;
        std::array elements{first, second};
        auto desc = record<khaoz_gpu_resource_layout_desc>();
        desc.elements = elements.data();
        desc.element_count = static_cast<uint32_t>(elements.size());
        khaoz_gpu_handle result{};
        ok(khaoz_gpu_resource_layout_create(owner, &desc, &result, nullptr));
        return result;
    }

    khaoz_status pipeline(khaoz_gpu_handle shader, const khaoz_gpu_handle* expected, khaoz_gpu_handle& result,
                          khaoz_gpu_refusal* refusal) const {
        auto desc = record<khaoz_gpu_compute_pipeline_desc>();
        desc.program = shader;
        desc.layouts = expected;
        desc.layout_count = expected == nullptr ? 0u : 1u;
        return khaoz_gpu_compute_pipeline_create(owner, &desc, &result, refusal);
    }

    khaoz_gpu_handle set(khaoz_gpu_handle layout_id, const std::array<khaoz_gpu_handle, 2>& resources) const {
        std::array entries{record<khaoz_gpu_resource_binding>(), record<khaoz_gpu_resource_binding>()};
        for (size_t i = 0; i < entries.size(); ++i) {
            entries[i].resource = resources[i];
            entries[i].range_bytes = sizeof(uint32_t);
        }
        auto desc = record<khaoz_gpu_resource_set_desc>();
        desc.layout = layout_id;
        desc.bindings = entries.data();
        desc.binding_count = static_cast<uint32_t>(entries.size());
        khaoz_gpu_handle result{};
        ok(khaoz_gpu_resource_set_create(owner, &desc, &result, nullptr));
        return result;
    }

    khaoz_status dispatch(khaoz_gpu_handle commands, khaoz_gpu_refusal* refusal,
                          dispatch_groups groups = {1, 1, 1}) const {
        auto desc = record<khaoz_gpu_dispatch_desc>();
        desc.group_count_x = groups[0];
        desc.group_count_y = groups[1];
        desc.group_count_z = groups[2];
        return khaoz_gpu_commands_dispatch(owner, commands, &desc, refusal);
    }

    static khaoz_gpu_shader_binding_v2 row(declared_buffer declaration) {
        auto result = record<khaoz_gpu_shader_binding_v2>();
        result.binding = declaration.binding;
        result.kind = declaration.kind;
        result.stages = compute;
        result.metal_namespace = abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
        result.metal_index = declaration.index;
        return result;
    }
};
} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalFramebufferBindsCloseComputeOnlyForAnOwedClear") {
        compute_fixture device;
        const auto owner = device.owner;
        const auto layout = device.layout();
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto set = device.set(layout, {uniform, storage});
        const uint32_t initial = 7;
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, &initial, sizeof(initial), nullptr));
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));

        std::array<khaoz_gpu_handle, 2> framebuffers{};
        for (auto& framebuffer : framebuffers) {
            auto image_desc = record<khaoz_gpu_texture_desc>();
            image_desc.width = image_desc.height = 1;
            image_desc.array_layers = image_desc.mip_levels = image_desc.sample_count = 1;
            image_desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
            image_desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
            khaoz_gpu_handle color{};
            ok(khaoz_gpu_texture_create(owner, &image_desc, &color, nullptr));
            auto desc = record<khaoz_gpu_framebuffer_desc>();
            desc.colors = &color;
            desc.color_count = 1;
            ok(khaoz_gpu_framebuffer_create(owner, &desc, &framebuffer, nullptr));
        }

        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffers[0], nullptr, nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, 0, nullptr));
        ok(device.dispatch(list, nullptr));
        auto& work = *khaoz::metal::list_for(owner, list)->work;
        const auto current = [&] { return khaoz::metal::compute_recording_test_access::encoder(work.compute); };
        const auto original = NS::RetainPtr(current());
        REQUIRE(original);
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffers[1], nullptr, nullptr));
        CHECK(current() == original.get());

        ok(device.dispatch(list, nullptr));
        const auto before_clear = NS::RetainPtr(current());
        REQUIRE(before_clear);
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.green = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffers[1], nullptr, nullptr));
        CHECK(current() == before_clear.get());
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffers[0], nullptr, nullptr));
        CHECK(current() == nullptr);
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();
    }

    TEST_CASE("MetalComputeDispatchRequiresRecordingAndPipeline") {
        compute_fixture device;
        const auto list = device.list();
        khaoz_gpu_refusal refusal{};
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND));
    }

    TEST_CASE("MetalComputePipelineChecksLocalSizeAndReflectedLayout") {
        compute_fixture device;
        const auto owner = device.owner;
        const auto layout = device.layout();
        const auto absent_stage = device.layout(true, abi_u32(KHAOZ_GPU_SHADER_VERTEX));
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        constexpr khaoz_gpu_handle untouched = 0x38f1;
        khaoz_gpu_handle pipeline = untouched;
        ok(device.program(program, nullptr));
        CHECK(device.pipeline(program, nullptr, pipeline, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS));
        CHECK(pipeline == untouched);
        CHECK(device.pipeline(program, &absent_stage, pipeline, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY));
        CHECK(refusal.shader_stage == compute);
        CHECK(pipeline == untouched);

        const auto adapter = khaoz::metal::device_for(owner);
        const auto limits = adapter->adapter().maxThreadsPerThreadgroup();
        const auto too_wide = static_cast<uint32_t>(limits.width) + 1;
        ok(device.program(program, nullptr, {too_wide, 1, 1}));
        CHECK(device.pipeline(program, &layout, pipeline, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_WORKGROUP_DIMENSION));
        CHECK(refusal.binding == 0);
        CHECK(refusal.invalid_value == too_wide);
        CHECK(pipeline == untouched);

        ok(device.program(program, nullptr, {1, 1, 1}, false));
        CHECK(device.pipeline(program, nullptr, pipeline, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS));
        CHECK(refusal.shader_stage == compute);
        CHECK(refusal.invalid_value == 3);
        CHECK(pipeline == untouched);
    }

    TEST_CASE("MetalComputeGuardsRequiredSetAndDynamicWindow") {
        compute_fixture device;
        const auto owner = device.owner;
        const auto layout = device.layout();
        const auto fixed = device.layout(false);
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto dynamic_set = device.set(layout, {uniform, storage});
        const auto fixed_set = device.set(fixed, {uniform, storage});
        auto sampler_elements = khaoz::metal::layout_for(owner, layout)->elements;
        sampler_elements[1].kind = abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER);
        auto sampler_layout_desc = record<khaoz_gpu_resource_layout_desc>();
        sampler_layout_desc.elements = sampler_elements.data();
        sampler_layout_desc.element_count = static_cast<uint32_t>(sampler_elements.size());
        khaoz_gpu_handle sampler_layout{};
        ok(khaoz_gpu_resource_layout_create(owner, &sampler_layout_desc, &sampler_layout, nullptr));
        const auto sampler_desc = record<khaoz_gpu_sampler_desc>();
        khaoz_gpu_handle sampler{};
        ok(khaoz_gpu_sampler_create(owner, &sampler_desc, &sampler, nullptr));
        const auto sampler_set = device.set(sampler_layout, {uniform, sampler});
        const auto list = device.list();
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        khaoz_gpu_refusal refusal{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));

        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_MISSING));
        CHECK(refusal.binding == 0);
        CHECK(khaoz_gpu_commands_set_compute_resource_set(owner, list, fixed_set, 0, 16, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT));
        CHECK(refusal.binding == 0);
        CHECK(refusal.invalid_value == 16);
        CHECK(khaoz_gpu_commands_set_compute_resource_set(owner, list, dynamic_set, 16, 0, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_SLOT));
        CHECK(refusal.invalid_value == 16);
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, fixed_set, 0, 0, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE));
        CHECK(refusal.binding == 0);
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, sampler_set, 0, 0, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE));
        CHECK(refusal.expected_owner == 0);
        CHECK(refusal.binding == 1);
        CHECK(refusal.shader_stage == compute);
        CHECK(refusal.actual_kind == storage_kind);
        CHECK(refusal.expected_kind == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_SAMPLER));
        CHECK(refusal.invalid_value == 6);
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, dynamic_set, 0, 1, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT));
        CHECK(refusal.dynamic_offset.caller_offset == 1);
        CHECK(refusal.dynamic_offset.range_bytes == sizeof(uint32_t));
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, dynamic_set, 0, 256, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE));
        CHECK(refusal.dynamic_offset.caller_offset == 256);
        CHECK(refusal.dynamic_offset.segment_stride == 256);
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, dynamic_set, 0, 0, nullptr));
        ok(device.dispatch(list, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();
    }

    TEST_CASE("MetalComputeDispatchAdmitsTheFullUnsignedGroupRange") {
        compute_fixture device;
        const auto owner = device.owner;
        const auto layout = device.layout();
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto set = device.set(layout, {uniform, storage});
        const auto list = device.list();
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, 0, nullptr));
        ok(device.dispatch(list, nullptr, {UINT32_MAX, 0, 1}));
        ok(device.dispatch(list, nullptr, {1, UINT32_MAX, 0}));
        ok(device.dispatch(list, nullptr, {0, 1, UINT32_MAX}));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();
    }

    TEST_CASE("MetalComputeHandoffsRetainStateAndOrderBlits") {
        compute_fixture device;
        const auto owner = device.owner;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto layout = device.layout();
        const auto set = device.set(layout, {uniform, storage});
        constexpr uint32_t before = 12, replacement = 77;
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, &before, sizeof(before), nullptr));
        khaoz_gpu_handle program{};
        std::array<khaoz_gpu_handle, 2> pipelines{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipelines[0], nullptr));
        ok(device.program(program, nullptr, {1, 1, 1}, true, "step"));
        ok(device.pipeline(program, &layout, pipelines[1], nullptr));

        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipelines[0], nullptr));
        ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, 0, nullptr));
        ok(device.dispatch(list, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, 0, 4, nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipelines[1], nullptr));
        ok(device.dispatch(list, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, 4, 4, nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, list, storage, 0, &replacement, sizeof(replacement), nullptr));
        ok(device.dispatch(list, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, 8, 4, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();

        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        const auto* words = static_cast<const uint32_t*>(mapped);
        CHECK(words[0] == 13u);
        CHECK(words[1] == 26u);
        CHECK(words[2] == 154u);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
    }

    TEST_CASE("MetalRepeatedComputeBindsRecordNoExtraCommands") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        compute_fixture device;
        const auto owner = device.owner;
        const auto second_window = khaoz::metal::device_for(owner)->uniform_alignment();
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = second_window * 2;
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_UNIFORM);
        khaoz_gpu_handle uniform{};
        ok(khaoz_gpu_buffer_create(owner, &desc, &uniform, nullptr));
        constexpr uint32_t first = 19, second = 71;
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, &first, sizeof(first), nullptr));
        ok(khaoz_gpu_buffer_update(owner, uniform, second_window, &second, sizeof(second), nullptr));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto layout = device.layout();
        const auto set = device.set(layout, {uniform, storage});
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));

        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        const auto dispatch_at = [&](uint32_t offset) {
            ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
            ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, offset, nullptr));
            ok(device.dispatch(list, nullptr));
        };
        dispatch_at(0);
        {
            const auto& work = khaoz::metal::list_for(owner, list)->work->compute;
            metal_command_witness witness(*khaoz::metal::compute_recording_test_access::encoder(work));
            CHECK(witness.count([&] { dispatch_at(0); }) == 1);
            CHECK(witness.count([&] { dispatch_at(second_window); }) == 2);
        }
        ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, 0, sizeof(second), nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();

        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(*static_cast<const uint32_t*>(mapped) == second + 1);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
    }

    TEST_CASE("MetalRepeatedDispatchKeepsItsBuffersProtected") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        compute_fixture device;
        const auto owner = device.owner;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const std::array storage{device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE)),
                                 device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE)),
                                 device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE))};
        const auto layout = device.layout();
        const std::array sets{device.set(layout, {uniform, storage[0]}), device.set(layout, {uniform, storage[1]}),
                              device.set(layout, {uniform, storage[2]})};
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));

        shared_event_gate gate(khaoz::metal::device_for(owner)->adapter());
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        khaoz::metal::list_for(owner, list)->work->buffer().encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
        for (const auto set : sets) {
            ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, 0, nullptr));
            ok(device.dispatch(list, nullptr));
            ok(device.dispatch(list, nullptr));
        }

        void* mapped{};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_buffer_map(owner, storage.back(), abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, nullptr));
        CHECK(device.dispatch(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == storage.back());
        ok(khaoz_gpu_buffer_unmap(owner, storage.back(), nullptr));
        ok(device.dispatch(list, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));

        constexpr uint32_t changed = 7;
        for (const auto buffer : storage) {
            CAPTURE(buffer);
            CHECK(khaoz_gpu_buffer_update(owner, buffer, 0, &changed, sizeof(changed), &refusal) ==
                  KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
            CHECK(refusal.subject == buffer);
        }
        gate.release();
        device.wait();
    }

    TEST_CASE("MetalComputeReadsCapturedUniformWindowsInReverseSubmitOrder") {
        compute_fixture device(2);
        const auto owner = device.owner;
        const auto alignment = khaoz::metal::device_for(owner)->uniform_alignment();
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = alignment * 2;
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_UNIFORM);
        khaoz_gpu_handle uniform{};
        ok(khaoz_gpu_buffer_create(owner, &desc, &uniform, nullptr));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto layout = device.layout();
        const auto set = device.set(layout, {uniform, storage});
        khaoz_gpu_handle program{};
        khaoz_gpu_handle pipeline{};
        ok(device.program(program, nullptr));
        ok(device.pipeline(program, &layout, pipeline, nullptr));

        constexpr uint32_t initial = 3;
        ok(khaoz_gpu_buffer_update(owner, uniform, alignment, &initial, sizeof(initial), nullptr));
        const auto first = device.list();
        const auto second = device.list();
        for (const auto list : {first, second}) {
            const bool earlier = list == first;
            const uint32_t payload = earlier ? 19u : 71u;
            ok(khaoz_gpu_commands_begin(owner, list, nullptr));
            ok(khaoz_gpu_commands_update_buffer(owner, list, uniform, alignment, &payload, sizeof(payload), nullptr));
            ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
            ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, alignment, nullptr));
            ok(device.dispatch(list, nullptr));
            ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, earlier ? 0u : 4u, 4, nullptr));
            ok(khaoz_gpu_commands_end(owner, list, nullptr));
        }
        ok(khaoz_gpu_submit(owner, second, nullptr, 0, nullptr));
        ok(khaoz_gpu_submit(owner, first, nullptr, 0, nullptr));
        device.wait();

        for (const auto list : {first, second}) {
            ok(khaoz_gpu_commands_begin(owner, list, nullptr));
            ok(khaoz_gpu_commands_set_compute_pipeline(owner, list, pipeline, nullptr));
            ok(khaoz_gpu_commands_set_compute_resource_set(owner, list, set, 0, alignment, nullptr));
            ok(device.dispatch(list, nullptr));
            ok(khaoz_gpu_commands_copy_buffer(owner, list, storage, 0, staging, list == first ? 8u : 12u, 4, nullptr));
            ok(khaoz_gpu_commands_end(owner, list, nullptr));
            ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        }
        device.wait();

        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        const auto* words = static_cast<const uint32_t*>(mapped);
        CHECK(words[0] == 20u);
        CHECK(words[1] == 72u);
        CHECK(words[2] == 20u);
        CHECK(words[3] == 72u);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
    }
}
