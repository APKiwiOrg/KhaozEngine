#pragma once

#include <khaoz/khaoz_shapes.h>

#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>
#include <vector>

namespace khaoz::physics {

enum class CostPhase : std::uint8_t { update, capture, copy, publish, cook };

class CostPhaseScope {
  public:
    explicit CostPhaseScope(CostPhase phase) noexcept;
    ~CostPhaseScope();

    CostPhaseScope(const CostPhaseScope&) = delete;
    CostPhaseScope& operator=(const CostPhaseScope&) = delete;

  private:
    CostPhase phase_;
    uint64_t start_ = 0;
    bool timed_ = false;
};

class CostWorkerScope {
  public:
    CostWorkerScope() noexcept;
    ~CostWorkerScope();

    CostWorkerScope(const CostWorkerScope&) = delete;
    CostWorkerScope& operator=(const CostWorkerScope&) = delete;

  private:
    uint64_t start_ = 0;
    bool timed_ = false;
};

bool begin_cost_observation(bool timed) noexcept;
bool end_cost_observation(uint64_t* values) noexcept;
void register_cost_worker(int index) noexcept;
void install_cost_allocator() noexcept;
void record_arena_request(std::size_t bytes) noexcept;
void record_bridge_allocation(std::size_t bytes) noexcept;

template <typename T> struct CostAllocator {
    using value_type = T;
    using is_always_equal = std::true_type;

    CostAllocator() noexcept = default;
    template <typename U> CostAllocator(const CostAllocator<U>&) noexcept {}

    [[nodiscard]] T* allocate(std::size_t count) {
        T* allocation = std::allocator<T>{}.allocate(count);
        record_bridge_allocation(count * sizeof(T));
        return allocation;
    }
    void deallocate(T* allocation, std::size_t count) noexcept { std::allocator<T>{}.deallocate(allocation, count); }

    template <typename U> bool operator==(const CostAllocator<U>&) const noexcept { return true; }
};

template <typename T> using CostVector = std::vector<T, CostAllocator<T>>;
using CostString = std::basic_string<char, std::char_traits<char>, CostAllocator<char>>;
using CostLeafBounds = CostVector<khaoz_leaf_bounds>;

} // namespace khaoz::physics
