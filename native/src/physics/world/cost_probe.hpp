#pragma once

#include <khaoz/khaoz_shapes.h>

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <string>
#include <vector>

namespace khaoz::physics {

enum class CostPhase : std::uint8_t { update, capture, copy, publish, cook };
enum class ClothCostPhase : std::uint8_t { material = 0, contact = 1, unattributed = 5 };

#if KHAOZ_COST_PROBES
enum class VendorClothPhase : uint8_t { none, collision, solve };
struct VendorClothRecord {
    VendorClothPhase phase{};
    int32_t previous = -1;
    uint64_t start = 0;
    bool cpu = false;
};
bool vendor_cloth_active() noexcept;
VendorClothRecord begin_vendor_cloth(VendorClothPhase phase) noexcept;
void end_vendor_cloth(VendorClothRecord record) noexcept;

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

class ClothCostPhaseScope {
  public:
    explicit ClothCostPhaseScope(ClothCostPhase phase) noexcept;
    ~ClothCostPhaseScope();

    ClothCostPhaseScope(const ClothCostPhaseScope&) = delete;
    ClothCostPhaseScope& operator=(const ClothCostPhaseScope&) = delete;

  private:
    khaoz_cloth_cost_observer observer_;
    int32_t previous_ = -1;
};

void set_cloth_cost_observer(khaoz_cloth_cost_observer observer) noexcept;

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

#else
class CostPhaseScope {
  public:
    explicit constexpr CostPhaseScope(CostPhase) noexcept {}
    constexpr ~CostPhaseScope() {}
};

class CostWorkerScope {
  public:
    constexpr CostWorkerScope() noexcept {}
    constexpr ~CostWorkerScope() {}
};

class ClothCostPhaseScope {
  public:
    explicit constexpr ClothCostPhaseScope(ClothCostPhase) noexcept {}
    constexpr ~ClothCostPhaseScope() {}
};

inline void set_cloth_cost_observer(khaoz_cloth_cost_observer) noexcept {}
inline bool begin_cost_observation(bool) noexcept { return false; }
inline bool end_cost_observation(uint64_t*) noexcept { return false; }
inline void register_cost_worker(int) noexcept {}
inline void record_arena_request(std::size_t) noexcept {}
inline void record_bridge_allocation(std::size_t) noexcept {}

template <typename T> using CostAllocator = std::allocator<T>;
#endif

template <typename T> using CostVector = std::vector<T, CostAllocator<T>>;
template <typename K, typename V, typename Compare = std::less<K>>
using CostMap = std::map<K, V, Compare, CostAllocator<std::pair<const K, V>>>;
using CostString = std::basic_string<char, std::char_traits<char>, CostAllocator<char>>;
using CostLeafBounds = CostVector<khaoz_leaf_bounds>;

} // namespace khaoz::physics
