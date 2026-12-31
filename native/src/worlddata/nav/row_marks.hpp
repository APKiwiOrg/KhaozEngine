#pragma once

#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::nav {

/// Marks some rows of a list and numbers the marked ones. It holds nothing while no row is marked.
class row_marks {
  public:
    row_marks() = default;
    explicit row_marks(std::span<const uint8_t> marked) {
        bool any = false;
        for (const auto mark : marked)
            any |= mark != 0;
        if (!any)
            return;
        const auto words = (marked.size() + 63) / 64;
        bits_.resize(words);
        before_.resize(words);
        for (std::size_t row = 0; row < marked.size(); ++row)
            bits_[row / 64] |= uint64_t{marked[row] != 0} << (row % 64);
        uint32_t count = 0;
        for (std::size_t word = 0; word < words; ++word) {
            before_[word] = count;
            count += static_cast<uint32_t>(std::popcount(bits_[word]));
        }
    }

    [[nodiscard]] bool any() const noexcept { return !bits_.empty(); }
    [[nodiscard]] bool at(std::size_t row) const noexcept {
        return !bits_.empty() && (bits_[row / 64] >> (row % 64) & 1u) != 0;
    }
    /// How many marked rows come before this one.
    [[nodiscard]] uint32_t number(std::size_t row) const noexcept {
        const auto lower = bits_[row / 64] & ((uint64_t{1} << (row % 64)) - 1);
        return before_[row / 64] + static_cast<uint32_t>(std::popcount(lower));
    }
    [[nodiscard]] std::size_t storage_bytes() const noexcept {
        return bits_.capacity() * sizeof(uint64_t) + before_.capacity() * sizeof(uint32_t);
    }

  private:
    std::vector<uint64_t> bits_;
    std::vector<uint32_t> before_;
};

} // namespace khaoz::worlddata::nav
