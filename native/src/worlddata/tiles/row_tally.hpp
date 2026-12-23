#pragma once

#include <cstdint>
#include <limits>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Where a pass sends the elements of one result array. It either keeps them all or only counts them.
template <class Row> class row_tally {
  public:
    explicit row_tally(std::vector<Row>& kept) noexcept : kept_(&kept) {}
    explicit row_tally(std::uint64_t& count) noexcept : count_(&count) {}

    void add(const Row& row) {
        if (kept_)
            kept_->push_back(row);
        else
            ++*count_;
    }

    [[nodiscard]] std::uint64_t size() const noexcept { return kept_ ? kept_->size() : *count_; }

    /// Whether a count no longer fits in 32 bits, which ends its pass. Kept rows never end one.
    [[nodiscard]] bool overflowed() const noexcept {
        return count_ && *count_ > std::numeric_limits<std::uint32_t>::max();
    }

  private:
    std::vector<Row>* kept_ = nullptr;
    std::uint64_t* count_ = nullptr;
};

} // namespace khaoz::worlddata::tiles
