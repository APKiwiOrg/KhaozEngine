#include "gpu_pipeline_executable_profile.hpp"
#include "gpu/abi_u32.hpp"

#include <cstring>
#include <limits>

namespace khaoz::gpu::test {
namespace {

constexpr VkPipelineCreateFlags capture = abi_u32(VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR);

template <size_t N, size_t M> void write_text(char (&target)[N], const char (&value)[M]) {
    static_assert(M <= N);
    std::ranges::copy(value, target);
}

} // namespace

void pipeline_executable_profile::features(VkPhysicalDeviceFeatures2& result) const noexcept {
    if (!enabled_)
        return;
    for (auto* item = static_cast<VkBaseOutStructure*>(result.pNext); item != nullptr; item = item->pNext) {
        if (item->sType != VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PIPELINE_EXECUTABLE_PROPERTIES_FEATURES_KHR)
            continue;
        // The Vulkan pNext tag identifies the feature structure.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        auto* data = reinterpret_cast<VkPhysicalDevicePipelineExecutablePropertiesFeaturesKHR*>(item);
        data->pipelineExecutableInfo = feature_ ? VK_TRUE : VK_FALSE;
    }
}

VkResult pipeline_executable_profile::create_graphics(PFN_vkCreateGraphicsPipelines create, VkDevice device,
                                                      VkPipelineCache cache,
                                                      std::span<const VkGraphicsPipelineCreateInfo> infos,
                                                      const VkAllocationCallbacks* allocator, VkPipeline* result) {
    const auto count = static_cast<uint32_t>(infos.size());
    if (!enabled_ || count == 0 || (infos.front().flags & capture) == 0)
        return create(device, cache, count, infos.data(), allocator, result);
    if (!capture_enabled_ || count != 1)
        return VK_ERROR_FEATURE_NOT_PRESENT;
    auto forwarded = infos.front();
    forwarded.flags &= ~capture;
    const auto status = create(device, cache, count, &forwarded, allocator, result);
    if (status == VK_SUCCESS)
        captured_ = *result;
    return status;
}

VkResult pipeline_executable_profile::properties(VkPipeline pipeline, uint32_t* count,
                                                 VkPipelineExecutablePropertiesKHR* output) {
    if (pipeline != captured_ || captured_ == VK_NULL_HANDLE)
        return VK_ERROR_UNKNOWN;
    if (scenario_ == enumeration_case::empty_properties) {
        *count = 0;
        return VK_SUCCESS;
    }
    if (scenario_ == enumeration_case::retry_loss && retry_ && output == nullptr)
        return VK_ERROR_DEVICE_LOST;
    if (loss_step_ == (output == nullptr ? 1u : 2u))
        return VK_ERROR_DEVICE_LOST;
    if (output == nullptr) {
        *count = 2;
        return VK_SUCCESS;
    }
    if (scenario_ == enumeration_case::excess_fill) {
        *count = 3;
        return VK_SUCCESS;
    }
    if (*count < 2)
        return VK_INCOMPLETE;
    write_text(output[0].name, "vertex executable");
    output[0].stages = abi_u32(VK_SHADER_STAGE_VERTEX_BIT);
    write_text(output[1].name, "fragment executable");
    output[1].stages = abi_u32(VK_SHADER_STAGE_FRAGMENT_BIT);
    *count = 2;
    if (scenario_ == enumeration_case::retry_loss) {
        retry_ = true;
        return VK_INCOMPLETE;
    }
    return VK_SUCCESS;
}

VkResult pipeline_executable_profile::statistics(const VkPipelineExecutableInfoKHR& info, uint32_t* count,
                                                 VkPipelineExecutableStatisticKHR* output) {
    if (info.pipeline != captured_ || captured_ == VK_NULL_HANDLE || info.executableIndex >= 2)
        return VK_ERROR_UNKNOWN;
    if (loss_step_ == 3u + 2u * info.executableIndex + (output == nullptr ? 0u : 1u))
        return VK_ERROR_DEVICE_LOST;
    if (mode_ == statistics_mode::empty) {
        *count = 0;
        return VK_SUCCESS;
    }
    const uint32_t required = scenario_ == enumeration_case::two_statistics && info.executableIndex == 0 ? 2u : 1u;
    const bool second = info.executableIndex == 1;
    if (output == nullptr) {
        if (second && scenario_ == enumeration_case::retry_statistic_loss && retry_)
            return VK_ERROR_DEVICE_LOST;
        *count = required;
        return VK_SUCCESS;
    }
    if (*count < required)
        return VK_INCOMPLETE;
    write_text(output->name, "raw \"counter\"");
    write_text(output->description, "driver\nvalue");
    output->format = VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_UINT64_KHR;
    output->value.u64 = 9007199254740993u;
    if (float_value_) {
        output->format = VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_FLOAT64_KHR;
        output->value.f64 = *float_value_;
    }
    if (mode_ == statistics_mode::malformed) {
        constexpr auto invalid = std::numeric_limits<uint32_t>::max();
        static_assert(sizeof(invalid) == sizeof(output->format));
        std::memcpy(&output->format, &invalid, sizeof(invalid));
    }
    if (required == 2) {
        write_text(output[1].name, "second counter");
        write_text(output[1].description, "second value");
        output[1].format = VK_PIPELINE_EXECUTABLE_STATISTIC_FORMAT_INT64_KHR;
        output[1].value.i64 = -17;
    }
    *count = required;
    if (second && scenario_ == enumeration_case::excess_statistic_fill)
        ++*count;
    if (second && scenario_ == enumeration_case::retry_statistic_loss) {
        retry_ = true;
        return VK_INCOMPLETE;
    }
    return VK_SUCCESS;
}

} // namespace khaoz::gpu::test
