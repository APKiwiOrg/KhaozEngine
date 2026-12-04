#include "device.hpp"
#include "driver_refusal.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {
using namespace gpu;

[[noreturn]] void refuse_stage(khaoz_gpu_reason reason, uint32_t actual, uint32_t expected, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.shader_stage = actual;
    details.expected_kind = expected;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

uint32_t actual_graphics_stage(MTL::FunctionType kind) {
    switch (kind) {
    case MTL::FunctionTypeVertex:
        return abi_u32(KHAOZ_GPU_SHADER_VERTEX);
    case MTL::FunctionTypeFragment:
        return abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
    case MTL::FunctionTypeKernel:
        return abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
    default:
        return 0;
    }
}

void validate_bindings(std::span<const khaoz_gpu_shader_binding_v2> rows) {
    constexpr std::array capacities{buffer_argument_limit, 128u, 16u};
    for (const auto& row : rows) {
        const auto capacity = capacities[row.metal_namespace];
        if (row.metal_index < capacity && row.set < 16)
            continue;
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT);
        details.expected_owner = row.set;
        details.binding = row.binding;
        details.shader_stage = row.stages;
        details.actual_kind = row.kind;
        details.expected_kind = row.metal_namespace;
        details.invalid_value = row.metal_index;
        details.limit = capacity;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal shader argument is outside its table"};
    }
}

} // namespace

shader_cache::stage_key shader_cache::key_for(const khaoz_gpu_shader_payload& payload) {
    if (payload.kind != abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL)) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_SHADER_PAYLOAD_MISMATCH);
        details.shader_stage = payload.stage;
        details.invalid_value = payload.kind;
        details.expected_kind = abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_MSL);
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal graphics compiler needs bundled MSL"};
    }
    return {{static_cast<const char*>(payload.bytes), payload.byte_count},
            {payload.entry_point, payload.entry_point_bytes},
            payload.stage,
            MTL::LanguageVersion3_2,
            payload.stage == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT) || payload.precise_math == 0,
            false};
}

std::shared_ptr<const compiled_stage> shader_cache::compile(MTL::Device& adapter, const stage_key& key) {
    const auto source = NS::TransferPtr(NS::String::alloc()->init(key.source.c_str(), NS::UTF8StringEncoding));
    const auto entry = NS::TransferPtr(NS::String::alloc()->init(key.entry.c_str(), NS::UTF8StringEncoding));
    const auto options = NS::TransferPtr(MTL::CompileOptions::alloc()->init());
    options->setLanguageVersion(key.language);
    options->setFastMathEnabled(key.fast_math);
    options->setPreserveInvariance(key.preserve_invariance);
    NS::Error* error{};
    auto library = NS::TransferPtr(adapter.newLibrary(source.get(), options.get(), &error));
    if (!library)
        refuse_apple(KHAOZ_GPU_REASON_METAL_LIBRARY_REJECTED, error, "newLibraryWithSource", key.stage);
    auto function = NS::TransferPtr(library->newFunction(entry.get()));
    if (!function)
        refuse_apple(KHAOZ_GPU_REASON_METAL_FUNCTION_MISSING, nullptr, "newFunctionWithName", key.stage);
    const auto actual = actual_graphics_stage(function->functionType());
    if (actual != key.stage)
        refuse_stage(KHAOZ_GPU_REASON_SHADER_STAGE, actual, key.stage, "The Metal entry has a different function type");
    return std::make_shared<const compiled_stage>(compiled_stage{std::move(library), std::move(function)});
}

std::shared_ptr<const compiled_stage> shader_cache::lookup(const stage_key& key) {
    const std::lock_guard lock(gate_);
    const auto found = stages_.find(key);
    return found == stages_.end() ? nullptr : found->second;
}

std::shared_ptr<shader_program> shader_cache::load(MTL::Device& adapter, const shader_program_request& request) {
    std::array keys{key_for(request.stages[0]), key_for(request.stages[1])};
    validate_bindings(request.bindings);
    auto result = std::make_shared<shader_program>();
    result->bindings.assign(request.bindings.begin(), request.bindings.end());
    std::ranges::sort(result->bindings, {}, [](const auto& row) { return std::pair{row.set, row.binding}; });
    for (std::size_t i = 0; i < keys.size(); ++i) {
        result->stages[i] = lookup(keys[i]);
        if (!result->stages[i])
            result->stages[i] = compile(adapter, keys[i]);
    }

    decltype(result->stages) shared;
    {
        const std::lock_guard lock(gate_);
        for (std::size_t i = 0; i < keys.size(); ++i)
            shared[i] = stages_.try_emplace(std::move(keys[i]), result->stages[i]).first->second;
    }
    result->stages = std::move(shared);
    return result;
}

khaoz_gpu_handle device::create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind kind,
                                               const shader_program_request& request) {
    if (kind != KHAOZ_GPU_KIND_SHADER_PROGRAM)
        return backend_device::create_shader_program(owner, kind, request);
    const device_activity::lease active(activity());
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    route().require_live();
    auto program = programs_.load(adapter(), request);
    route().require_live();
    return registry().add(owner, kind, program);
}

} // namespace khaoz::metal
