#pragma once

#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <stdexcept>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Every offset, count and slot of a channel has 32 bits.
inline std::uint32_t narrow_count(std::uint64_t count) {
    if (count > std::numeric_limits<std::uint32_t>::max())
        throw std::length_error("A channel counts in 32 bits");
    return static_cast<std::uint32_t>(count);
}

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

    /// Adds this many elements. Where they are kept, `write` fills them in.
    template <class Write> void add(std::size_t count, Write write) {
        if (!kept_) {
            *count_ += count;
            return;
        }
        const auto end = kept_->size();
        kept_->resize(end + count);
        write(std::span(*kept_).subspan(end));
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

inline void add_utf16le(row_tally<std::uint8_t>& text, std::u16string_view units) {
    text.add(units.size() * 2, [units](std::span<std::uint8_t> bytes) {
        std::size_t at = 0;
        for (const char16_t unit : units) {
            bytes[at++] = static_cast<std::uint8_t>(unit & 0xffU);
            bytes[at++] = static_cast<std::uint8_t>(unit >> 8U);
        }
    });
}

} // namespace khaoz::worlddata::tiles
