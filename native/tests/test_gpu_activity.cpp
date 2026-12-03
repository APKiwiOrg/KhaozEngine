#include "gpu/abi_u32.hpp"
#include "gpu_activity_probe.hpp"
#include "gpu_upload_scene.hpp"

#include <condition_variable>
#include <memory>
#include <mutex>

namespace {

using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;
using khaoz::vulkan::device_activity_test_access;
using command = gpu_fixture_command;

class scoped_activity_observer {
  public:
    explicit scoped_activity_observer(khaoz_gpu_handle id) : owner_(khaoz::vulkan::device_for(id)) {
        device_activity_test_access::set_observer(*owner_, observe_activity);
    }
    ~scoped_activity_observer() { device_activity_test_access::set_observer(*owner_, nullptr); }
    scoped_activity_observer(const scoped_activity_observer&) = delete;
    scoped_activity_observer& operator=(const scoped_activity_observer&) = delete;

  private:
    std::shared_ptr<khaoz::vulkan::device> owner_;
};

class scoped_probe {
  public:
    explicit scoped_probe(activity_probe& probe) { activity_probe::current = &probe; }
    ~scoped_probe() { activity_probe::current = nullptr; }
    scoped_probe(const scoped_probe&) = delete;
    scoped_probe& operator=(const scoped_probe&) = delete;
};

class parked_release final : public activity_probe {
  public:
    explicit parked_release(activity_point stop) : stop_(stop) {}
    void observe(activity_point point) noexcept override {
        if (point == stop_) {
            std::unique_lock lock(mutex_);
            inside_ = true;
            changed_.notify_all();
            changed_.wait(lock, [&] { return resume_; });
        }
    }
    void await_release() {
        std::unique_lock lock(mutex_);
        changed_.wait(lock, [&] { return inside_; });
    }
    void resume() {
        const std::lock_guard lock(mutex_);
        resume_ = true;
        changed_.notify_all();
    }

  private:
    std::mutex mutex_;
    std::condition_variable changed_;
    activity_point stop_;
    bool inside_{};
    bool resume_{};
};

class bounded_attempt final : public activity_probe {
  public:
    explicit bounded_attempt(parked_release* entry) : entry_(entry) {}
    void observe(activity_point point) noexcept override {
        if (entry_ != nullptr)
            entry_->observe(point);
        if (point == activity_point::contended)
            publish(outcome::contended);
    }
    void complete() { publish(outcome::complete); }
    bool completed_before_resume() {
        std::unique_lock lock(mutex_);
        changed_.wait(lock, [&] { return outcome_ != outcome::pending; });
        return outcome_ == outcome::complete;
    }

  private:
    std::mutex mutex_;
    std::condition_variable changed_;
    enum class outcome : uint8_t { pending, contended, complete };
    outcome outcome_{};
    void publish(outcome value) {
        const std::lock_guard lock(mutex_);
        if (outcome_ == outcome::pending)
            outcome_ = value;
        changed_.notify_all();
    }
    parked_release* entry_;
};

class teardown_probe final : public activity_probe {
  public:
    explicit teardown_probe(const wait_control& control) : control_(control.controller()) {}
    void observe(activity_point point) noexcept override {
        if (point == activity_point::waiting)
            control_(command::teardown_waiting);
    }

  private:
    wait_control::command_handler control_;
};

struct resolved_query {
    headless device;
    khaoz_gpu_handle pool{};
    khaoz_gpu_handle fence = device.fence();

    resolved_query() {
        const khaoz_gpu_timestamp_pool_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 1};
        ok(khaoz_gpu_timestamp_pool_create(device.id, &desc, &pool, nullptr));
        const auto commands = device.recording();
        for (const auto operation : {KHAOZ_GPU_TIMESTAMP_BEGIN, KHAOZ_GPU_TIMESTAMP_WRITE, KHAOZ_GPU_TIMESTAMP_END}) {
            const khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                          abi_u32(operation),
                                                          operation == KHAOZ_GPU_TIMESTAMP_BEGIN ? 1u : 0u};
            ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        }
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(device.id, forever, &complete, nullptr));
        REQUIRE(complete == 1);
    }

    bool poll() const {
        uint64_t ticks{};
        const khaoz_gpu_timestamp_resolve_desc read{sizeof(read), KHAOZ_GPU_DESCRIPTOR_VERSION, fence, &ticks, 1};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        return khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr) == KHAOZ_OK &&
               result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY);
    }
    bool drain() const {
        uint32_t complete{};
        return khaoz_gpu_device_wait(device.id, 0, &complete, nullptr) == KHAOZ_OK && complete == 1;
    }
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("BoundedCallsCompleteInsidePeerRelease") {
        resolved_query scene;
        REQUIRE(scene.poll());
        const scoped_activity_observer observer(scene.device.id);
        bool poll{};
        bool admitted{};
        SUBCASE("poll admission") { poll = true; }
        SUBCASE("drain admission") {}
        SUBCASE("poll release") {
            poll = true;
            admitted = true;
        }
        SUBCASE("drain release") { admitted = true; }

        parked_release before_release{activity_point::entering_release};
        bounded_attempt attempt{admitted ? &before_release : nullptr};
        const auto run = [&] {
            const scoped_probe observe(attempt);
            const bool ready = poll ? scene.poll() : scene.drain();
            attempt.complete();
            return ready;
        };
        std::future<bool> contender;
        if (admitted) {
            contender = std::async(std::launch::async, run);
            before_release.await_release();
        }
        parked_release peer_probe{activity_point::releasing};
        auto peer = std::async(std::launch::async, [&] {
            const scoped_probe observe(peer_probe);
            return scene.drain();
        });
        peer_probe.await_release();
        if (admitted)
            before_release.resume();
        else
            contender = std::async(std::launch::async, run);
        const bool completed = attempt.completed_before_resume();
        peer_probe.resume();
        CHECK(peer.get());
        CHECK(contender.get());
        CHECK(completed);
        scene.device.verify_and_close();
    }

    TEST_CASE("TeardownWaitsForRejectedUploadCleanup") {
        upload_scene scene;
        const scoped_activity_observer observer(scene.device.id);
        scene.device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        auto pending = scene.park_rejection(command::reject_device_oom);
        const auto revoked = khaoz_gpu_resource_destroy(scene.device.id, scene.target, nullptr);
        scene.control.invoke(command::hold_buffer_destroy);
        scene.control.invoke(command::release_submit);
        scene.control.invoke(command::await_cleanup_or_return);
        const auto parked = scene.control.upload_state();
        teardown_probe probe(scene.control);
        auto close = std::async(std::launch::async, [&] {
            scene.control.invoke(command::watch_teardown);
            const scoped_probe observe(probe);
            return khaoz_gpu_device_destroy(scene.device.id, nullptr);
        });
        scene.control.invoke(command::await_wait_or_retirement);
        const auto waited = scene.control.upload_state().teardown_waited;
        scene.control.invoke(command::release_buffer_destroy);
        const auto rejected = pending.get();
        scene.control.invoke(command::permit_retirement);
        ok(close.get());
        scene.device.id = 0;
        ok(revoked);
        CHECK(rejected == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK_FALSE(parked.pool_live);
        CHECK(waited);
        const auto after = scene.control.upload_state();
        CHECK(after.released_by_submitter);
        CHECK(after.released_before_retirement);
        CHECK(after.pool_destroys == 1);
        CHECK(after.staging_destroys == 1);
        CHECK(after.target_destroys == 1);
        CHECK(after.device_destroys == 1);
        CHECK(scene.device.validation_errors.load() == 0);
    }
}
