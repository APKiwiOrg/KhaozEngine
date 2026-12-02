#include "gpu/vulkan/texture_mipmap_admission.hpp"
#include "gpu_test_device.hpp"

#include <atomic>
#include <future>
#include <latch>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

struct held_driver {
    explicit held_driver(device& owner)
        : original_resolve(owner.api.vkCmdResolveImage), original_idle(owner.api.vkDeviceWaitIdle) {
        current = this;
        owner.api.vkCmdResolveImage = resolve;
        owner.api.vkDeviceWaitIdle = wait_idle;
    }

    static VKAPI_ATTR void VKAPI_CALL resolve(VkCommandBuffer commands, VkImage source, VkImageLayout read,
                                              VkImage target, VkImageLayout write, uint32_t count,
                                              const VkImageResolve* regions) {
        current->resolve_reached = true;
        current->resolve_ready.count_down();
        current->resume_resolve.wait();
        current->original_resolve(commands, source, read, target, write, count, regions);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL wait_idle(VkDevice owner) {
        current->idle_reached = true;
        current->idle_ready.count_down();
        return current->original_idle(owner);
    }

    const PFN_vkCmdResolveImage original_resolve;
    const PFN_vkDeviceWaitIdle original_idle;
    std::atomic_bool resolve_reached{};
    std::atomic_bool idle_reached{};
    std::latch resolve_ready{1};
    std::latch resume_resolve{1};
    std::latch idle_ready{1};
    static inline held_driver* current{};
};

struct mip_waiter {
    std::atomic_bool reached{};
    std::latch ready{1};
    std::latch resume{1};
    bool gate_was_held{};
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("TeardownReleasesMipTextureWhileResolveGateWaiterIsParked") {
        auto settings = headless_request();
        settings.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless gpu(settings);
        const auto backend = device_for(gpu.id);
        khaoz_gpu_device_info_v3 caps{};
        caps.size = sizeof(caps);
        caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(gpu.id, &caps, nullptr));
        const auto multisampling = caps.sample_count_mask & ~1u;
        REQUIRE(multisampling != 0);
        const auto samples = multisampling & (0u - multisampling);

        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    2,
                                    2,
                                    1,
                                    1,
                                    KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                    KHAOZ_GPU_TEXTURE_RENDER_TARGET,
                                    samples,
                                    0};
        const auto source = gpu.texture(desc);
        desc.sample_count = 1;
        const auto target = gpu.texture(desc);
        desc.mip_levels = 2;
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED) | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
        const auto mip = gpu.texture(desc);

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(gpu.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        const auto commands = gpu.recording();
        const std::weak_ptr<texture> watched = registry().get<texture>(gpu.id, mip, KHAOZ_GPU_KIND_TEXTURE);
        held_driver driver(*backend);
        mip_waiter waiter;

        auto resolving = std::async(std::launch::async, [&] {
            const khaoz_gpu_texture_resolve_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, source, target,
                                                         1};
            const auto result = khaoz_gpu_commands_resolve_texture(gpu.id, commands, &request, nullptr);
            if (!driver.resolve_reached)
                driver.resolve_ready.count_down();
            return result;
        });
        driver.resolve_ready.wait();
        if (!driver.resolve_reached) {
            backend->api.vkCmdResolveImage = driver.original_resolve;
            backend->api.vkDeviceWaitIdle = driver.original_idle;
            FAIL("Resolve returned before recording the driver command, status " << resolving.get());
        }

        auto generating = std::async(std::launch::async, [&] {
            const auto result = with_device(gpu.id, nullptr, [&](device& owner, auto& lock) {
                record_mipmaps(owner, lock, {gpu.id, commands, mip}, [&] {
                    {
                        const auto gate = commands_for(gpu.id, commands)->gate;
                        const std::unique_lock attempt(*gate, std::try_to_lock);
                        waiter.gate_was_held = !attempt;
                    }
                    lock.unlock();
                    waiter.reached = true;
                    waiter.ready.count_down();
                    waiter.resume.wait();
                    lock.lock();
                    owner.require_live();
                    return command_list_lock(owner, lock, {gpu.id, commands});
                });
            });
            if (!waiter.reached)
                waiter.ready.count_down();
            return result;
        });
        waiter.ready.wait();

        auto detaching = std::async(std::launch::async, [&] {
            const auto result = call(nullptr, [&] {
                std::unique_lock lock(backend->mutex);
                backend->close(lock);
                auto children = registry().detach_device(gpu.id);
                lock.unlock();
                children.clear();
            });
            if (!driver.idle_reached)
                driver.idle_ready.count_down();
            return result;
        });
        driver.idle_ready.wait();
        driver.resume_resolve.count_down();
        const auto resolve_status = resolving.get();
        const auto detach_status = detaching.get();
        const bool released_before_waiter = watched.expired();
        waiter.resume.count_down();
        const auto mip_status = generating.get();

        backend->api.vkCmdResolveImage = driver.original_resolve;
        backend->api.vkDeviceWaitIdle = driver.original_idle;
        if (detach_status == KHAOZ_OK) {
            backend->release();
            gpu.id = 0;
        }
        CHECK(resolve_status == KHAOZ_OK);
        CHECK(detach_status == KHAOZ_OK);
        CHECK(waiter.reached);
        CHECK(waiter.gate_was_held);
        CHECK(released_before_waiter);
        CHECK(mip_status == KHAOZ_ERROR_FAULTED);
        CHECK(gpu.validation_errors.load() == 0);
    }
}
