#include <doctest/doctest.h>

#include "gpu/dispatch.hpp"
#include "gpu/handles.hpp"
#include "gpu/shader_backend.hpp"

#include <memory>
#include <string_view>

namespace {
using namespace khaoz::gpu;

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

struct shader_backend final : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::metal; }
    void require_call(khaoz_gpu_handle) override {}

    khaoz_gpu_handle create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind kind,
                                           const shader_program_request& request) override {
        REQUIRE(request.bindings.size() == 1);
        REQUIRE(request.stages.size() == (kind == KHAOZ_GPU_KIND_COMPUTE_PROGRAM ? 1u : 2u));
        const auto& supplied = request.stages.back();
        CHECK(supplied.stage ==
              abi_u32(kind == KHAOZ_GPU_KIND_COMPUTE_PROGRAM ? KHAOZ_GPU_SHADER_COMPUTE : KHAOZ_GPU_SHADER_FRAGMENT));
        CHECK(supplied.kind == abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL));
        const std::string_view entry{supplied.entry_point, supplied.entry_point_bytes};
        const std::string_view source{static_cast<const char*>(supplied.bytes), supplied.byte_count};
        CHECK(entry == "work");
        CHECK(source == "kernel void work() {}");
        CHECK(request.bindings.front().metal_namespace == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE));
        CHECK(request.bindings.front().kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
        CHECK(request.bindings.front().metal_index == 3u);
        CHECK(request.bindings.front().set == 2u);
        CHECK(request.bindings.front().binding == 4u);
        CHECK(request.stages.back().precise_math == 1u);
        dimensions = request.workgroup;
        return registry().add(owner, kind, std::make_shared<int>());
    }

    std::array<uint32_t, 3> dimensions{};
};

struct program_fixture {
    program_fixture() {
        shader.stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
        shader.kind = abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL);
        static constexpr char source[] = "kernel void work() {}";
        shader.bytes = source;
        shader.byte_count = sizeof(source) - 1;
        shader.entry_point = "work";
        shader.entry_point_bytes = 4;
        shader.precise_math = 1;
        vertex = shader;
        vertex.stage = abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        vertex.precise_math = 0;
        fragment = shader;
        fragment.stage = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        binding.set = 2;
        binding.binding = 4;
        binding.kind = abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE);
        binding.stages = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
        binding.metal_index = 3;
        binding.metal_namespace = abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE);
        compute.shader = &shader;
        compute.bindings = &binding;
        compute.binding_count = 1;
        compute.workgroup_x = 8;
        compute.workgroup_y = 4;
        compute.workgroup_z = 2;
        graphics.vertex = &vertex;
        graphics.fragment = &fragment;
        graphics.bindings = &binding;
        graphics.binding_count = 1;
        owner = registry().add_device(backend);
    }

    ~program_fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    void refuse_compute(khaoz_gpu_reason reason) {
        CHECK(khaoz_gpu_compute_program_create(owner, &compute, &result, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(reason));
        CHECK(result == 123u);
    }

    void refuse_graphics(khaoz_gpu_reason reason) {
        binding.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        CHECK(khaoz_gpu_graphics_program_create(owner, &graphics, &result, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(reason));
        CHECK(result == 123u);
    }

    std::shared_ptr<shader_backend> backend{std::make_shared<shader_backend>()};
    khaoz_gpu_handle owner{};
    khaoz_gpu_handle result{123};
    khaoz_gpu_refusal refusal{};
    khaoz_gpu_shader_payload shader = record<khaoz_gpu_shader_payload>();
    khaoz_gpu_shader_payload vertex{};
    khaoz_gpu_shader_payload fragment{};
    khaoz_gpu_shader_binding_v2 binding = record<khaoz_gpu_shader_binding_v2>();
    khaoz_gpu_compute_program_desc compute = record<khaoz_gpu_compute_program_desc>();
    khaoz_gpu_graphics_program_desc graphics = record<khaoz_gpu_graphics_program_desc>();
};
} // namespace

TEST_SUITE("GpuShaderContract") {
    TEST_CASE("ComputeProgramChecksSize") {
        program_fixture fixture;
        fixture.compute.size = sizeof(uint32_t);
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ComputeProgramChecksVersion") {
        program_fixture fixture;
        fixture.compute.version++;
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("GraphicsProgramChecksSize") {
        program_fixture fixture;
        fixture.graphics.size = sizeof(uint32_t);
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("GraphicsProgramChecksVersion") {
        program_fixture fixture;
        fixture.graphics.version++;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderPayloadChecksSize") {
        program_fixture fixture;
        fixture.shader.size = sizeof(uint32_t);
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderPayloadChecksVersion") {
        program_fixture fixture;
        fixture.fragment.version++;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderBindingChecksSize") {
        program_fixture fixture;
        fixture.binding.size = sizeof(uint32_t);
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderBindingChecksVersion") {
        program_fixture fixture;
        fixture.binding.version++;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ComputeProgramRejectsTheWrongStage") {
        program_fixture fixture;
        fixture.shader.stage = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        fixture.refuse_compute(KHAOZ_GPU_REASON_SHADER_STAGE);
        CHECK(fixture.refusal.shader_stage == fixture.shader.stage);
    }
    TEST_CASE("ComputeProgramIdentifiesTheZeroWorkgroupAxis") {
        program_fixture fixture;
        fixture.compute.workgroup_y = 0;
        fixture.refuse_compute(KHAOZ_GPU_REASON_WORKGROUP_DIMENSION);
        CHECK(fixture.refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
        CHECK(fixture.refusal.binding == 1u);
        CHECK(fixture.refusal.invalid_value == 0u);
    }
    TEST_CASE("ProgramRejectsTheWrongMetalNamespace") {
        program_fixture fixture;
        fixture.binding.metal_namespace = abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
        fixture.refuse_compute(KHAOZ_GPU_REASON_SHADER_BINDING);
        CHECK(fixture.refusal.expected_owner == 2u);
        CHECK(fixture.refusal.binding == 4u);
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
    }
    TEST_CASE("ShaderPayloadRejectsAnOverlongEntryPoint") {
        program_fixture fixture;
        fixture.shader.entry_point_bytes = KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES + 1u;
        fixture.refuse_compute(KHAOZ_GPU_REASON_SHADER_ENTRY_POINT);
        CHECK(fixture.refusal.invalid_value == fixture.shader.entry_point_bytes);
    }
    TEST_CASE("ComputeProgramRoutesTheTypedRequest") {
        program_fixture fixture;
        REQUIRE(khaoz_gpu_compute_program_create(fixture.owner, &fixture.compute, &fixture.result, &fixture.refusal) ==
                KHAOZ_OK);
        CHECK(registry().inspect(fixture.owner, fixture.result, KHAOZ_GPU_KIND_COMPUTE_PROGRAM).owner == fixture.owner);
        CHECK(fixture.backend->dimensions[0] == 8u);
        CHECK(fixture.backend->dimensions[1] == 4u);
        CHECK(fixture.backend->dimensions[2] == 2u);
    }
    TEST_CASE("GraphicsProgramRoutesTheTypedFragment") {
        program_fixture fixture;
        fixture.binding.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        REQUIRE(khaoz_gpu_graphics_program_create(fixture.owner, &fixture.graphics, &fixture.result,
                                                  &fixture.refusal) == KHAOZ_OK);
        CHECK(registry().inspect(fixture.owner, fixture.result, KHAOZ_GPU_KIND_SHADER_PROGRAM).owner == fixture.owner);
        CHECK(fixture.backend->dimensions[0] == 0u);
    }
}
