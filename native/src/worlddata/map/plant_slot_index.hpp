#pragma once

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

/// A direct slot lookup over packed values, with storage only for occupied words.
class plant_slot_index {
  public:
    plant_slot_index() = default;

    explicit plant_slot_index(std::span<const std::uint64_t> mask, std::size_t first = 0) : first_(first) {
        for (std::size_t i = 0; i < mask.size(); ++i) {
            const auto bits = mask[i];
            if (bits == 0)
                continue;
            if (count_ == 0)
                start_ = i * word_bits + static_cast<std::size_t>(std::countr_zero(bits));
            end_ = i * word_bits + static_cast<std::size_t>(std::bit_width(bits));
            count_ += population(bits);
            used_[i / word_bits] |= std::uint64_t{1} << (i % word_bits);
        }
        if (end_ - start_ == count_)
            return;

        words_.reserve(population(used_[0]) + population(used_[1]));
        std::size_t rank = 0;
        for (const auto bits : mask) {
            if (bits == 0)
                continue;
            words_.push_back({bits, rank});
            rank += population(bits);
        }
    }

    [[nodiscard]] std::size_t count() const noexcept { return count_; }

    [[nodiscard]] std::optional<std::size_t> find(std::size_t slot) const noexcept {
        if (slot < start_ || slot >= end_)
            return std::nullopt;
        if (words_.empty())
            return first_ + slot - start_;
        const auto i = slot / word_bits;
        const auto group = i / word_bits;
        const auto word_bit = std::uint64_t{1} << (i % word_bits);
        if ((used_[group] & word_bit) == 0)
            return std::nullopt;
        const auto rank = (group == 0 ? 0 : population(used_[0])) + population(used_[group] & (word_bit - 1));
        const auto& word = words_[rank];
        const auto cell_bit = std::uint64_t{1} << (slot % word_bits);
        if ((word.mask & cell_bit) == 0)
            return std::nullopt;
        return first_ + word.first + population(word.mask & (cell_bit - 1));
    }

  private:
    static constexpr std::size_t word_bits = 64;
    static std::size_t population(std::uint64_t bits) noexcept { return static_cast<std::size_t>(std::popcount(bits)); }

    struct word_row {
        std::uint64_t mask;
        std::size_t first;
    };

    // A cell patch is 64 by 64 and its corners are 65 by 65.
    std::array<std::uint64_t, 2> used_{};
    std::vector<word_row> words_;
    std::size_t first_ = 0;
    std::size_t count_ = 0;
    std::size_t start_ = 0;
    std::size_t end_ = 0;
};

} // namespace khaoz::worlddata::map
