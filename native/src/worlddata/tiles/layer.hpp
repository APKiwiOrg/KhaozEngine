#pragma once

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

/// What lives in the whole process. A leaked share of a buffer that is still in use shows only in the holders.
struct layer_usage {
    std::size_t buffers = 0, bytes = 0, holders = 0;
    bool operator==(const layer_usage&) const = default;
};

/// Three numbers read one after the other, so another thread can change one in between.
[[nodiscard]] layer_usage measure_layers() noexcept;

/// How often the whole process has compared two layers by their values so far.
[[nodiscard]] std::size_t value_comparisons() noexcept;
void count_value_comparison() noexcept;

/// One holder of a block, which goes with the last of them on whichever thread that is.
class layer_share {
  public:
    layer_share(const layer_share& other) noexcept;
    layer_share& operator=(const layer_share&) noexcept = default;
    ~layer_share();

    [[nodiscard]] const void* data() const noexcept { return block_.get(); }

  private:
    friend class layer_buffer;
    layer_share(void* block, std::size_t bytes);

    std::shared_ptr<const void> block_;
};

struct layer_shape {
    /// In bytes, one or two.
    std::size_t element_size;
    std::size_t count;
};

/// A counted block of values, aligned to 16. Nothing may write it once a layer shares it, as no comparison sees that.
class layer_buffer {
  public:
    /// Zeroed.
    explicit layer_buffer(layer_shape shape);
    template <layer_element T>
    explicit layer_buffer(std::span<const T> source) : layer_buffer(layer_shape{sizeof(T), source.size()}) {
        std::ranges::copy(source, values<T>().begin());
    }
    layer_buffer(const layer_buffer&) = delete;
    layer_buffer& operator=(const layer_buffer&) = delete;

    [[nodiscard]] layer_shape shape() const noexcept { return shape_; }
    template <layer_element T> [[nodiscard]] std::span<T> values() {
        require_element(sizeof(T));
        return {static_cast<T*>(block_), shape_.count};
    }
    template <layer_element T> [[nodiscard]] const layer_share& share() const {
        require_element(sizeof(T));
        return share_;
    }

  private:
    void require_element(std::size_t size) const;

    layer_shape shape_;
    void* block_;
    layer_share share_;
};

/// The values of one layer, which it cannot write. A copy holds the same buffer.
template <layer_element T> class layer {
  public:
    using value_type = T;

    explicit layer(std::size_t count = 0, T value = {}) : layer(std::vector<T>(count, value)) {}
    explicit layer(std::span<const T> values) : layer(layer_buffer(values)) {}
    explicit layer(const layer_buffer& buffer) : share_(buffer.share<T>()), size_(buffer.shape().count) {}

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

    /// By the buffer first, and by the values only when there are two.
    friend bool operator==(const layer& lhs, const layer& rhs) noexcept {
        if (lhs.data() == rhs.data())
            return true;
        count_value_comparison();
        return std::ranges::equal(lhs, rhs);
    }

  private:
    layer_share share_;
    std::size_t size_;
};

} // namespace khaoz::worlddata::tiles
