#include "api.hpp"
#include "compute_pipeline.hpp"
#include "gpu/diagnostic_json.hpp"
#include "pipeline.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {

using namespace gpu;

void require_count(NS::UInteger count, uint32_t limit) {
    if (count > limit)
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
}

std::string_view counter_name(const NS::String* name, uint32_t limit) {
    if (name == nullptr)
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    const auto length = name->lengthOfBytes(NS::UTF8StringEncoding);
    require_count(length, limit);
    const auto* utf8 = name->utf8String();
    if (utf8 == nullptr || length == 0 || !diagnostic_utf8({utf8, length}))
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    return {utf8, length};
}

void write_counter_sets(diagnostic_json& json, const NS::Array* sets, uint32_t text_limit, uint32_t& remaining) {
    if (sets == nullptr)
        return;
    const auto count = sets->count();
    require_count(count, timestamp_support::max_sets);
    require_count(count, remaining);
    remaining -= static_cast<uint32_t>(count);
    for (NS::UInteger i = 0; i < count; ++i) {
        const auto* set = sets->object<MTL::CounterSet>(i);
        if (set == nullptr || set->counters() == nullptr)
            throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
        const auto* counters = set->counters();
        const auto rows = counters->count();
        require_count(rows, timestamp_support::max_counters_per_set);
        require_count(rows, remaining);
        remaining -= static_cast<uint32_t>(rows);

        if (i != 0)
            json.append(",");
        json.append("{\"name\":");
        json.quote(counter_name(set->name(), text_limit));
        json.append(",\"counters\":[");
        for (NS::UInteger j = 0; j < rows; ++j) {
            const auto* counter = counters->object<MTL::Counter>(j);
            if (j != 0)
                json.append(",");
            json.quote(counter_name(counter != nullptr ? counter->name() : nullptr, text_limit));
        }
        json.append("]}");
    }
}

void write_sampling_points(diagnostic_json& json, MTL::Device& adapter, uint32_t& remaining) {
    bool first = true;
    for (unsigned point = MTL::CounterSamplingPointAtStageBoundary; point <= MTL::CounterSamplingPointAtBlitBoundary;
         ++point) {
        if (!adapter.supportsCounterSampling(static_cast<MTL::CounterSamplingPoint>(point)))
            continue;
        require_count(1, remaining);
        --remaining;
        if (!first)
            json.append(",");
        json.number(point);
        first = false;
    }
}

diagnostic_read read_witness(const pipeline_witness& witness, const diagnostic_request& request) {
    if (witness.json.empty())
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING};
    const auto bytes = static_cast<uint32_t>(witness.json.size());
    if (bytes > request.byte_capacity || witness.compiler_flags_bytes > request.max_compiler_flags_utf8_bytes)
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED, {}, bytes};
    return {
        KHAOZ_GPU_DIAGNOSTIC_AVAILABLE, KHAOZ_GPU_DIAGNOSTIC_NONE, {witness.json.begin(), witness.json.end()}, bytes};
}

diagnostic_read read_metadata(MTL::Device& adapter, const timestamp_support* timestamps,
                              const diagnostic_request& request, const compute_pipeline* compute) {
    const uint32_t stages = compute != nullptr ? 1u : 2u;
    require_count(stages, request.max_executables);
    const auto maximum = std::min(request.max_statistics_per_executable, request.max_total_statistics / stages);
    auto remaining = maximum;

    diagnostic_json json(request.byte_capacity);
    json.append("{\"schema\":\"khaoz.metal.hardware-metadata/1\"");
    if (compute != nullptr) {
        json.append(",\"executionWidth\":");
        json.number(compute->state->threadExecutionWidth());
        json.append(",\"maximumThreads\":");
        json.number(compute->state->maxTotalThreadsPerThreadgroup());
    }
    if (timestamps != nullptr) {
        require_count(1, remaining);
        --remaining;
        json.append(",\"timestampStatus\":");
        json.number(abi_u32(timestamps->status));
        json.append(",\"sets\":[");
        write_counter_sets(json, adapter.counterSets(), request.max_text_utf8_bytes, remaining);
        json.append("],\"points\":[");
        write_sampling_points(json, adapter, remaining);
        json.append("]");
    }
    json.append("}");

    diagnostic_read read{KHAOZ_GPU_DIAGNOSTIC_AVAILABLE, KHAOZ_GPU_DIAGNOSTIC_NONE, json.take()};
    read.required_bytes = static_cast<uint32_t>(read.bytes.size());
    read.counts.flags = abi_u32(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT) |
                        abi_u32(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT_COMPLETE) |
                        abi_u32(KHAOZ_GPU_COMPILER_TOTAL_STATISTICS);
    read.counts.executable_count = stages;
    read.counts.total_statistics = uint64_t{maximum - remaining} * stages;
    return read;
}

} // namespace

void device::freeze_pipeline_diagnostics(uint32_t flags) {
    if ((flags & gpu::abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS)) != 0)
        backend_device::freeze_pipeline_diagnostics(flags);
    compiler_metadata_ = (flags & gpu::abi_u32(KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS)) == 0 ||
                         (flags & gpu::abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA)) != 0;
}

gpu::diagnostic_read device::read_pipeline_diagnostics(const gpu::diagnostic_request& request) {
    const device_activity::lease active(activity_);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", request.owner);
    require_call(request.owner);
    route().require_live();
    const auto autorelease = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const auto resource = gpu::registry().inspect(request.owner, request.pipeline, static_cast<khaoz_gpu_kind>(0));
    const auto* counters = compiler_metadata_ ? &timestamps_ : nullptr;
    try {
        if (resource.kind() == gpu::abi_u32(KHAOZ_GPU_KIND_COMPUTE_PIPELINE)) {
            const auto pipeline =
                gpu::registry().get<compute_pipeline>(request.owner, request.pipeline, KHAOZ_GPU_KIND_COMPUTE_PIPELINE);
            if (request.kind == KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY)
                return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING};
            auto result = read_metadata(adapter(), counters, request, pipeline.get());
            route().require_live();
            return result;
        }
        const auto pipeline =
            gpu::registry().get<graphics_pipeline>(request.owner, request.pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
        if (request.kind == KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY)
            return read_witness(pipeline->witness, request);
        auto result = read_metadata(adapter(), counters, request, nullptr);
        route().require_live();
        return result;
    } catch (const gpu::diagnostic_read_failure& failure) {
        route().require_live();
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, failure.reason};
    }
}

} // namespace khaoz::metal
