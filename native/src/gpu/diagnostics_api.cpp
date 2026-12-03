#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"
#include "vulkan/device_open.hpp"

#include <algorithm>
#include <limits>
#include <optional>

namespace khaoz::gpu {
namespace {

[[noreturn]] void refuse_diagnostic_request(uint32_t flags) {
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE;
    details.invalid_value = flags;
    details.binding = KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "Pipeline diagnostic capture is unavailable"};
}

[[noreturn]] void refuse_backend(uint32_t backend) {
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE;
    details.invalid_value = backend;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The selected GPU backend is unavailable"};
}

struct budget_range {
    khaoz_gpu_diagnostic_budget_field field;
    uint32_t supplied;
    uint32_t minimum;
    uint32_t maximum;
};

void require_budget(khaoz_gpu_handle pipeline, const budget_range& budget) {
    if (budget.supplied >= budget.minimum && budget.supplied <= budget.maximum)
        return;
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET;
    details.subject = pipeline;
    details.binding = abi_u32(budget.field);
    details.invalid_value = budget.supplied;
    details.limit = budget.maximum;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Invalid pipeline diagnostic budget"};
}

void require_diagnostic_budgets(const khaoz_gpu_diagnostic_read_desc& request, khaoz_gpu_handle pipeline) {
    require_budget(pipeline,
                   {KHAOZ_GPU_DIAGNOSTIC_BUDGET_BYTES, request.byte_capacity, 0, KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES});
    require_budget(pipeline, {KHAOZ_GPU_DIAGNOSTIC_BUDGET_EXECUTABLES, request.max_executables, 1, 64});
    require_budget(pipeline, {KHAOZ_GPU_DIAGNOSTIC_BUDGET_STATISTICS_PER_EXECUTABLE,
                              request.max_statistics_per_executable, 0, 256});
    require_budget(pipeline, {KHAOZ_GPU_DIAGNOSTIC_BUDGET_TOTAL_STATISTICS, request.max_total_statistics, 0,
                              request.max_executables * request.max_statistics_per_executable});
    require_budget(pipeline, {KHAOZ_GPU_DIAGNOSTIC_BUDGET_TEXT_BYTES, request.max_text_utf8_bytes, 1, 256});
    require_budget(pipeline,
                   {KHAOZ_GPU_DIAGNOSTIC_BUDGET_COMPILER_FLAGS_BYTES, request.max_compiler_flags_utf8_bytes, 1, 16384});
    require_budget(pipeline,
                   {KHAOZ_GPU_DIAGNOSTIC_BUDGET_ENUMERATION_ATTEMPTS, request.max_enumeration_attempts, 1, 4});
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

khaoz_status KHAOZ_CALL khaoz_gpu_device_create_v2(const khaoz_gpu_device_diagnostic_desc* input, khaoz_gpu_handle* id,
                                                   khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto& request = descriptor(input);
        static_cast<void>(descriptor(&request.legacy));
        auto& token = output(id);
        token = 0;
        constexpr auto features =
            abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA) | abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS);
        if (request.legacy.validation > abi_u32(KHAOZ_GPU_VALIDATION_PROBE) ||
            request.backend > abi_u32(KHAOZ_GPU_BACKEND_METAL) || (request.diagnostic_features & ~features) != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Invalid diagnostic device options");
        const auto frames_in_flight =
            request.frames_in_flight == 0 ? khaoz::vulkan::default_frames_in_flight : request.frames_in_flight;
        if (!khaoz::vulkan::valid_frames_in_flight(frames_in_flight))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Invalid GPU device frame settings");
        if (request.backend != abi_u32(KHAOZ_GPU_BACKEND_VULKAN))
            refuse_backend(request.backend);
        token = khaoz::vulkan::open_gpu_device(request.legacy, {frames_in_flight, request.diagnostic_features});
    });
}

namespace {

struct pipeline_target {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle pipeline;
};

khaoz_status read_diagnostics(pipeline_target target, const khaoz_gpu_diagnostic_read_desc* input,
                              khaoz_gpu_diagnostic_read_result* output_record,
                              std::optional<khaoz_gpu_compiler_read_counts*> counts, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto [owner, pipeline] = target;
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const auto resource = registry().inspect(owner, pipeline, static_cast<khaoz_gpu_kind>(0));
        if (resource.kind() != abi_u32(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE) &&
            resource.kind() != abi_u32(KHAOZ_GPU_KIND_COMPUTE_PIPELINE))
            registry().inspect(owner, pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
        const auto request = descriptor(input);
        static_cast<void>(descriptor(output_record));
        if (counts)
            static_cast<void>(descriptor(*counts));
        const auto metadata = abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA);
        if (request.kind > metadata || (counts && request.kind != metadata))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Unknown pipeline diagnostic kind",
                   pipeline);
        require_diagnostic_budgets(request, pipeline);
        require_data(request.bytes, request.byte_capacity);
        const auto read = backend->read_pipeline_diagnostics(
            {owner, pipeline, static_cast<khaoz_gpu_diagnostic_read_kind>(request.kind), request.byte_capacity,
             request.max_executables, request.max_statistics_per_executable, request.max_total_statistics,
             request.max_text_utf8_bytes, request.max_compiler_flags_utf8_bytes, request.max_enumeration_attempts,
             counts.has_value()});
        *output_record = publish_diagnostics(read, {request.bytes, request.byte_capacity});
        if (counts) {
            auto observed = read.counts;
            observed.size = sizeof(observed);
            observed.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            **counts = observed;
            if (read.driver_failure)
                std::rethrow_exception(read.driver_failure);
        }
    });
}

} // namespace

// The registry validates both fixed-width handles by kind and owner.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_pipeline_read_diagnostics(khaoz_gpu_handle owner, khaoz_gpu_handle pipeline,
                                                            const khaoz_gpu_diagnostic_read_desc* input,
                                                            khaoz_gpu_diagnostic_read_result* output_record,
                                                            khaoz_gpu_refusal* refusal) {
    return read_diagnostics({owner, pipeline}, input, output_record, std::nullopt, refusal);
}

khaoz_status KHAOZ_CALL khaoz_gpu_pipeline_read_budgeted_diagnostics(khaoz_gpu_handle owner, khaoz_gpu_handle pipeline,
                                                                     const khaoz_gpu_diagnostic_read_desc* input,
                                                                     khaoz_gpu_diagnostic_read_result* output_record,
                                                                     khaoz_gpu_compiler_read_counts* counts,
                                                                     khaoz_gpu_refusal* refusal) {
    return read_diagnostics({owner, pipeline}, input, output_record, std::optional{counts}, refusal);
}
// NOLINTEND(bugprone-easily-swappable-parameters)
