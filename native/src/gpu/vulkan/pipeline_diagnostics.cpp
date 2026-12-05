#include "compiler_read_progress.hpp"
#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "pipeline_diagnostic_json.hpp"

#include <algorithm>
#include <cmath>
#include <cstring>

namespace khaoz::vulkan {
namespace {

using namespace gpu;

struct enumeration_limit {
    uint32_t attempts;
    uint32_t rows;
};

template <class T, class Query>
std::vector<T> enumerate_bounded(device& owner, enumeration_limit limit, const T& prototype, Query query,
                                 const char* operation, enumeration_observation& observation) {
    const auto require = [&](VkResult result, uint32_t count, bool fits) {
        observation.observe(result, count, fits);
        if (result == VK_ERROR_DEVICE_LOST)
            owner.queue_check(result, {operation, "Compiler diagnostics encountered device loss"});
        if (result != VK_SUCCESS && result != VK_INCOMPLETE)
            throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
        if (!fits) {
            observation.refused = count;
            throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
        }
        if (count > limit.rows) {
            observation.refused = count;
            throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
        }
    };
    for (uint32_t index = 0; index < limit.attempts; ++index) {
        uint32_t count{};
        const auto counted = query(&count, nullptr);
        require(counted, count, true);
        if (count == 0) {
            if (counted == VK_SUCCESS)
                return {};
            continue;
        }
        std::vector<T> result(count, prototype);
        const auto filled = query(&count, result.data());
        require(filled, count, count <= result.size());
        if (filled == VK_SUCCESS) {
            result.resize(count);
            return result;
        }
    }
    throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
}

template <size_t N> std::string_view driver_text(const char (&text)[N], uint32_t maximum) {
    const auto end = std::ranges::find(text, '\0');
    const std::string_view value{text, end};
    if (end == text + N || value.empty() || !diagnostic_utf8(value))
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    if (value.size() > maximum)
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
    return value;
}

std::string stages(VkShaderStageFlags flags) {
    struct stage_name {
        VkShaderStageFlagBits bit;
        std::string_view name;
    };
    constexpr std::array names{stage_name{VK_SHADER_STAGE_VERTEX_BIT, "VertexBit"},
                               stage_name{VK_SHADER_STAGE_TESSELLATION_CONTROL_BIT, "TessellationControlBit"},
                               stage_name{VK_SHADER_STAGE_TESSELLATION_EVALUATION_BIT, "TessellationEvaluationBit"},
                               stage_name{VK_SHADER_STAGE_GEOMETRY_BIT, "GeometryBit"},
                               stage_name{VK_SHADER_STAGE_FRAGMENT_BIT, "FragmentBit"},
                               stage_name{VK_SHADER_STAGE_COMPUTE_BIT, "ComputeBit"}};
    std::string result;
    for (const auto& stage : names) {
        if ((flags & abi_u32(stage.bit)) == 0)
            continue;
        if (!result.empty())
            result.append(", ");
        result.append(stage.name);
    }
    return result.empty() ? "Unknown" : result;
}

struct absent_metric {
    std::string_view unit;
    std::string_view reason;
};

void unavailable_metric(diagnostic_json& json, absent_metric metric) {
    json.append(R"({"Unit":)");
    json.quote(metric.unit);
    json.append(R"(,"Source":"VK_KHR_pipeline_executable_properties","Status":1,"Reason":)");
    json.quote(metric.reason);
    json.append("}");
}

std::optional<uint32_t> statistic_format(const VkPipelineExecutableStatisticKHR& statistic) {
    uint32_t format{};
    static_assert(sizeof(format) == sizeof(statistic.format));
    // A driver-written tag may be outside the C++ enum's representable range.
    std::memcpy(&format, &statistic.format, sizeof(format));
    if (format > abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_FLOAT64_KHR) ||
        (format == abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_FLOAT64_KHR) && !std::isfinite(statistic.value.f64)))
        return std::nullopt;
    return format;
}

void statistic_value(diagnostic_json& json, const VkPipelineExecutableStatisticKHR& statistic, uint32_t format) {
    switch (format) {
    case abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_BOOL32_KHR):
        json.append(statistic.value.b32 == VK_FALSE ? R"({"Type":0,"Boolean":false})" : R"({"Type":0,"Boolean":true})");
        return;
    case abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_INT64_KHR):
        json.append(R"({"Type":1,"Int64":)");
        json.number(statistic.value.i64);
        break;
    case abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_UINT64_KHR):
        json.append(R"({"Type":2,"UInt64":)");
        json.number(statistic.value.u64);
        break;
    case abi_u32(VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_FLOAT64_KHR):
        json.append(R"({"Type":3,"Float64":)");
        json.number(statistic.value.f64);
        break;
    default:
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    }
    json.append("}");
}

bool write_statistic(diagnostic_json& json, const VkPipelineExecutableStatisticKHR& statistic,
                     const diagnostic_request& request) {
    json.append(R"({"Name":)");
    json.quote(driver_text(statistic.name, request.max_text_utf8_bytes));
    json.append(R"(,"Description":)");
    json.quote(driver_text(statistic.description, request.max_text_utf8_bytes));
    const auto format = statistic_format(statistic);
    if (!format && !request.include_partial)
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    json.append(
        R"(,"Metric":{"Unit":"vendor-defined","Source":"vkGetPipelineExecutableStatisticsKHR","Provenance":1,"Value":)");
    if (format) {
        statistic_value(json, statistic, *format);
        json.append(R"(,"Status":0}})");
    } else {
        json.append(R"(null,"Status":2,"Reason":"Invalid vendor statistic format or value."}})");
    }
    return format.has_value();
}

void write_executable_header(diagnostic_json& json, const VkPipelineExecutablePropertiesKHR& properties,
                             const diagnostic_request& request) {
    json.append(R"({"Name":)");
    json.quote(driver_text(properties.name, request.max_text_utf8_bytes));
    json.append(R"(,"Stage":)");
    json.quote(stages(properties.stages));
    json.append(R"(,"EntryPoint":"main","PhysicalRegisters":)");
    unavailable_metric(json, {"registers", "No documented physical-register mapping is supplied."});
    json.append(R"(,"SpillBytes":)");
    unavailable_metric(json, {"bytes", "No documented spill-byte mapping is supplied."});
    json.append(R"(,"AchievedOccupancy":)");
    unavailable_metric(json, {"ratio", "Compiler statistics do not measure achieved runtime occupancy."});
    json.append(R"(,"ExecutionWidth":)");
    unavailable_metric(json, {"threads", "Executable subgroup size is not an execution-width limit."});
    json.append(R"(,"MaximumThreadsPerGroup":)");
    unavailable_metric(json, {"threads", "Executable statistics do not supply a threadgroup-size limit."});
    json.append(R"(,"Statistics":[)");
}

diagnostic_read compiler_report(device& owner, const graphics_pipeline& pipeline, const diagnostic_request& request) {
    if (!owner.pipeline_statistics_requested())
        return {KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED, KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED};
    if (!owner.physical.pipeline_statistics)
        return {KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED, KHAOZ_GPU_DIAGNOSTIC_DEVICE_UNSUPPORTED};
    if (pipeline.capture_flags == 0 || pipeline.witness.json.empty())
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING};
    if (owner.api.vkGetPipelineExecutablePropertiesKHR == nullptr ||
        owner.api.vkGetPipelineExecutableStatisticsKHR == nullptr)
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
    if (request.byte_capacity == 0 || pipeline.witness.json.size() > request.byte_capacity)
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};

    diagnostic_json json{request.byte_capacity};
    constexpr std::string_view trailer = R"(],"Status":0})";
    const size_t report_suffix = request.include_partial ? trailer.size() : 0u;
    json.reserve_suffix(report_suffix);
    json.append(R"({"Identity":)");
    json.append(pipeline.witness.json);
    json.append(R"(,"Executables":[)");
    compiler_read_progress progress;
    std::optional<khaoz_gpu_diagnostic_reason> failure;
    std::exception_ptr driver_failure;
    uint32_t retained{};
    bool executable_open{};
    try {
        const auto properties = enumerate_bounded(
            owner, {request.max_enumeration_attempts, request.max_executables},
            info<VkPipelineExecutablePropertiesKHR>(VK_STRUCTURE_TYPE_PIPELINE_EXECUTABLE_PROPERTIES_KHR),
            [&](auto* count, VkPipelineExecutablePropertiesKHR* target) {
                auto params = info<VkPipelineInfoKHR>(VK_STRUCTURE_TYPE_PIPELINE_INFO_KHR);
                params.pipeline = pipeline.handle;
                return owner.api.vkGetPipelineExecutablePropertiesKHR(owner.handle, &params, count, target);
            },
            "vkGetPipelineExecutablePropertiesKHR", progress.executables);
        for (uint32_t index = 0; index < properties.size(); ++index) {
            progress.executable = index;
            progress.prefix_statistics = retained;
            progress.statistics = {};
            json.reserve_suffix(report_suffix + 2);
            const auto header_checkpoint = json.size();
            try {
                if (index != 0)
                    json.append(",");
                write_executable_header(json, properties[index], request);
            } catch (const diagnostic_read_failure&) {
                json.rewind(header_checkpoint);
                throw;
            }
            executable_open = true;
            const auto statistics = enumerate_bounded(
                owner,
                {request.max_enumeration_attempts,
                 std::min(request.max_statistics_per_executable, request.max_total_statistics - retained)},
                info<VkPipelineExecutableStatisticKHR>(VK_STRUCTURE_TYPE_PIPELINE_EXECUTABLE_STATISTIC_KHR),
                [&](auto* count, VkPipelineExecutableStatisticKHR* target) {
                    auto params = info<VkPipelineExecutableInfoKHR>(VK_STRUCTURE_TYPE_PIPELINE_EXECUTABLE_INFO_KHR);
                    params.pipeline = pipeline.handle;
                    params.executableIndex = index;
                    return owner.api.vkGetPipelineExecutableStatisticsKHR(owner.handle, &params, count, target);
                },
                "vkGetPipelineExecutableStatisticsKHR", progress.statistics);
            for (size_t statistic = 0; statistic < statistics.size(); ++statistic) {
                const auto checkpoint = json.size();
                bool valid{};
                try {
                    if (statistic != 0)
                        json.append(",");
                    valid = write_statistic(json, statistics[statistic], request);
                } catch (const diagnostic_read_failure&) {
                    json.rewind(checkpoint);
                    throw;
                }
                ++retained;
                if (!valid)
                    throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
            }
            json.reserve_suffix(report_suffix);
            json.append("]}");
            executable_open = false;
        }
    } catch (const diagnostic_read_failure& error) {
        if (!request.include_partial)
            return {KHAOZ_GPU_DIAGNOSTIC_INVALID, error.reason};
        failure = error.reason;
    } catch (const gpu::refusal_error& error) {
        if (!request.include_partial || error.details.reason != abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST))
            throw;
        failure = KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED;
        driver_failure = std::current_exception();
    }

    json.reserve_suffix(0);
    if (executable_open)
        json.append("]}");
    json.append(R"(],"Status":)");
    constexpr std::string_view empty_reason = R"(,"Reason":"The driver returned no executable statistics.")";
    if (!failure && retained == 0 && empty_reason.size() + 2 > json.available()) {
        if (!request.include_partial)
            return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
        failure = KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED;
    }
    if (failure) {
        json.number(abi_u32(KHAOZ_GPU_DIAGNOSTIC_INVALID));
        const std::string_view reason = *failure == KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED ? R"(,"Reason":"LimitExceeded")"
                                                                                        : R"(,"Reason":"QueryFailed")";
        if (reason.size() + 1 <= json.available())
            json.append(reason);
    } else if (retained == 0) {
        json.number(abi_u32(KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED));
        json.append(empty_reason);
    } else {
        json.number(abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
    }
    json.append("}");
    auto bytes = json.take();
    const auto size = static_cast<uint32_t>(bytes.size());
    return {KHAOZ_GPU_DIAGNOSTIC_AVAILABLE,
            failure.value_or(KHAOZ_GPU_DIAGNOSTIC_NONE),
            std::move(bytes),
            size,
            progress.counts(failure.has_value()),
            std::move(driver_failure)};
}

} // namespace

void device::freeze_pipeline_diagnostics(uint32_t flags) {
    if ((flags & gpu::abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS)) != 0)
        backend_device::freeze_pipeline_diagnostics(flags);
    compiler_metadata_ = (flags & gpu::abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA)) != 0;
}

VkPipelineCreateFlags device::pipeline_capture_flags() const noexcept {
    return compiler_metadata_ && physical.pipeline_statistics
               ? gpu::abi_u32(VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR)
               : 0u;
}

gpu::diagnostic_read device::read_pipeline_diagnostics(const gpu::diagnostic_request& request) {
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_live();
    const auto resource = gpu::registry().inspect(request.owner, request.pipeline, static_cast<khaoz_gpu_kind>(0));
    if (resource.kind() != gpu::abi_u32(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE)) {
        lock.unlock();
        return backend_device::read_pipeline_diagnostics(request);
    }
    const active_operation active{*this, lock};
    const auto pipeline =
        gpu::registry().get<graphics_pipeline>(request.owner, request.pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE);
    lock.unlock();
    const auto& witness = pipeline->witness;
    if (witness.compiler_flags_bytes > request.max_compiler_flags_utf8_bytes)
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
    if (request.kind == KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY) {
        if (witness.json.empty())
            return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_CAPTURE_MISSING};
        const auto size = static_cast<uint32_t>(witness.json.size());
        if (size > request.byte_capacity)
            return {KHAOZ_GPU_DIAGNOSTIC_INVALID, KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED, {}, size};
        return {KHAOZ_GPU_DIAGNOSTIC_AVAILABLE,
                KHAOZ_GPU_DIAGNOSTIC_NONE,
                {witness.json.begin(), witness.json.end()},
                size};
    }
    try {
        return compiler_report(*this, *pipeline, request);
    } catch (const diagnostic_read_failure& error) {
        return {KHAOZ_GPU_DIAGNOSTIC_INVALID, error.reason};
    }
}

} // namespace khaoz::vulkan

khaoz_status khaoz::vulkan::legacy::device_describe_diagnostics(khaoz_gpu_handle owner,
                                                                khaoz_gpu_device_diagnostic_info* result,
                                                                khaoz_gpu_refusal* refusal) {
    return khaoz::vulkan::with_owner(owner, refusal, [&] {
        using namespace khaoz;
        static_cast<void>(gpu::descriptor(result));
        const auto device = vulkan::device_for(owner);
        std::lock_guard lock(device->mutex);
        device->require_live();
        khaoz_gpu_device_diagnostic_info info{sizeof(info),
                                              KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              device->physical.properties.driverVersion,
                                              device->pipeline_capture_flags(),
                                              {}};
        std::ranges::copy(device->physical.persistent_id, info.adapter_id);
        *result = info;
    });
}
