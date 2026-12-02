#include "gpu/vulkan/texture_mipmap_admission.hpp"
#include "gpu_test_device.hpp"

#include <atomic>
#include <future>
#include <latch>

namespace khaoz::vulkan {

struct device_activity_fixture {
    static bool has_active_work(device& owner) {
        std::lock_guard lock(owner.activity_mutex_);
        return owner.active_operations_ != 0;
    }
};

} // namespace khaoz::vulkan

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

class worker_release {
  public:
    void wait() { ready_.wait(); }

    void open() {
        if (!opened_.exchange(true))
            ready_.count_down();
    }

  private:
    std::latch ready_{1};
    std::atomic_bool opened_{};
};

struct held_driver {
    explicit held_driver(device& owner)
        : owner_(owner), original_resolve(owner.api.vkCmdResolveImage), original_idle(owner.api.vkDeviceWaitIdle) {
        current = this;
        owner.api.vkCmdResolveImage = resolve;
        owner.api.vkDeviceWaitIdle = wait_idle;
    }

    ~held_driver() {
        owner_.api.vkCmdResolveImage = original_resolve;
        owner_.api.vkDeviceWaitIdle = original_idle;
        current = nullptr;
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
        current->resume_idle.wait();
        return current->original_idle(owner);
    }

    device& owner_;
    const PFN_vkCmdResolveImage original_resolve;
    const PFN_vkDeviceWaitIdle original_idle;
    std::atomic_bool resolve_reached{};
    std::atomic_bool idle_reached{};
    std::latch resolve_ready{1};
    worker_release resume_resolve;
    worker_release resume_idle;
    std::latch idle_ready{1};
    static inline held_driver* current{};
};

struct mip_waiter {
    std::atomic_bool reached{};
    std::latch ready{1};
    worker_release resume;
    bool gate_was_held{};
};

struct release_workers {
    held_driver& driver;
    mip_waiter& mip;

    ~release_workers() {
        driver.resume_resolve.open();
        driver.resume_idle.open();
        mip.resume.open();
    }
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("TeardownReleasesMipTextureWhileResolveGateWaiterIsParked") {
        bool use_lease = false;
        SUBCASE("Waiter holds no device lease") {}
        SUBCASE("Waiter holds a device lease") { use_lease = true; }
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
        bool released_at_teardown = false;

        std::future<khaoz_status> resolving;
        std::future<khaoz_status> generating;
        std::future<khaoz_status> detaching;
        const release_workers release_on_failure{driver, waiter};

        resolving = std::async(std::launch::async, [&] {
            const khaoz_gpu_texture_resolve_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, source, target,
                                                         1};
            const auto result = khaoz_gpu_commands_resolve_texture(gpu.id, commands, &request, nullptr);
            if (!driver.resolve_reached)
                driver.resolve_ready.count_down();
            return result;
        });
        driver.resolve_ready.wait();
        if (!driver.resolve_reached)
            FAIL("Resolve returned before recording the driver command, status " << resolving.get());

        generating = std::async(std::launch::async, [&] {
            const auto result = with_device(gpu.id, nullptr, [&](device& owner, auto& lock) {
                record_mipmaps(owner, lock, {gpu.id, commands, mip}, [&] {
                    {
                        const auto gate = commands_for(gpu.id, commands)->gate;
                        const std::unique_lock attempt(*gate, std::try_to_lock);
                        waiter.gate_was_held = !attempt;
                    }
                    const auto park = [&] {
                        waiter.reached = true;
                        waiter.ready.count_down();
                        waiter.resume.wait();
                    };
                    if (use_lease) {
                        owner.while_unlocked(lock, park);
                    } else {
                        lock.unlock();
                        park();
                        lock.lock();
                    }
                    owner.require_live();
                    return command_list_lock(owner, lock, {gpu.id, commands});
                });
            });
            if (!waiter.reached)
                waiter.ready.count_down();
            return result;
        });
        waiter.ready.wait();

        REQUIRE(waiter.reached);
        detaching = std::async(std::launch::async, [&] {
            const auto result = call(nullptr, [&] {
                std::unique_lock lock(backend->mutex);
                backend->close(lock);
                auto children = registry().detach_device(gpu.id);
                lock.unlock();
                children.clear();
                released_at_teardown = watched.expired();
            });
            if (!driver.idle_reached)
                driver.idle_ready.count_down();
            return result;
        });
        driver.idle_ready.wait();
        driver.resume_resolve.open();
        const auto resolve_status = resolving.get();
        if (device_activity_fixture::has_active_work(*backend))
            waiter.resume.open();
        driver.resume_idle.open();
        const auto detach_status = detaching.get();
        waiter.resume.open();
        const auto mip_status = generating.get();
        if (detach_status == KHAOZ_OK) {
            backend->release();
            gpu.id = 0;
        }
        CHECK(resolve_status == KHAOZ_OK);
        CHECK(detach_status == KHAOZ_OK);
        CHECK(waiter.reached);
        CHECK(waiter.gate_was_held);
        CHECK(released_at_teardown);
        CHECK(mip_status == KHAOZ_ERROR_FAULTED);
        CHECK(gpu.validation_errors.load() == 0);
    }
}
