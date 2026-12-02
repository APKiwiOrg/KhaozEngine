#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"
#include "vulkan/device_open.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::gpu {
namespace {

[[noreturn]] void refuse_diagnostic_request(uint32_t flags) {
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE;
    details.invalid_value = flags;
    details.binding = KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "Pipeline diagnostic capture is unavailable"};
}

khaoz_gpu_diagnostic_read_result publish_diagnostics(const diagnostic_read& read, std::span<uint8_t> output) {
    khaoz_gpu_diagnostic_read_result result{
        sizeof(result),     KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(read.status), abi_u32(read.reason), 0,
        read.required_bytes};
    if (read.status != KHAOZ_GPU_DIAGNOSTIC_AVAILABLE)
        return result;
    if (read.bytes.size() > output.size()) {
        result.status = KHAOZ_GPU_DIAGNOSTIC_INVALID;
        result.reason = KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED;
        result.required_bytes =
            static_cast<uint32_t>(std::min<size_t>(read.bytes.size(), std::numeric_limits<uint32_t>::max()));
        return result;
    }
    std::ranges::copy(read.bytes, output.begin());
    result.written_bytes = static_cast<uint32_t>(read.bytes.size());
    return result;
}

} // namespace

void backend_device::freeze_pipeline_diagnostics(uint32_t flags) {
    if (flags != 0)
        refuse_diagnostic_request(flags);
}

diagnostic_read backend_device::read_pipeline_diagnostics(const diagnostic_request& request) {
    require_call(request.owner);
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE;
    details.subject = request.pipeline;
    details.invalid_value = abi_u32(request.kind);
    details.binding = KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "Pipeline diagnostic reads are unavailable"};
}

} // namespace khaoz::gpu

using namespace khaoz::gpu;

khaoz_status KHAOZ_CALL khaoz_gpu_device_create_v2(const khaoz_gpu_device_desc_v2* input, khaoz_gpu_handle* id,
                                                   khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto& request = descriptor(input);
        static_cast<void>(descriptor(&request.legacy));
        auto& token = output(id);
        token = 0;
        constexpr auto features =
            abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA) | abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS);
        if (request.backend > abi_u32(KHAOZ_GPU_BACKEND_METAL) || (request.diagnostic_features & ~features) != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Invalid diagnostic device options");
        if (request.backend != abi_u32(KHAOZ_GPU_BACKEND_VULKAN))
            refuse_diagnostic_request(request.diagnostic_features);
        token = khaoz::vulkan::open_gpu_device(request.legacy, request.diagnostic_features);
    });
}

// The registry validates both fixed-width handles by kind and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_pipeline_read_diagnostics(khaoz_gpu_handle owner, khaoz_gpu_handle pipeline,
                                                            const khaoz_gpu_diagnostic_read_desc* input,
                                                            khaoz_gpu_diagnostic_read_result* output_record,
                                                            khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const auto resource = registry().inspect(owner, pipeline, static_cast<khaoz_gpu_kind>(0));
        if (resource.kind() != abi_u32(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE) &&
            resource.kind() != abi_u32(KHAOZ_GPU_KIND_COMPUTE_PIPELINE))
            registry().inspect(owner, pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
        const auto request = descriptor(input);
        static_cast<void>(descriptor(output_record));
        if (request.kind > abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Unknown pipeline diagnostic kind",
                   pipeline);
        require_data(request.bytes, request.byte_capacity);
        const auto read = backend->read_pipeline_diagnostics(
            {owner, pipeline, static_cast<khaoz_gpu_diagnostic_read_kind>(request.kind), request.byte_capacity,
             request.max_executables, request.max_statistics_per_executable, request.max_total_statistics,
             request.max_text_utf8_bytes, request.max_compiler_flags_utf8_bytes, request.max_enumeration_attempts});
        *output_record = publish_diagnostics(read, {request.bytes, request.byte_capacity});
    });
}
