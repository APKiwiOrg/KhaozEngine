#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"

#include <memory>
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

struct compute_backend final : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::metal; }
    void require_call(khaoz_gpu_handle) override {}

    khaoz_gpu_handle create_compute_pipeline(khaoz_gpu_handle owner, const compute_pipeline_request& request) override {
        program = request.program;
        layouts.assign(request.layouts.begin(), request.layouts.end());
        return registry().add(owner, KHAOZ_GPU_KIND_COMPUTE_PIPELINE, std::make_shared<int>());
    }

    void set_compute_pipeline(khaoz_gpu_handle, khaoz_gpu_handle, khaoz_gpu_handle pipeline) override {
        compute_pipeline = pipeline;
    }

    void set_compute_resource_set(khaoz_gpu_handle, khaoz_gpu_handle, const resource_set_binding& binding) override {
        compute_binding = binding;
    }

    dispatch_groups compute_dispatch_limits(khaoz_gpu_handle, khaoz_gpu_handle commands) override {
        if (compute_pipeline == 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND,
                   "Dispatch requires a compute pipeline", commands);
        return maximum;
    }

    void dispatch_compute(khaoz_gpu_handle, khaoz_gpu_handle, const dispatch_groups& groups) override {
        dispatched = groups;
    }

    static constexpr dispatch_groups maximum{32, 16, 8};
    khaoz_gpu_handle program{};
    std::vector<khaoz_gpu_handle> layouts;
    khaoz_gpu_handle compute_pipeline{};
    resource_set_binding compute_binding{};
    dispatch_groups dispatched{};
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
        CHECK(backend->dispatched == dispatch_groups{});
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
        const auto& binding = fixture.backend->compute_binding;
        CHECK(binding.set == set);
        CHECK(binding.slot == slot);
        CHECK(binding.dynamic_offset == offset);
        REQUIRE(khaoz_gpu_commands_set_compute_resource_set(fixture.owner, fixture.commands, 0, slot, 0,
                                                            &fixture.refusal) == KHAOZ_OK);
        CHECK(binding.set == 0u);
        CHECK(binding.slot == slot);
    }

    TEST_CASE("DispatchChecksEachAxisAndAllowsZero") {
        compute_fixture fixture;
        fixture.bind_compute();
        const auto limits = compute_backend::maximum;
        const std::array counts{&fixture.dispatch.group_count_x, &fixture.dispatch.group_count_y,
                                &fixture.dispatch.group_count_z};
        for (uint32_t axis = 0; axis < limits.size(); ++axis) {
            const auto original = *counts[axis];
            *counts[axis] = limits[axis] + 1u;
            fixture.refuse_dispatch(KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT);
            CHECK(fixture.refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
            CHECK(fixture.refusal.binding == axis);
            CHECK(fixture.refusal.invalid_value == limits[axis] + 1u);
            CHECK(fixture.refusal.limit == limits[axis]);
            *counts[axis] = original;
        }

        fixture.dispatch.group_count_x = limits[0];
        fixture.dispatch.group_count_y = limits[1];
        fixture.dispatch.group_count_z = 0;
        REQUIRE(khaoz_gpu_commands_dispatch(fixture.owner, fixture.commands, &fixture.dispatch, &fixture.refusal) ==
                KHAOZ_OK);
        const dispatch_groups expected{limits[0], limits[1], 0};
        CHECK(fixture.backend->dispatched == expected);
    }
}
