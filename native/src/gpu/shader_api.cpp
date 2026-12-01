#include "abi/utf8.hpp"
#include "dispatch.hpp"
#include "handles.hpp"
#include "shader_backend.hpp"

#include <limits>
#include <unordered_set>

namespace {
using namespace khaoz::gpu;

[[noreturn]] void refuse_stage(khaoz_gpu_reason reason, const khaoz_gpu_shader_payload& shader, uint32_t value,
                               const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.shader_stage = shader.stage;
    details.invalid_value = value;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

bool valid_text(const char* text, uint32_t bytes) {
    if (text == nullptr || bytes == 0)
        return false;
    const std::string_view value{text, bytes};
    return value.find('\0') == std::string_view::npos && khaoz::abi::valid_utf8(value);
}

khaoz_gpu_shader_payload checked_stage(const khaoz_gpu_shader_payload* input, khaoz_gpu_shader_stage stage) {
    const auto& shader = descriptor(input);
    if (shader.stage != abi_u32(stage))
        refuse_stage(KHAOZ_GPU_REASON_SHADER_STAGE, shader, shader.stage,
                     "The program contains the wrong shader stage");
    if (shader.precise_math > 1)
        refuse_stage(KHAOZ_GPU_REASON_INVALID_ARGUMENT, shader, shader.precise_math, "Invalid precise math flag");
    if (shader.entry_point_bytes > KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES ||
        !valid_text(shader.entry_point, shader.entry_point_bytes))
        refuse_stage(KHAOZ_GPU_REASON_SHADER_ENTRY_POINT, shader, shader.entry_point_bytes, "Invalid UTF-8 entry name");

    switch (shader.kind) {
    case abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_SPIRV):
        if (shader.byte_count < 5 * sizeof(uint32_t) || shader.byte_count % sizeof(uint32_t) != 0)
            refuse_stage(KHAOZ_GPU_REASON_SPIRV_LENGTH, shader, shader.byte_count,
                         "SPIR-V requires a header and whole words");
        require_data(shader.bytes, shader.byte_count);
        break;
    case abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL):
        if (!valid_text(static_cast<const char*>(shader.bytes), shader.byte_count))
            refuse_stage(KHAOZ_GPU_REASON_SHADER_PAYLOAD, shader, shader.kind, "MSL requires nonempty UTF-8 source");
        break;
    default:
        refuse_stage(KHAOZ_GPU_REASON_SHADER_PAYLOAD, shader, shader.kind, "Unknown shader payload kind");
    }
    return shader;
}

uint32_t metal_namespace(uint32_t kind) {
    switch (kind) {
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY):
    case abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE):
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_TEXTURE);
    case abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER):
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_SAMPLER);
    default:
        return abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER);
    }
}

[[noreturn]] void refuse_binding(const khaoz_gpu_shader_binding_v2& binding, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_SHADER_BINDING);
    details.expected_owner = binding.set;
    details.binding = binding.binding;
    details.shader_stage = binding.stages;
    details.actual_kind = binding.kind;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

std::span<const khaoz_gpu_shader_binding_v2> checked_bindings(std::span<const khaoz_gpu_shader_binding_v2> bindings,
                                                              uint32_t stages) {
    std::unordered_set<uint64_t> logical_slots;
    std::unordered_set<uint64_t> metal_slots;
    for (const auto& row : bindings) {
        const auto& binding = descriptor(&row);
        if (binding.kind > abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER) || binding.stages == 0 ||
            (binding.stages & ~stages) != 0 || binding.metal_namespace != metal_namespace(binding.kind))
            refuse_binding(binding, "Invalid shader resource kind, visibility or Metal namespace");
        if (!logical_slots.insert((uint64_t{binding.set} << 32u) | binding.binding).second)
            refuse_binding(binding, "Duplicate logical set and binding");
        if (!metal_slots.insert((uint64_t{binding.metal_namespace} << 32u) | binding.metal_index).second)
            refuse_binding(binding, "Duplicate Metal argument index in a namespace");
    }
    return bindings;
}

std::array<uint32_t, 3> checked_workgroup(const khaoz_gpu_compute_program_desc& desc) {
    const std::array size{desc.workgroup_x, desc.workgroup_y, desc.workgroup_z};
    uint32_t product = 1;
    for (uint32_t axis = 0; axis < size.size(); ++axis) {
        if (const uint32_t dimension = size[axis];
            dimension != 0 && product <= std::numeric_limits<uint32_t>::max() / dimension) {
            product *= dimension;
        } else {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_WORKGROUP_DIMENSION);
            details.shader_stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
            details.binding = axis;
            details.invalid_value = size[axis];
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Invalid compute workgroup size"};
        }
    }
    return size;
}

auto backend_for(khaoz_gpu_handle owner) {
    auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
    backend->require_call(owner);
    return backend;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_gpu_compute_program_create(khaoz_gpu_handle owner,
                                                         const khaoz_gpu_compute_program_desc* input,
                                                         khaoz_gpu_handle* program, khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        const auto& desc = descriptor(input);
        auto& result = output(program);
        const auto backend = backend_for(owner);
        const std::array stages{checked_stage(desc.shader, KHAOZ_GPU_SHADER_COMPUTE)};
        require_data(desc.bindings, desc.binding_count);
        const auto bindings = checked_bindings({desc.bindings, desc.binding_count}, abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
        const auto workgroup = checked_workgroup(desc);
        result = backend->create_shader_program(owner, KHAOZ_GPU_KIND_COMPUTE_PROGRAM, {stages, bindings, workgroup});
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_graphics_program_create(khaoz_gpu_handle owner,
                                                          const khaoz_gpu_graphics_program_desc* input,
                                                          khaoz_gpu_handle* program, khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        const auto& desc = descriptor(input);
        auto& result = output(program);
        const auto backend = backend_for(owner);
        const std::array stages{checked_stage(desc.vertex, KHAOZ_GPU_SHADER_VERTEX),
                                checked_stage(desc.fragment, KHAOZ_GPU_SHADER_FRAGMENT)};
        if (stages.front().kind != stages.back().kind)
            refuse_stage(KHAOZ_GPU_REASON_SHADER_PAYLOAD, stages.back(), stages.back().kind,
                         "A graphics program uses one shader payload kind");
        require_data(desc.bindings, desc.binding_count);
        const auto bindings = checked_bindings({desc.bindings, desc.binding_count},
                                               abi_u32(KHAOZ_GPU_SHADER_VERTEX) | abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        result = backend->create_shader_program(owner, KHAOZ_GPU_KIND_SHADER_PROGRAM, {stages, bindings, {}});
    });
}
