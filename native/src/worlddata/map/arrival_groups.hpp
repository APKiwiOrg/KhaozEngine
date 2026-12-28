#pragma once

#include <algorithm>
#include <cstddef>
#include <numeric>
#include <vector>

namespace khaoz::worlddata::map {

/// Finds the first arrival of every equal key by sorting ranks. Its kept storage takes no memory when warm.
class arrival_groups {
  public:
    /// Groups the ranks below count. The comparison orders the keys of two ranks by its sign.
    template <typename Compare> void build(std::size_t count, Compare compare) {
        order_.resize(count);
        first_.resize(count);
        comparisons_ = 0;
        const auto counted = [&](std::size_t a, std::size_t b) {
            ++comparisons_;
            return compare(a, b);
        };
        std::iota(order_.begin(), order_.end(), std::size_t{0});
        std::ranges::sort(order_, [&](std::size_t a, std::size_t b) {
            const auto order = counted(a, b);
            return order == 0 ? a < b : order < 0;
        });
        for (std::size_t i = 0; i < count; ++i) {
            const auto rank = order_[i];
            const bool repeated = i != 0 && counted(order_[i - 1], rank) == 0;
            first_[rank] = repeated ? first_[order_[i - 1]] : rank;
        }
    }

    [[nodiscard]] std::size_t first(std::size_t rank) const noexcept { return first_[rank]; }
    [[nodiscard]] bool fresh(std::size_t rank) const noexcept { return first_[rank] == rank; }
    /// The key comparisons of the last build, by which a test tells an index from a scan.
    [[nodiscard]] std::size_t comparisons() const noexcept { return comparisons_; }

  private:
    std::vector<std::size_t> order_;
    std::vector<std::size_t> first_;
    std::size_t comparisons_ = 0;
};

} // namespace khaoz::worlddata::map
