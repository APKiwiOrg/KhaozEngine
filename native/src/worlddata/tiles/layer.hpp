#pragma once

#include "native_block.hpp"

#include <algorithm>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <stdexcept>
#include <vector>

namespace khaoz::worlddata::tiles {

template <class T>
concept layer_element =
    std::same_as<T, std::int16_t> || std::same_as<T, std::uint16_t> || std::same_as<T, std::uint8_t>;

/// How often the whole process has compared two layers by their values so far.
[[nodiscard]] std::size_t value_comparisons() noexcept;
void count_value_comparison() noexcept;

template <layer_element T>
inline constexpr khaoz_tiles_block_kind block_kind_of =
    sizeof(T) == 1 ? KHAOZ_TILES_BLOCK_BYTES : KHAOZ_TILES_BLOCK_SHORTS;

/// Throws std::invalid_argument unless the block holds values of this size.
template <layer_element T> void require_values(const native_block& made) {
    if (made.kind() != block_kind_of<T>)
        throw std::invalid_argument("A layer needs a block of its own element size");
}

/// The values of a block that no layer holds yet, to fill it.
template <layer_element T> [[nodiscard]] std::span<T> layer_values(native_block& made) {
    require_values<T>(made);
    return {static_cast<T*>(made.data()), made.count()};
}

/// The values of one layer, which it cannot write. A copy holds the same buffer.
template <layer_element T> class layer {
  public:
    using value_type = T;

    explicit layer(std::size_t count = 0, T value = {}) : layer(std::vector<T>(count, value)) {}
    explicit layer(std::span<const T> values) : size_(values.size()) {
        native_block made(block_kind_of<T>, block_count(values.size()));
        std::ranges::copy(values, layer_values<T>(made).begin());
        share_ = made.share();
    }
    explicit layer(const native_block& made) : share_(made.share()), size_(made.count()) { require_values<T>(made); }

    [[nodiscard]] std::size_t size() const noexcept { return size_; }
    [[nodiscard]] bool empty() const noexcept { return size_ == 0; }
    [[nodiscard]] const T* data() const noexcept { return static_cast<const T*>(share_.data()); }
    [[nodiscard]] const T* begin() const noexcept { return data(); }
    [[nodiscard]] const T* end() const noexcept { return data() + size_; }
    // Through a span, because the hardened standard libraries check its index and nobody checks that of a pointer.
    [[nodiscard]] const T& operator[](std::size_t index) const noexcept { return std::span(data(), size_)[index]; }
    [[nodiscard]] const T& at(std::size_t index) const {
        if (index >= size_)
            throw std::out_of_range("Layer index out of range");
        return data()[index];
    }

    /// By the block first, and by the values only when there are two.
    friend bool operator==(const layer& lhs, const layer& rhs) noexcept {
        if (lhs.data() == rhs.data())
            return true;
        count_value_comparison();
        return std::ranges::equal(lhs, rhs);
    }

  private:
    block_share share_;
    std::size_t size_;
};

} // namespace khaoz::worlddata::tiles
