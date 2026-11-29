#include "dispatch.hpp"
#include "shader_program.hpp"

#include <cstring>
#include <exception>
#include <utility>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

shader_code read_stage(const khaoz_gpu_shader_stage_desc* input, khaoz_gpu_shader_stage stage, bool float_controls) {
    const auto& desc = descriptor(input);
    constexpr auto header_bytes = 5 * sizeof(uint32_t);
    if (desc.spirv_bytes < header_bytes || desc.spirv_bytes % sizeof(uint32_t) != 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_SPIRV_LENGTH);
        details.invalid_value = desc.spirv_bytes;
        details.shader_stage = abi_u32(stage);
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "SPIR-V requires a header and whole words"};
    }
    if (desc.precise > 1)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The shader precision flag is invalid");
    if (desc.precise != 0 && !float_controls) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_FLOAT_CONTROLS);
        details.shader_stage = abi_u32(stage);
        throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The adapter lacks binary32 float controls"};
    }

    require_data(desc.spirv, desc.spirv_bytes);
    require_data(desc.entry_point, desc.entry_point_bytes);
    if (desc.entry_point_bytes == 0 || std::memchr(desc.entry_point, 0, desc.entry_point_bytes) != nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The shader entry point is invalid");

    shader_code code{std::vector<uint32_t>(desc.spirv_bytes / sizeof(uint32_t)),
                     std::string(desc.entry_point, desc.entry_point_bytes), desc.precise != 0};
    std::memcpy(code.words.data(), desc.spirv, desc.spirv_bytes);
    return code;
}

shader_stage compile_stage(shader_module_cache& cache, shader_code code) {
    auto name = code.entry_point;
    return {cache.get_or_create(std::move(code)), std::move(name)};
}

std::shared_ptr<shader_program> create_program(device& owner, const khaoz_gpu_shader_program_desc& desc) {
    auto vertex = read_stage(desc.vertex, KHAOZ_GPU_SHADER_VERTEX, owner.physical.shader_float_controls);
    auto fragment = read_stage(desc.fragment, KHAOZ_GPU_SHADER_FRAGMENT, owner.physical.shader_float_controls);
    require_data(desc.bindings, desc.binding_count);
    auto program = std::make_shared<shader_program>();
    program->bindings.reserve(desc.binding_count);
    for (const auto& binding : std::span(desc.bindings, desc.binding_count)) {
        const auto& item = descriptor(&binding);
        if (item.kind > abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "The shader resource kind is invalid");
        program->bindings.push_back(item);
    }

    program->vertex = compile_stage(owner.shader_modules, std::move(vertex));
    program->fragment = compile_stage(owner.shader_modules, std::move(fragment));
    return program;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_gpu_shader_program_create(khaoz_gpu_handle owner,
                                                        const khaoz_gpu_shader_program_desc* desc,
                                                        khaoz_gpu_handle* program, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(program) = 0;
        const auto& request = descriptor(desc);
        std::shared_ptr<shader_program> value;
        std::exception_ptr failure;
        try {
            value = device.while_unlocked(lock, [&] { return create_program(device, request); });
        } catch (...) {
            failure = std::current_exception();
        }

        if (device.is_lost())
            require_unfaulted(VK_ERROR_DEVICE_LOST);
        if (failure)
            std::rethrow_exception(failure);
        device.require_live();
        *program = registry().add(owner, KHAOZ_GPU_KIND_SHADER_PROGRAM, std::move(value));
    });
}
