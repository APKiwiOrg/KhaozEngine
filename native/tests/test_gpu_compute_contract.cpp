#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"

#include <memory>
#include <unordered_map>
#include <vector>

namespace {
using namespace khaoz::gpu;

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

constexpr uint32_t header_size = 2 * sizeof(uint32_t);

struct command_record {
    khaoz_gpu_handle graphics_pipeline{};
    resource_set_binding graphics_binding{};
    khaoz_gpu_handle compute_pipeline{};
    resource_set_binding compute_binding{};
    dispatch_groups dispatched{};
};

struct compute_backend final : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle) override {}

    khaoz_gpu_handle create_compute_pipeline(khaoz_gpu_handle owner, const compute_pipeline_request& request) override {
        program = request.program;
        layouts.assign(request.layouts.begin(), request.layouts.end());
        return registry().add(owner, KHAOZ_GPU_KIND_COMPUTE_PIPELINE, std::make_shared<int>());
    }

    void set_compute_pipeline(khaoz_gpu_handle, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline) override {
        record_for(commands).compute_pipeline = pipeline;
    }

    void set_compute_resource_set(khaoz_gpu_handle, khaoz_gpu_handle commands,
                                  const resource_set_binding& binding) override {
        record_for(commands).compute_binding = binding;
    }

    dispatch_groups compute_dispatch_limits(khaoz_gpu_handle, khaoz_gpu_handle commands) override {
        if (record_for(commands).compute_pipeline == 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND,
                   "Dispatch requires a compute pipeline", commands);
        return maximum;
    }

    void dispatch_compute(khaoz_gpu_handle, khaoz_gpu_handle commands, const dispatch_groups& groups) override {
        record_for(commands).dispatched = groups;
    }

    command_record& record_for(khaoz_gpu_handle commands) { return recordings[commands]; }

    static constexpr dispatch_groups maximum{32, 16, 8};
    khaoz_gpu_handle program{};
    std::vector<khaoz_gpu_handle> layouts;
    std::unordered_map<khaoz_gpu_handle, command_record> recordings;
};

struct compute_fixture {
    compute_fixture() {
        create.program = program;
        create.layouts = layouts.data();
        create.layout_count = static_cast<uint32_t>(layouts.size());
        dispatch.group_count_x = 2;
        dispatch.group_count_y = 3;
        dispatch.group_count_z = 4;
    }

    ~compute_fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    khaoz_gpu_handle add(khaoz_gpu_kind kind) const { return registry().add(owner, kind, std::make_shared<int>()); }

    void bind_compute() {
        REQUIRE(khaoz_gpu_compute_pipeline_create(owner, &create, &result, &refusal) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_set_compute_pipeline(owner, commands, result, &refusal) == KHAOZ_OK);
    }

    void refuse_create(khaoz_status status, khaoz_gpu_reason reason) {
        CHECK(khaoz_gpu_compute_pipeline_create(owner, &create, &result, &refusal) == status);
        CHECK(refusal.reason == abi_u32(reason));
        CHECK(result == 123u);
    }

    void refuse_dispatch(khaoz_gpu_reason reason) {
        CHECK(khaoz_gpu_commands_dispatch(owner, commands, &dispatch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(reason));
        CHECK(backend->record_for(commands).dispatched == dispatch_groups{});
    }

    std::shared_ptr<compute_backend> backend{std::make_shared<compute_backend>()};
    khaoz_gpu_handle owner{registry().add_device(backend)};
    khaoz_gpu_handle program{add(KHAOZ_GPU_KIND_COMPUTE_PROGRAM)};
    std::array<khaoz_gpu_handle, 2> layouts{add(KHAOZ_GPU_KIND_RESOURCE_LAYOUT), add(KHAOZ_GPU_KIND_RESOURCE_LAYOUT)};
    khaoz_gpu_handle commands{add(KHAOZ_GPU_KIND_COMMANDS)};
    khaoz_gpu_compute_pipeline_desc create = record<khaoz_gpu_compute_pipeline_desc>();
    khaoz_gpu_dispatch_desc dispatch = record<khaoz_gpu_dispatch_desc>();
    khaoz_gpu_handle result{123};
    khaoz_gpu_refusal refusal{};
};
} // namespace

TEST_SUITE("GpuComputeContract") {
    TEST_CASE("ComputePipelineChecksSize") {
        compute_fixture fixture;
        fixture.create.size = header_size;
        fixture.create.layouts = nullptr;
        fixture.refuse_create(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("ComputePipelineChecksVersion") {
        compute_fixture fixture;
        fixture.create.version++;
        fixture.refuse_create(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("DispatchChecksSize") {
        compute_fixture fixture;
        fixture.bind_compute();
        fixture.dispatch.size = header_size;
        fixture.dispatch.group_count_y = compute_backend::maximum[1] + 1u;
        fixture.refuse_dispatch(KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("DispatchChecksVersion") {
        compute_fixture fixture;
        fixture.bind_compute();
        fixture.dispatch.version++;
        fixture.refuse_dispatch(KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("ComputePipelineRoutesProgramAndLogicalLayouts") {
        compute_fixture fixture;
        REQUIRE(khaoz_gpu_compute_pipeline_create(fixture.owner, &fixture.create, &fixture.result, &fixture.refusal) ==
                KHAOZ_OK);
        CHECK(fixture.backend->program == fixture.program);
        CHECK(fixture.backend->layouts ==
              std::vector<khaoz_gpu_handle>(fixture.layouts.begin(), fixture.layouts.end()));
        CHECK(registry().inspect(fixture.owner, fixture.result, KHAOZ_GPU_KIND_COMPUTE_PIPELINE).owner ==
              fixture.owner);
    }

    TEST_CASE("ComputePipelineRejectsGraphicsProgram") {
        compute_fixture fixture;
        fixture.create.program = fixture.add(KHAOZ_GPU_KIND_SHADER_PROGRAM);
        fixture.refuse_create(KHAOZ_ERROR_WRONG_KIND, KHAOZ_GPU_REASON_KIND);
        CHECK(fixture.refusal.subject == fixture.create.program);
        CHECK(fixture.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_COMPUTE_PROGRAM));
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_SHADER_PROGRAM));
    }

    TEST_CASE("ComputePipelineRejectsForeignLayout") {
        compute_fixture fixture;
        const compute_fixture foreign;
        fixture.layouts[1] = foreign.layouts[1];
        fixture.refuse_create(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_OWNER);
        CHECK(fixture.refusal.subject == foreign.layouts[1]);
        CHECK(fixture.refusal.expected_owner == fixture.owner);
        CHECK(fixture.refusal.actual_owner == foreign.owner);
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_RESOURCE_LAYOUT));
    }

    TEST_CASE("ComputeBindRejectsGraphicsPipeline") {
        compute_fixture fixture;
        const auto graphics = fixture.add(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
        CHECK(khaoz_gpu_commands_set_compute_pipeline(fixture.owner, fixture.commands, graphics, &fixture.refusal) ==
              KHAOZ_ERROR_WRONG_KIND);
        CHECK(fixture.refusal.subject == graphics);
        CHECK(fixture.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_COMPUTE_PIPELINE));
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE));
        fixture.refuse_dispatch(KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND);
        fixture.bind_compute();
        CHECK(khaoz_gpu_commands_dispatch(fixture.owner, fixture.commands, &fixture.dispatch, &fixture.refusal) ==
              KHAOZ_OK);
    }

    TEST_CASE("ComputeBindRoutesSetSlotAndCallerOffset") {
        compute_fixture fixture;
        const auto set = fixture.add(KHAOZ_GPU_KIND_RESOURCE_SET);
        constexpr uint32_t slot = 3;
        constexpr uint32_t offset = 256;
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, fixture.commands, set, slot, offset,
                                                            &fixture.refusal) == KHAOZ_OK);
        const auto& binding = fixture.backend->record_for(fixture.commands).compute_binding;
        CHECK(binding.set == set);
        CHECK(binding.slot == slot);
        CHECK(binding.dynamic_offset == offset);
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, fixture.commands, 0, slot, 0,
                                                            &fixture.refusal) == KHAOZ_OK);
        CHECK(binding.set == 0u);
        CHECK(binding.slot == slot);
    }

    TEST_CASE("ComputeBindsUseTheirCommandList") {
        compute_fixture fixture;
        const auto first = fixture.commands;
        const auto second = fixture.add(KHAOZ_GPU_KIND_COMMANDS);
        const auto first_pipeline = fixture.add(KHAOZ_GPU_KIND_COMPUTE_PIPELINE);
        const auto second_pipeline = fixture.add(KHAOZ_GPU_KIND_COMPUTE_PIPELINE);
        const auto first_set = fixture.add(KHAOZ_GPU_KIND_RESOURCE_SET);
        const auto second_set = fixture.add(KHAOZ_GPU_KIND_RESOURCE_SET);
        REQUIRE(khaoz_gpu_commands_set_compute_pipeline(fixture.owner, first, first_pipeline, &fixture.refusal) ==
                KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_set_compute_pipeline(fixture.owner, second, second_pipeline, &fixture.refusal) ==
                KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, first, first_set, 1, 256,
                                                            &fixture.refusal) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, second, second_set, 2, 512,
                                                            &fixture.refusal) == KHAOZ_OK);

        const auto& first_record = fixture.backend->record_for(first);
        CHECK(first_record.compute_pipeline == first_pipeline);
        CHECK(first_record.compute_binding.set == first_set);
        CHECK(first_record.compute_binding.slot == 1);
        CHECK(first_record.compute_binding.dynamic_offset == 256);
        const auto& second_record = fixture.backend->record_for(second);
        CHECK(second_record.compute_pipeline == second_pipeline);
        CHECK(second_record.compute_binding.set == second_set);
        CHECK(second_record.compute_binding.slot == 2);
        CHECK(second_record.compute_binding.dynamic_offset == 512);
    }

    TEST_CASE("ComputeBindsPreserveGraphicsBindings") {
        compute_fixture fixture;
        const auto graphics = fixture.add(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
        const auto graphics_set = fixture.add(KHAOZ_GPU_KIND_RESOURCE_SET);
        const auto compute_set = fixture.add(KHAOZ_GPU_KIND_RESOURCE_SET);
        auto& record = fixture.backend->record_for(fixture.commands);
        record.graphics_pipeline = graphics;
        record.graphics_binding = {graphics_set, 1, 256};

        fixture.bind_compute();
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, fixture.commands, compute_set, 1, 512,
                                                            &fixture.refusal) == KHAOZ_OK);

        CHECK(record.graphics_pipeline == graphics);
        CHECK(record.graphics_binding.set == graphics_set);
        CHECK(record.graphics_binding.slot == 1);
        CHECK(record.graphics_binding.dynamic_offset == 256);
        CHECK(record.compute_pipeline == fixture.result);
        CHECK(record.compute_binding.set == compute_set);
        CHECK(record.compute_binding.slot == 1);
        CHECK(record.compute_binding.dynamic_offset == 512);
    }

    TEST_CASE("DispatchChecksEachAxisAndAllowsZero") {
        compute_fixture fixture;
        fixture.bind_compute();
        const auto limits = compute_backend::maximum;
        const std::array counts{&fixture.dispatch.group_count_x, &fixture.dispatch.group_count_y,
                                &fixture.dispatch.group_count_z};
        for (uint32_t axis = 0; axis < limits.size(); ++axis)
            *counts[axis] = limits[axis] + 1u;
        for (uint32_t axis = 0; axis < limits.size(); ++axis) {
            fixture.refuse_dispatch(KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT);
            CHECK(fixture.refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
            CHECK(fixture.refusal.binding == axis);
            CHECK(fixture.refusal.invalid_value == limits[axis] + 1u);
            CHECK(fixture.refusal.limit == limits[axis]);
            *counts[axis] = limits[axis];
        }

        fixture.dispatch.group_count_z = 0;
        REQUIRE(khaoz_gpu_commands_dispatch(fixture.owner, fixture.commands, &fixture.dispatch, &fixture.refusal) ==
                KHAOZ_OK);
        const dispatch_groups expected{limits[0], limits[1], 0};
        CHECK(fixture.backend->record_for(fixture.commands).dispatched == expected);
    }
}
