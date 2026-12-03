#include "gpu/vulkan/staging_texture_write.hpp"
#include "gpu/vulkan/texture.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <future>
#include <latch>

namespace khaoz::vulkan {

class texture_map_test_access {
    using event = texture_map_lock::event;

  public:
    static void observe(device& owner) { owner.texture_map_lock_.event_.store(event::observing); }
    static void returned(device& owner) { owner.texture_map_lock_.signal(event::returned); }
    static bool returned_without_acquiring(device& owner) {
        auto& lock = owner.texture_map_lock_;
        std::unique_lock observation(lock.observation_);
        lock.observed_.wait(observation, [&] { return lock.event_.load() != event::observing; });
        return lock.event_.load() == event::returned;
    }
};

} // namespace khaoz::vulkan

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

struct cleanup_pause {
    std::latch reached{1};
    std::latch resume{1};
    bool parked{};
};

struct resume_cleanup {
    cleanup_pause& pause;
    ~resume_cleanup() { pause.resume.count_down(); }
};

VKAPI_ATTR VkResult VKAPI_CALL fail_counter(VkDevice, VkSemaphore, uint64_t*) { return VK_ERROR_OUT_OF_HOST_MEMORY; }

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("StagingUpdateRetainsItsReservationUntilCleanup") {
        bool fail_write = false;
        SUBCASE("Successful write") {}
        SUBCASE("Driver failure") { fail_write = true; }
        auto desc = headless_request();
        desc.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless gpu(desc);
        const khaoz_gpu_texture_desc staging_desc{sizeof(staging_desc),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  2,
                                                  2,
                                                  1,
                                                  1,
                                                  KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT,
                                                  KHAOZ_GPU_TEXTURE_STAGING,
                                                  1,
                                                  0};
        const auto id = gpu.texture(staging_desc);
        const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 2, 2};
        const std::array initial{0.125f, 0.25f, 0.5f, 0.75f};
        const std::array next{0.25f, 0.5f, 0.75f, 1.f};
        if (fail_write) {
            const auto commands = gpu.recording();
            ok(khaoz_gpu_commands_end(gpu.id, commands, nullptr));
            ok(khaoz_gpu_submit(gpu.id, commands, nullptr, 0, nullptr));
        }
        cleanup_pause pause;
        auto first = std::async(std::launch::async, [&] {
            auto status = with_device(gpu.id, nullptr, [&](device& owner, auto& lock) {
                const auto target = registry().get<texture>(gpu.id, id, KHAOZ_GPU_KIND_TEXTURE);
                const auto layout = target->layout({});
                constexpr auto row_bytes = static_cast<uint32_t>(2 * sizeof(float));
                const auto counter = owner.api.vkGetSemaphoreCounterValue;
                if (fail_write)
                    owner.api.vkGetSemaphoreCounterValue = fail_counter;
                write_staging_texture(owner, lock, target->staging,
                                      {gpu.id, id, initial.data(), layout.offset, layout.row_pitch, row_bytes, 2},
                                      [&]() noexcept {
                                          owner.api.vkGetSemaphoreCounterValue = counter;
                                          pause.parked = true;
                                          pause.reached.count_down();
                                          pause.resume.wait();
                                      });
            });
            if (!pause.parked)
                pause.reached.count_down();
            return status;
        });
        {
            const resume_cleanup release{pause};
            pause.reached.wait();
            REQUIRE(pause.parked);
            khaoz_gpu_refusal refusal{};
            const auto competing = khaoz_gpu_texture_update(gpu.id, id, &region, next.data(), sizeof(next), &refusal);
            CHECK(competing == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
            CHECK(refusal.existing_map_mode == KHAOZ_GPU_MAP_WRITE);

            khaoz_gpu_texture_mapping mapping{};
            const auto owner = device_for(gpu.id);
            std::future<khaoz_status> map;
            bool returned_without_waiting = false;
            {
                const std::unique_lock held(owner->mutex);
                texture_map_test_access::observe(*owner);
                map = std::async(std::launch::async, [&] {
                    const auto result =
                        khaoz_gpu_texture_try_map(gpu.id, id, 0, KHAOZ_GPU_MAP_READ, &mapping, &refusal);
                    texture_map_test_access::returned(*owner);
                    return result;
                });
                returned_without_waiting = texture_map_test_access::returned_without_acquiring(*owner);
            }
            const auto mapped = map.get();
            CHECK(returned_without_waiting);
            CHECK(mapped == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_ALREADY_MAPPED);
            CHECK(refusal.existing_map_mode == KHAOZ_GPU_MAP_WRITE);
            CHECK(refusal.requested_map_mode == KHAOZ_GPU_MAP_READ);
            if (mapped == KHAOZ_OK && mapping.data != nullptr)
                ok(khaoz_gpu_texture_unmap(gpu.id, id, nullptr));
        }
        CHECK(first.get() == (fail_write ? KHAOZ_ERROR_OUT_OF_MEMORY : KHAOZ_OK));
        ok(khaoz_gpu_texture_update(gpu.id, id, &region, next.data(), sizeof(next), nullptr));
        khaoz_gpu_texture_mapping mapping{};
        ok(khaoz_gpu_texture_try_map(gpu.id, id, 0, KHAOZ_GPU_MAP_READ, &mapping, nullptr));
        REQUIRE(mapping.data != nullptr);
        ok(khaoz_gpu_texture_unmap(gpu.id, id, nullptr));
        gpu.verify_and_close();
    }
}
