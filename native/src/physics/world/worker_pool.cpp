#include "world.hpp"

#include "abi/last_error.hpp"
#include "fp_scope.hpp"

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
        JPH::RegisterDefaultAllocator();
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

class WorldRuntime {
  public:
    JPH::JobSystem& jobs(uint32_t mode) {
        if (mode == KHAOZ_WORKER_SINGLE)
            return single_;
        if (!pool_) {
            auto pool = std::make_unique<JPH::JobSystemThreadPool>();
            pool->SetThreadInitFunction([](int) { FpScope::set_solver_mode(); });
            const auto budget = std::clamp(std::thread::hardware_concurrency(), 1u, 4u);
            pool->Init(JPH::cMaxPhysicsJobs, JPH::cMaxPhysicsBarriers, int(budget - 1));
            pool_ = std::move(pool);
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

void* StepScratch::Allocate(JPH::uint size) {
    if (arena_.CanAllocate(size))
        return arena_.Allocate(size);
    // Let the solver unwind normally when this budget is exceeded. The resulting tick cannot publish.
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
    auto& jobs = runtime_.jobs(worker_mode_);
    const auto error = physics_.Update(dt, int(collision_steps), &scratch_, &jobs);
    if (error == JPH::EPhysicsUpdateError::None && !scratch_.exceeded())
        return KHAOZ_OK;
    abi::set_last_error(scratch_.exceeded() ? "The step exceeded its scratch budget."
                                            : "The step dropped body pairs or contacts.");
    return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
}

} // namespace khaoz::physics
