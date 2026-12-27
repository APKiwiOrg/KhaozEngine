#include "layer.hpp"

#include <atomic>

namespace khaoz::worlddata::tiles {
namespace {
constinit std::atomic<std::size_t> comparisons{0};
} // namespace

std::size_t value_comparisons() noexcept { return comparisons.load(std::memory_order_relaxed); }

void count_value_comparison() noexcept { comparisons.fetch_add(1, std::memory_order_relaxed); }

} // namespace khaoz::worlddata::tiles
