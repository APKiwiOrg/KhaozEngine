#pragma once

#include "gpu/abi_u32.hpp"
#include "khaoz/khaoz_gpu.h"

#include <optional>
#include <vulkan/vulkan.h>

namespace khaoz::vulkan {

struct enumeration_observation {
    std::optional<uint32_t> count;
    std::optional<uint32_t> refused;
    bool complete{};

    void observe(VkResult result, uint32_t reported, bool fits) noexcept {
        complete = false;
        if (result == VK_SUCCESS || result == VK_INCOMPLETE) {
            count = reported;
            complete = result == VK_SUCCESS && fits;
        }
    }
};

struct compiler_read_progress {
    enumeration_observation executables;
    enumeration_observation statistics;
    std::optional<uint32_t> executable;
    uint32_t prefix_statistics{};

    khaoz_gpu_compiler_read_counts counts(bool incomplete) const noexcept {
        using gpu::abi_u32;
        khaoz_gpu_compiler_read_counts result{};
        if (executables.count) {
            result.flags |= abi_u32(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT);
            result.executable_count = *executables.count;
            if (executables.complete) {
                result.flags |= abi_u32(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT_COMPLETE);
                if (*executables.count == 0)
                    result.flags |= abi_u32(KHAOZ_GPU_COMPILER_TOTAL_STATISTICS);
                if (executable && *executable + 1 == *executables.count && statistics.complete && statistics.count) {
                    result.flags |= abi_u32(KHAOZ_GPU_COMPILER_TOTAL_STATISTICS);
                    result.total_statistics = uint64_t{prefix_statistics} + *statistics.count;
                }
            }
        }
        if (incomplete) {
            if (executable) {
                result.flags |= abi_u32(KHAOZ_GPU_COMPILER_REFUSED_EXECUTABLE_INDEX);
                result.refused_executable_index = *executable;
            }
            if (const auto& refused = executable ? statistics.refused : executables.refused) {
                result.flags |= abi_u32(KHAOZ_GPU_COMPILER_REFUSED_COUNT);
                result.refused_count = *refused;
            }
        }
        return result;
    }
};

} // namespace khaoz::vulkan
