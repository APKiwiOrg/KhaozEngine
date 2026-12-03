#pragma once

#include "gpu_fixture_control.hpp"

#include <thread>
#include <vulkan/vulkan.h>

namespace khaoz::gpu::test {

class upload_lifetime {
  public:
    void arm(VkResult rejection) {
        *this = {};
        result = rejection;
        armed_ = true;
    }

    void allocated(VkCommandPool pool) {
        if (armed_) {
            pool_ = pool;
            state.pool_live = true;
            submitter_ = std::this_thread::get_id();
        }
    }

    struct transfer {
        VkBuffer staging;
        VkBuffer target;
    };

    void copied(transfer buffers) {
        if (armed_) {
            armed_ = false;
            staging_ = buffers.staging;
            target_ = buffers.target;
            state.staging_live = state.target_live = true;
        }
    }

    void finish_update() noexcept { submitter_ = {}; }

    void destroy_pool(VkCommandPool pool) {
        if (pool == pool_) {
            ++state.pool_destroys;
            state.pool_live = false;
            state.released_by_submitter = submitter_ == std::this_thread::get_id();
        }
    }

    void destroy_buffer(VkBuffer buffer) {
        if (buffer == staging_) {
            ++state.staging_destroys;
            state.staging_live = false;
        }
        if (buffer == target_) {
            ++state.target_destroys;
            state.target_live = false;
        }
    }

    VkResult result{VK_SUCCESS};
    gpu_fixture_upload_state state{};

  private:
    bool armed_{};
    VkCommandPool pool_{};
    VkBuffer staging_{};
    VkBuffer target_{};
    std::thread::id submitter_;
};

} // namespace khaoz::gpu::test
