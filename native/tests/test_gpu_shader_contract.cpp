#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/handles.hpp"

#include <memory>
#include <string>
#include <vector>

namespace {
using namespace khaoz::gpu;

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

constexpr uint32_t descriptor_header_size = 2 * sizeof(uint32_t);

struct forwarded_stage {
    uint32_t stage;
    uint32_t kind;
    std::string entry;
    std::string source;
    uint32_t precise_math;

    bool operator==(const forwarded_stage&) const = default;
};

struct shader_backend final : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::metal; }
    void require_call(khaoz_gpu_handle) override {}

    khaoz_gpu_handle create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind kind,
                                           const shader_program_request& request) override {
        for (const auto& stage : request.stages) {
            stages.push_back({stage.stage,
                              stage.kind,
                              {stage.entry_point, stage.entry_point_bytes},
                              {static_cast<const char*>(stage.bytes), stage.byte_count},
                              stage.precise_math});
        }
        bindings.assign(request.bindings.begin(), request.bindings.end());
        dimensions = request.workgroup;
        return registry().add(owner, kind, std::make_shared<int>());
    }

    std::vector<forwarded_stage> stages;
    std::vector<khaoz_gpu_shader_binding_v2> bindings;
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
        static constexpr char vertex_source[] = "vertex void position() {}";
        vertex.bytes = vertex_source;
        vertex.byte_count = sizeof(vertex_source) - 1;
        vertex.entry_point = "position";
        vertex.entry_point_bytes = 8;
        fragment = shader;
        fragment.stage = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        static constexpr char fragment_source[] = "fragment void color() {}";
        fragment.bytes = fragment_source;
        fragment.byte_count = sizeof(fragment_source) - 1;
        fragment.entry_point = "color";
        fragment.entry_point_bytes = 5;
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
        fixture.compute.size = descriptor_header_size;
        fixture.compute.workgroup_x = 0;
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ComputeProgramChecksVersion") {
        program_fixture fixture;
        fixture.compute.version++;
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("GraphicsProgramChecksSize") {
        program_fixture fixture;
        fixture.graphics.size = descriptor_header_size;
        fixture.graphics.vertex = &fixture.fragment;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("GraphicsProgramChecksVersion") {
        program_fixture fixture;
        fixture.graphics.version++;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderPayloadChecksSize") {
        program_fixture fixture;
        fixture.shader.size = descriptor_header_size;
        fixture.shader.precise_math = 42;
        fixture.refuse_compute(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderPayloadChecksVersion") {
        program_fixture fixture;
        fixture.fragment.version++;
        fixture.refuse_graphics(KHAOZ_GPU_REASON_DESCRIPTOR);
    }
    TEST_CASE("ShaderBindingChecksSize") {
        program_fixture fixture;
        fixture.binding.size = descriptor_header_size;
        fixture.binding.kind = 42;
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
        CHECK(fixture.refusal.expected_kind == abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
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
        fixture.refuse_compute(KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE);
        CHECK(fixture.refusal.expected_owner == 2u);
        CHECK(fixture.refusal.binding == 4u);
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
        CHECK(fixture.refusal.expected_kind == fixture.binding.metal_namespace);
        CHECK(fixture.refusal.invalid_value == fixture.binding.metal_index);
    }
    TEST_CASE("ShaderPayloadRejectsAnOverlongEntryPoint") {
        program_fixture fixture;
        fixture.shader.entry_point_bytes = KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES + 1u;
        fixture.refuse_compute(KHAOZ_GPU_REASON_SHADER_ENTRY_POINT);
        CHECK(fixture.refusal.invalid_value == fixture.shader.entry_point_bytes);
    }
    TEST_CASE("OnlyMslRequiresUniqueMetalArgumentIndices") {
        program_fixture fixture;
        auto second = fixture.binding;
        second.kind = abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER);
        second.metal_namespace = abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
        auto first = second;
        first.binding--;
        const std::array rows{first, second};
        fixture.compute.bindings = rows.data();
        fixture.compute.binding_count = static_cast<uint32_t>(rows.size());

        SUBCASE("MSL refuses the shared buffer index") {
            fixture.refuse_compute(KHAOZ_GPU_REASON_METAL_BINDING_DUPLICATE);
            CHECK(fixture.refusal.invalid_value == second.metal_index);
        }
        SUBCASE("SPIR-V forwards the distinct logical slots") {
            const std::array<uint32_t, 5> spirv{0x07230203u, 0x10000u, 0, 1, 0};
            fixture.shader.kind = abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_SPIRV);
            fixture.shader.bytes = spirv.data();
            fixture.shader.byte_count = sizeof(spirv);
            REQUIRE(khaoz_gpu_compute_program_create(fixture.owner, &fixture.compute, &fixture.result,
                                                     &fixture.refusal) == KHAOZ_OK);
            REQUIRE(fixture.backend->bindings.size() == rows.size());
            CHECK(fixture.backend->bindings[0].binding == first.binding);
            CHECK(fixture.backend->bindings[1].binding == second.binding);
        }
    }
    TEST_CASE("ComputeProgramRoutesTheTypedRequest") {
        program_fixture fixture;
        REQUIRE(khaoz_gpu_compute_program_create(fixture.owner, &fixture.compute, &fixture.result, &fixture.refusal) ==
                KHAOZ_OK);
        CHECK(registry().inspect(fixture.owner, fixture.result, KHAOZ_GPU_KIND_COMPUTE_PROGRAM).owner == fixture.owner);
        CHECK((fixture.backend->dimensions == std::array<uint32_t, 3>{8, 4, 2}));
        REQUIRE(fixture.backend->stages.size() == 1);
        CHECK((fixture.backend->stages[0] == forwarded_stage{abi_u32(KHAOZ_GPU_SHADER_COMPUTE),
                                                             abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL), "work",
                                                             "kernel void work() {}", 1}));
        REQUIRE(fixture.backend->bindings.size() == 1);
        const auto& row = fixture.backend->bindings.front();
        CHECK(row.metal_namespace == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE));
        CHECK(row.kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
        CHECK(row.metal_index == 3u);
        CHECK(row.set == 2u);
        CHECK(row.binding == 4u);
    }
    TEST_CASE("GraphicsProgramRoutesBothTypedStages") {
        program_fixture fixture;
        fixture.binding.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        REQUIRE(khaoz_gpu_graphics_program_create(fixture.owner, &fixture.graphics, &fixture.result,
                                                  &fixture.refusal) == KHAOZ_OK);
        CHECK(registry().inspect(fixture.owner, fixture.result, KHAOZ_GPU_KIND_SHADER_PROGRAM).owner == fixture.owner);
        CHECK(fixture.backend->dimensions[0] == 0u);
        REQUIRE(fixture.backend->stages.size() == 2);
        CHECK((fixture.backend->stages[0] == forwarded_stage{abi_u32(KHAOZ_GPU_SHADER_VERTEX),
                                                             abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL), "position",
                                                             "vertex void position() {}", 0}));
        CHECK((fixture.backend->stages[1] == forwarded_stage{abi_u32(KHAOZ_GPU_SHADER_FRAGMENT),
                                                             abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL), "color",
                                                             "fragment void color() {}", 1}));
        REQUIRE(fixture.backend->bindings.size() == 1);
        const auto& row = fixture.backend->bindings.front();
        CHECK(row.stages == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        CHECK(row.metal_namespace == abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE));
        CHECK(row.kind == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
        CHECK(row.metal_index == 3u);
        CHECK(row.set == 2u);
        CHECK(row.binding == 4u);
    }
}
