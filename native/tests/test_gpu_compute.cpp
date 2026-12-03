#include "gpu/abi_u32.hpp"
#include "gpu_test_device.hpp"

#include <array>

namespace {

using namespace khaoz::gpu::test;

constexpr std::array<uint32_t, 35> empty_compute{
    0x07230203, 0x00010000, 0,          5,          0, 0x00020011, 1, 0x0003000e, 0, 1,          0x0005000f, 5,
    1,          0x6e69616d, 0,          0x00060010, 1, 17,         1, 1,          1, 0x00020013, 2,          0x00030021,
    3,          2,          0x00050036, 2,          1, 0,          3, 0x000200f8, 4, 0x000100fd, 0x00010038,
};

headless sync_device() {
    auto request = headless_request();
    request.validation = KHAOZ_GPU_VALIDATION_SYNC;
    return headless{request};
}

struct program_request {
    khaoz_gpu_shader_payload stage{sizeof(stage),
                                   KHAOZ_GPU_DESCRIPTOR_VERSION,
                                   KHAOZ_GPU_SHADER_COMPUTE,
                                   KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                   empty_compute.data(),
                                   "main",
                                   sizeof(empty_compute),
                                   4,
                                   0};
    khaoz_gpu_compute_program_desc description{
        sizeof(description), KHAOZ_GPU_DESCRIPTOR_VERSION, &stage, nullptr, 0, 1, 1, 1};
};

khaoz_gpu_handle compute_layout(const headless& device, khaoz_gpu_resource_kind kind, bool dynamic = false) {
    const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                    khaoz::gpu::abi_u32(kind), KHAOZ_GPU_SHADER_COMPUTE,
                                                    dynamic ? 1u : 0u};
    const khaoz_gpu_resource_layout_desc description{sizeof(description), KHAOZ_GPU_DESCRIPTOR_VERSION, &element, 1};
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(device.id, &description, &layout, nullptr));
    return layout;
}

khaoz_gpu_handle make_pipeline(const headless& device, khaoz_gpu_handle layout = 0) {
    program_request request;
    const khaoz_gpu_shader_binding_v2 uniform{sizeof(uniform),
                                              KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              0,
                                              0,
                                              KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                              KHAOZ_GPU_SHADER_COMPUTE,
                                              0,
                                              KHAOZ_GPU_METAL_NAMESPACE_BUFFER};
    if (layout != 0) {
        request.description.bindings = &uniform;
        request.description.binding_count = 1;
    }
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_compute_program_create(device.id, &request.description, &program, nullptr));
    const khaoz_gpu_compute_pipeline_desc create{sizeof(create), KHAOZ_GPU_DESCRIPTOR_VERSION, program,
                                                 layout == 0 ? nullptr : &layout, layout == 0 ? 0u : 1u};
    khaoz_gpu_handle pipeline{};
    ok(khaoz_gpu_compute_pipeline_create(device.id, &create, &pipeline, nullptr));
    ok(khaoz_gpu_resource_destroy(device.id, program, nullptr));
    return pipeline;
}

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("ComputeDynamicWindowChecksTheRotatedFrameSegment") {
        auto device = sync_device();
        const auto layout = compute_layout(device, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, true);
        const auto pipeline = make_pipeline(device, layout);
        constexpr uint32_t stride = 768;
        constexpr uint32_t range_start = 256;
        constexpr uint32_t range_size = 16;
        const khaoz_gpu_buffer_desc buffer{sizeof(buffer), KHAOZ_GPU_DESCRIPTOR_VERSION, stride,
                                           KHAOZ_GPU_BUFFER_UNIFORM};
        khaoz_gpu_handle target{};
        ok(khaoz_gpu_buffer_create(device.id, &buffer, &target, nullptr));

        const khaoz_gpu_resource_binding window{sizeof(window), KHAOZ_GPU_DESCRIPTOR_VERSION, target, range_start,
                                                range_size};
        const khaoz_gpu_resource_set_desc create{sizeof(create), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &window, 1};
        khaoz_gpu_handle set{};
        ok(khaoz_gpu_resource_set_create(device.id, &create, &set, nullptr));

        const uint32_t data = 13;
        const auto first = device.recording();
        ok(khaoz_gpu_commands_update_buffer(device.id, first, target, 0, &data, sizeof(data), nullptr));
        ok(khaoz_gpu_commands_end(device.id, first, nullptr));
        ok(khaoz_gpu_submit(device.id, first, nullptr, 0, nullptr));

        const auto second = device.recording();
        ok(khaoz_gpu_commands_update_buffer(device.id, second, target, 0, &data, sizeof(data), nullptr));
        ok(khaoz_gpu_commands_set_compute_pipeline(device.id, second, pipeline, nullptr));
        const khaoz_gpu_dispatch_desc dispatch{sizeof(dispatch), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_commands_set_compute_resource_set(device.id, second, set, 0, 1, nullptr));
        CHECK(khaoz_gpu_commands_dispatch(device.id, second, &dispatch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT);
        CHECK(refusal.dynamic_offset.ring_base == stride);
        CHECK(refusal.dynamic_offset.range_offset == range_start);
        CHECK(refusal.dynamic_offset.caller_offset == 1);

        ok(khaoz_gpu_commands_set_compute_resource_set(device.id, second, set, 0, stride, nullptr));
        CHECK(khaoz_gpu_commands_dispatch(device.id, second, &dispatch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE);
        CHECK(refusal.dynamic_offset.segment_stride == stride);
        CHECK(refusal.dynamic_offset.range_bytes == range_size);

        ok(khaoz_gpu_commands_set_compute_resource_set(device.id, second, set, 0, 256, nullptr));
        ok(khaoz_gpu_commands_dispatch(device.id, second, &dispatch, nullptr));
        ok(khaoz_gpu_commands_end(device.id, second, nullptr));
        ok(khaoz_gpu_submit(device.id, second, nullptr, 0, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ComputeSetRequiresAStorageViewForAStorageImage") {
        auto device = sync_device();
        const auto layout = compute_layout(device, KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE);
        khaoz_gpu_texture_desc description{};
        description.size = sizeof(description);
        description.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        description.width = description.height = description.mip_levels = description.array_layers =
            description.sample_count = 1;
        description.format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        description.usage = KHAOZ_GPU_TEXTURE_SAMPLED;
        const auto sampled = device.texture(description);
        khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sampled, 0, 0};
        const khaoz_gpu_resource_set_desc create{sizeof(create), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &binding, 1};
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_handle set{};
        CHECK(khaoz_gpu_resource_set_create(device.id, &create, &set, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_SET_TEXTURE_USAGE);
        CHECK(refusal.subject == sampled);
        CHECK(refusal.invalid_value == KHAOZ_GPU_TEXTURE_SAMPLED);

        description.usage = KHAOZ_GPU_TEXTURE_STORAGE;
        binding.resource = device.texture(description);
        ok(khaoz_gpu_resource_set_create(device.id, &create, &set, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ComputeWritableBufferCanAlsoBindReadOnly") {
        auto device = sync_device();
        const auto writable = device.buffer(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        const khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, writable, 0, 16};
        khaoz_gpu_resource_set_desc create{sizeof(create), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, &binding, 1};
        khaoz_gpu_handle set{};
        create.layout = compute_layout(device, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);
        ok(khaoz_gpu_resource_set_create(device.id, &create, &set, nullptr));
        create.layout = compute_layout(device, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY);
        ok(khaoz_gpu_resource_set_create(device.id, &create, &set, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ComputeProgramRequiresTheNamedComputeEntry") {
        auto device = sync_device();
        program_request request;
        request.stage.entry_point = "other";
        request.stage.entry_point_bytes = 5;
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_handle program = 123;
        CHECK(khaoz_gpu_compute_program_create(device.id, &request.description, &program, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_SHADER_ENTRY_POINT);
        CHECK(refusal.shader_stage == KHAOZ_GPU_SHADER_COMPUTE);
        CHECK(program == 123);

        request.stage.entry_point = "main";
        request.stage.entry_point_bytes = 4;
        ok(khaoz_gpu_compute_program_create(device.id, &request.description, &program, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ComputeProgramChecksTheDeclaredLocalSizeAgainstSpirv") {
        auto device = sync_device();
        program_request request;
        request.description.workgroup_y = 2;
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_handle program = 123;
        CHECK(khaoz_gpu_compute_program_create(device.id, &request.description, &program, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WORKGROUP_DIMENSION);
        CHECK(refusal.shader_stage == KHAOZ_GPU_SHADER_COMPUTE);
        CHECK(refusal.binding == 1);
        CHECK(refusal.invalid_value == request.description.workgroup_y);
        CHECK(program == 123);

        request.description.workgroup_y = 1;
        ok(khaoz_gpu_compute_program_create(device.id, &request.description, &program, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ComputeDispatchRequiresPipelineAndUsesTheDeviceLimit") {
        auto device = sync_device();
        const auto commands = device.recording();
        khaoz_gpu_dispatch_desc dispatch{sizeof(dispatch), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_dispatch(device.id, commands, &dispatch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND);

        const auto pipeline = make_pipeline(device);
        ok(khaoz_gpu_commands_set_compute_pipeline(device.id, commands, pipeline, nullptr));
        dispatch.group_count_y = UINT32_MAX;
        CHECK(khaoz_gpu_commands_dispatch(device.id, commands, &dispatch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT);
        CHECK(refusal.binding == 1);
        CHECK(refusal.invalid_value == dispatch.group_count_y);
        CHECK(refusal.limit >= 65535);
        CHECK(refusal.limit < dispatch.group_count_y);
        dispatch.group_count_y = 1;
        ok(khaoz_gpu_commands_dispatch(device.id, commands, &dispatch, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
        device.verify_and_close();
    }
}

#ifndef _WIN32
#include "gpu_wait_control.hpp"

#include <atomic>
#include <future>

TEST_SUITE("GpuWait") {
    TEST_CASE("ComputeRecordingLeavesDeviceAvailable") {
        const wait_control control;
        auto device = sync_device();
        const auto commands = device.recording();
        const auto pipeline = make_pipeline(device);
        const khaoz_gpu_dispatch_desc dispatch{sizeof(dispatch), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        bool bind = false;
        SUBCASE("pipeline bind") { bind = true; }
        SUBCASE("dispatch") { ok(khaoz_gpu_commands_set_compute_pipeline(device.id, commands, pipeline, nullptr)); }

        std::atomic_bool worker_completed{false};
        control.invoke(gpu_fixture_command::hold_compute_recording);
        auto recorded = std::async(std::launch::async, [&] {
            const auto status = bind ? khaoz_gpu_commands_set_compute_pipeline(device.id, commands, pipeline, nullptr)
                                     : khaoz_gpu_commands_dispatch(device.id, commands, &dispatch, nullptr);
            worker_completed.store(true);
            control.invoke(gpu_fixture_command::release_compute_recording);
            return status;
        });
        control.invoke(gpu_fixture_command::await_compute_recording);
        if (worker_completed.load()) {
            const auto status = recorded.get();
            CAPTURE(status);
            FAIL("Compute recording completed before entering the Vulkan driver");
        }
        uint32_t completed{};
        const auto status = khaoz_gpu_device_wait(device.id, 0, &completed, nullptr);
        control.invoke(gpu_fixture_command::release_compute_recording);
        ok(recorded.get());
        CHECK(status == KHAOZ_OK);
        CHECK(completed == 1);
        device.verify_and_close();
    }

    TEST_CASE("ComputePipelineChecksCombinedStorageImageLimits") {
        const wait_control control;
        uint32_t stage{};
        auto limit = KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES;
        SUBCASE("per stage") {
            control.invoke(gpu_fixture_command::limit_compute_stage_images);
            stage = KHAOZ_GPU_SHADER_COMPUTE;
            limit = KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES;
        }
        SUBCASE("whole layout") { control.invoke(gpu_fixture_command::limit_compute_layout_images); }
        auto device = sync_device();
        const auto layout = compute_layout(device, KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE);
        const std::array layouts{layout, layout};
        const khaoz_gpu_shader_binding_v2 first{sizeof(first),
                                                KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                0,
                                                0,
                                                KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE,
                                                KHAOZ_GPU_SHADER_COMPUTE,
                                                0,
                                                KHAOZ_GPU_METAL_NAMESPACE_TEXTURE};
        auto second = first;
        second.set = 1;
        const std::array bindings{first, second};
        program_request request;
        request.description.bindings = bindings.data();
        request.description.binding_count = 1;
        khaoz_gpu_handle program{};
        ok(khaoz_gpu_compute_program_create(device.id, &request.description, &program, nullptr));
        khaoz_gpu_compute_pipeline_desc make{sizeof(make), KHAOZ_GPU_DESCRIPTOR_VERSION, program, layouts.data(), 1};
        khaoz_gpu_handle pipeline{};
        ok(khaoz_gpu_compute_pipeline_create(device.id, &make, &pipeline, nullptr));

        request.description.binding_count = 2;
        ok(khaoz_gpu_compute_program_create(device.id, &request.description, &make.program, nullptr));
        make.layout_count = 2;
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_handle rejected = 123;
        CHECK(khaoz_gpu_compute_pipeline_create(device.id, &make, &rejected, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(rejected == 123);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT);
        CHECK(refusal.binding == limit);
        CHECK(refusal.shader_stage == stage);
        CHECK(refusal.invalid_value == 2);
        CHECK(refusal.limit == 1);
        device.verify_and_close();
    }
}
#endif
