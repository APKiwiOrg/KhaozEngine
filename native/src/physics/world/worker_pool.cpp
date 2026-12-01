#include "worker_pool.hpp"

#include "world.hpp"

#include "abi/last_error.hpp"
#include "fp_scope.hpp"
#include "solver_allocator.hpp"

#include <Jolt/Core/Factory.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/RegisterTypes.h>

#include <algorithm>
#include <thread>

namespace khaoz::physics {
namespace {

class Registration {
  public:
    Registration() {
        install_solver_allocator();
        JPH::Factory::sInstance = &factory_;
        try {
            JPH::RegisterTypes();
        } catch (...) {
            JPH::Factory::sInstance = nullptr;
            throw;
        }
    }

    ~Registration() {
        JPH::UnregisterTypes();
        JPH::Factory::sInstance = nullptr;
    }

  private:
    JPH::Factory factory_;
};

} // namespace

void initialize_worker_fp(int) noexcept { FpScope::set_solver_mode(); }

std::unique_ptr<JPH::JobSystemThreadPool> make_worker_pool(int worker_count) {
    auto pool = std::make_unique<JPH::JobSystemThreadPool>();
    pool->SetThreadInitFunction(initialize_worker_fp);
    pool->Init(JPH::cMaxPhysicsJobs, JPH::cMaxPhysicsBarriers, worker_count);
    return pool;
}

class WorldRuntime {
  public:
    JPH::JobSystem& jobs(uint32_t mode) {
        if (mode == KHAOZ_WORKER_SINGLE)
            return single_;
        if (!pool_) {
            const auto budget = std::clamp(std::thread::hardware_concurrency(), 1u, 4u);
            pool_ = make_worker_pool(int(budget - 1));
        }
        return *pool_;
    }

    std::mutex step_admission;

  private:
    Registration registration_;
    JPH::JobSystemSingleThreaded single_{JPH::cMaxPhysicsJobs};
    std::unique_ptr<JPH::JobSystemThreadPool> pool_;
};

WorldRuntime& runtime() {
    static WorldRuntime runtime;
    return runtime;
}

StepScratch::StepScratch(uint32_t capacity) : arena_(make_step_arena(capacity)) {}

void* StepScratch::Allocate(JPH::uint size) {
    if (arena_.CanAllocate(size))
        return arena_.Allocate(size);
    exceeded_.store(true, std::memory_order_relaxed);
    return fallback_.Allocate(size);
}

void StepScratch::Free(void* address, JPH::uint size) {
    if (address != nullptr && arena_.OwnsMemory(address))
        arena_.Free(address, size);
    else
        fallback_.Free(address, size);
}

khaoz_status World::update(float dt, uint32_t collision_steps) {
    const std::lock_guard admission(runtime_.step_admission);
    const FpScope fp;
    auto settings = physics_.GetPhysicsSettings();
    // Jolt advances the sleep timer once per update using the last collision step's duration.
    settings.mTimeBeforeSleep = 0.5f / float(collision_steps);
    settings.mPointVelocitySleepThreshold = 0.03f * float(collision_steps);
    physics_.SetPhysicsSettings(settings);
    auto& jobs = runtime_.jobs(worker_mode_);
    const auto error = physics_.Update(dt, int(collision_steps), &scratch_, &jobs);
    if (error == JPH::EPhysicsUpdateError::None && !scratch_.exceeded())
        return KHAOZ_OK;
    abi::set_last_error(scratch_.exceeded() ? "The step exceeded its scratch budget."
                                            : "The step dropped body pairs or contacts.");
    return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
}

} // namespace khaoz::physics
