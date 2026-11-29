#include "cost_probe.hpp"
#include "fp_scope.hpp"

#if KHAOZ_COST_PROBES

#include <Jolt/Jolt.h>

#include <Jolt/Core/Memory.h>

#include <array>
#include <atomic>
#include <bit>
#include <chrono>
#include <optional>

#if defined(__APPLE__)
#include <mach/mach.h>
#include <pthread.h>
#elif defined(_WIN32)
#include <windows.h>
#elif defined(__linux__)
#include <pthread.h>
#include <time.h>
#endif

namespace khaoz::physics {
namespace {

using Metrics = std::array<std::atomic<uint64_t>, KHAOZ_COST_COUNT>;

struct Observation {
    Metrics values{};
    bool timed = false;
    bool cloth = false;
};

thread_local Observation storage;
thread_local Observation* caller = nullptr;
thread_local khaoz_cloth_cost_observer cloth_observer = nullptr;
thread_local bool cost_worker = false;
std::atomic<Observation*> workers = nullptr;
JPH::AllocateFunction allocate_original;
JPH::ReallocateFunction reallocate_original;
JPH::AlignedAllocateFunction aligned_original;

#if defined(__APPLE__) || defined(__linux__)
std::array<std::atomic<pthread_t>, 3> worker_handles{};
#elif defined(_WIN32)
std::array<std::atomic<DWORD>, 3> worker_ids{};

std::optional<uint64_t> cpu_for(HANDLE thread) noexcept {
    FILETIME creation{}, exit{}, kernel{}, user{};
    if (!GetThreadTimes(thread, &creation, &exit, &kernel, &user))
        return std::nullopt;
    return (std::bit_cast<uint64_t>(kernel) + std::bit_cast<uint64_t>(user)) * 100;
}
#endif

void add(Observation* observation, khaoz_cost_metric index, uint64_t value) noexcept {
    if (observation)
        observation->values[index].fetch_add(value, std::memory_order_relaxed);
}

Observation* jolt_observation() noexcept { return cost_worker ? workers.load(std::memory_order_acquire) : caller; }

void record_jolt(void* memory, std::size_t size) noexcept {
    if (memory) {
        auto* observation = jolt_observation();
        add(observation, KHAOZ_COST_SOLVER_ALLOCS, 1);
        add(observation, KHAOZ_COST_SOLVER_BYTES, size);
    }
}

void* allocate(std::size_t size) {
    void* memory = allocate_original(size);
    record_jolt(memory, size);
    return memory;
}

void* reallocate(void* prior, std::size_t old_size, std::size_t size) {
    void* memory = reallocate_original(prior, old_size, size);
    record_jolt(memory, size);
    return memory;
}

void* aligned(std::size_t size, std::size_t alignment) {
    void* memory = aligned_original(size, alignment);
    record_jolt(memory, size);
    return memory;
}

uint64_t timestamp() noexcept {
    return uint64_t(
        std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch())
            .count());
}

std::optional<uint64_t> pool_cpu() noexcept {
#if defined(__APPLE__) || defined(__linux__)
    uint64_t total = 0;
    for (auto& slot : worker_handles) {
        const auto handle = slot.load(std::memory_order_acquire);
        if (handle == pthread_t{})
            continue;
#if defined(__APPLE__)
        std::array<integer_t, THREAD_BASIC_INFO_COUNT> words{};
        mach_msg_type_number_t count = THREAD_BASIC_INFO_COUNT;
        const auto port = pthread_mach_thread_np(handle);
        if (thread_info(port, THREAD_BASIC_INFO, words.data(), &count) != KERN_SUCCESS || count != words.size())
            return std::nullopt;
        const auto info = std::bit_cast<thread_basic_info_data_t>(words);
        total += (uint64_t(info.user_time.seconds) + uint64_t(info.system_time.seconds)) * 1'000'000'000 +
                 (uint64_t(info.user_time.microseconds) + uint64_t(info.system_time.microseconds)) * 1000;
#else
        clockid_t clock{};
        timespec value{};
        if (pthread_getcpuclockid(handle, &clock) != 0 || clock_gettime(clock, &value) != 0)
            return std::nullopt;
        total += uint64_t(value.tv_sec) * 1'000'000'000 + uint64_t(value.tv_nsec);
#endif
    }
    return total;
#elif defined(_WIN32)
    uint64_t total = 0;
    for (const auto& slot : worker_ids) {
        const DWORD id = slot.load(std::memory_order_acquire);
        if (id == 0)
            continue;
        HANDLE thread = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, FALSE, id);
        if (!thread)
            return std::nullopt;
        const auto cpu = cpu_for(thread);
        CloseHandle(thread);
        if (!cpu)
            return std::nullopt;
        total += *cpu;
    }
    return total;
#else
    return std::nullopt;
#endif
}

std::pair<khaoz_cost_metric, khaoz_cost_metric> metrics(CostPhase phase) noexcept {
    switch (phase) {
    case CostPhase::update:
        return {KHAOZ_COST_UPDATE_CALLS, KHAOZ_COST_UPDATE_NS};
    case CostPhase::capture:
        return {KHAOZ_COST_CAPTURE_CALLS, KHAOZ_COST_CAPTURE_NS};
    case CostPhase::copy:
        return {KHAOZ_COST_COPY_CALLS, KHAOZ_COST_COPY_NS};
    case CostPhase::publish:
        return {KHAOZ_COST_PUBLISH_CALLS, KHAOZ_COST_PUBLISH_NS};
    case CostPhase::cook:
        return {KHAOZ_COST_COOK_CALLS, KHAOZ_COST_COOK_NS};
    }
    std::terminate();
}

int32_t switch_observer(khaoz_cloth_cost_observer observer, int32_t phase) noexcept {
    const FpScope preserve;
    return observer(phase);
}

std::optional<uint64_t> thread_cpu() noexcept {
#if defined(_WIN32)
    return cpu_for(GetCurrentThread());
#else
    timespec value{};
    if (clock_gettime(CLOCK_THREAD_CPUTIME_ID, &value) != 0)
        return std::nullopt;
    return uint64_t(value.tv_sec) * 1'000'000'000 + uint64_t(value.tv_nsec);
#endif
}
} // namespace

bool vendor_cloth_active() noexcept {
    const auto* observation = jolt_observation();
    return observation && observation->cloth;
}

VendorClothRecord begin_vendor_cloth(VendorClothPhase phase) noexcept {
    VendorClothRecord record{phase};
    if (phase == VendorClothPhase::none)
        return record;
    auto* observation = jolt_observation();
    const bool collision = phase == VendorClothPhase::collision;
    add(observation, collision ? KHAOZ_COST_VENDOR_COLLISION : KHAOZ_COST_VENDOR_SOLVE, 1);
    if (cost_worker) {
        add(observation, collision ? KHAOZ_COST_WORKER_COLLISION : KHAOZ_COST_WORKER_SOLVE, 1);
        if (observation->timed) {
            const auto cpu = thread_cpu();
            record.cpu = cpu.has_value();
            record.start = cpu.value_or(0);
            if (!cpu)
                add(observation, KHAOZ_COST_WORKER_CPU_MISSES, 1);
        }
    } else if (cloth_observer)
        record.previous = switch_observer(cloth_observer, collision ? 1 : 0);
    return record;
}

void end_vendor_cloth(VendorClothRecord record) noexcept {
    if (record.phase == VendorClothPhase::none)
        return;
    if (record.cpu) {
        const auto end = thread_cpu();
        if (end && *end >= record.start)
            add(jolt_observation(),
                record.phase == VendorClothPhase::collision ? KHAOZ_COST_WORKER_COLLISION_CPU_NS
                                                            : KHAOZ_COST_WORKER_SOLVE_CPU_NS,
                *end - record.start);
        else
            add(jolt_observation(), KHAOZ_COST_WORKER_CPU_MISSES, 1);
    } else if (!cost_worker && cloth_observer)
        switch_observer(cloth_observer, record.previous);
}

void set_cloth_cost_observer(khaoz_cloth_cost_observer observer) noexcept { cloth_observer = observer; }

ClothCostPhaseScope::ClothCostPhaseScope(ClothCostPhase phase) noexcept : observer_(cloth_observer) {
    if (observer_) {
        if (phase != ClothCostPhase::unattributed)
            add(caller, phase == ClothCostPhase::material ? KHAOZ_COST_CLOTH_MATERIAL : KHAOZ_COST_CLOTH_CONTACT, 1);
        previous_ = switch_observer(observer_, static_cast<int32_t>(phase));
    }
}

ClothCostPhaseScope::~ClothCostPhaseScope() {
    if (observer_)
        switch_observer(observer_, previous_);
}

bool begin_cost_observation(bool timed) noexcept {
    if (caller)
        return false;
    for (auto& value : storage.values)
        value.store(0, std::memory_order_relaxed);
    storage.timed = timed;
    caller = &storage;
    return true;
}

bool end_cost_observation(uint64_t* values) noexcept {
    if (!caller)
        return false;
    for (std::size_t index = 0; index < storage.values.size(); ++index)
        values[index] = storage.values[index].load(std::memory_order_relaxed);
    caller = nullptr;
    return true;
}

void register_cost_worker([[maybe_unused]] int index) noexcept {
    cost_worker = true;
#if defined(__APPLE__) || defined(__linux__)
    if (index >= 0 && std::size_t(index) < worker_handles.size())
        worker_handles[std::size_t(index)].store(pthread_self(), std::memory_order_release);
#elif defined(_WIN32)
    if (index >= 0 && std::size_t(index) < worker_ids.size())
        worker_ids[std::size_t(index)].store(GetCurrentThreadId(), std::memory_order_release);
#endif
}

void install_cost_allocator() noexcept {
    JPH::RegisterDefaultAllocator();
    allocate_original = JPH::Allocate;
    reallocate_original = JPH::Reallocate;
    aligned_original = JPH::AlignedAllocate;
    JPH::Allocate = allocate;
    JPH::Reallocate = reallocate;
    JPH::AlignedAllocate = aligned;
}

void record_arena_request(std::size_t bytes) noexcept {
    auto* observation = jolt_observation();
    add(observation, KHAOZ_COST_ARENA_REQUESTS, 1);
    add(observation, KHAOZ_COST_ARENA_BYTES, bytes);
}

void record_bridge_allocation(std::size_t bytes) noexcept {
    add(caller, KHAOZ_COST_BRIDGE_ALLOCS, 1);
    add(caller, KHAOZ_COST_BRIDGE_BYTES, bytes);
}

CostPhaseScope::CostPhaseScope(CostPhase phase) noexcept : phase_(phase) {
    if (!caller)
        return;
    const auto [calls, _] = metrics(phase_);
    add(caller, calls, 1);
    timed_ = caller->timed;
    if (timed_)
        start_ = timestamp();
}

CostPhaseScope::~CostPhaseScope() {
    if (timed_)
        add(caller, metrics(phase_).second, timestamp() - start_);
}

CostWorkerScope::CostWorkerScope() noexcept {
    if (!caller)
        return;
    caller->cloth = cloth_observer != nullptr;
    workers.store(caller, std::memory_order_release);
    if (caller->timed)
        if (const auto sample = pool_cpu()) {
            start_ = *sample;
            timed_ = true;
        }
}

CostWorkerScope::~CostWorkerScope() {
    if (!caller)
        return;
    workers.store(nullptr, std::memory_order_release);
    if (timed_)
        if (const auto sample = pool_cpu(); sample && *sample >= start_) {
            add(caller, KHAOZ_COST_WORKER_NS, *sample - start_);
            add(caller, KHAOZ_COST_WORKER_WINDOWS, 1);
        }
}

} // namespace khaoz::physics
#endif
