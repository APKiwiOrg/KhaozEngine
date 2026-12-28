#pragma once

#include "khaoz/khaoz_tiles.h"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string_view>

namespace khaoz::worlddata::tiles {

/// What lives in the whole process. A leaked share of a block that is still in use shows only in the holders.
struct block_usage {
    std::size_t blocks = 0, bytes = 0, holders = 0;
    bool operator==(const block_usage&) const = default;
};

/// Three numbers read one after the other, so another thread can change one in between.
[[nodiscard]] block_usage measure_blocks() noexcept;

/// The bytes of a block, or nothing for an unknown kind and for a size that 32 bits cannot count.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The order of the C call that asks it.
[[nodiscard]] std::optional<std::size_t> block_bytes(std::uint32_t kind, std::uint32_t count,
                                                     std::uint32_t text_units) noexcept;

/// A count of rows, values or units as the 32 bits of a block, or std::length_error.
[[nodiscard]] std::uint32_t block_count(std::size_t count);

/// One number of a run of tags, in two units with the low half first.
[[nodiscard]] inline std::uint32_t run_number(std::u16string_view units) noexcept {
    return static_cast<std::uint32_t>(units[0]) | (static_cast<std::uint32_t>(units[1]) << 16U);
}

/// One holder of the memory, which goes with the last of them on whichever thread that is.
class block_share {
  public:
    block_share() noexcept = default;
    block_share(const block_share& other) noexcept;
    block_share& operator=(const block_share& other) noexcept;
    ~block_share();

    [[nodiscard]] const void* data() const noexcept { return memory_.get(); }

  private:
    friend class native_block;
    block_share(void* memory, std::size_t bytes);

    std::shared_ptr<const void> memory_;
};

/// The rows of a list as a caller sends them. Nothing of it is checked or aligned.
struct sent_rows {
    khaoz_tiles_block_kind kind;
    const void* rows;
    std::uint32_t count;
    std::u16string_view texts;
};

/// Memory for one layer or one list of rows, aligned to 16.
class native_block {
  public:
    // Both throw std::invalid_argument for what they refuse and std::length_error for a size that 32 bits cannot count.
    /// A layer of zeros. Nothing may write it once a layer<T> holds it.
    native_block(khaoz_tiles_block_kind kind, std::uint32_t count);
    /// Copies the rows with their texts behind them and checks the copy.
    explicit native_block(const sent_rows& sent);
    /// Retains existing immutable storage with its element and text counts.
    native_block(const block_share& storage, khaoz_tiles_block_kind kind, std::uint32_t count,
                 std::uint32_t text_units) noexcept;
    native_block(const native_block&) = delete;
    native_block& operator=(const native_block&) = delete;

    [[nodiscard]] khaoz_tiles_block_kind kind() const noexcept { return kind_; }
    /// Values of a layer, or rows.
    [[nodiscard]] std::uint32_t count() const noexcept { return count_; }
    /// Zero for a layer.
    [[nodiscard]] std::uint32_t text_units() const noexcept { return text_units_; }
    [[nodiscard]] void* data() noexcept { return memory_; }
    [[nodiscard]] const void* data() const noexcept { return share_.data(); }
    [[nodiscard]] const block_share& share() const noexcept { return share_; }

  private:
    khaoz_tiles_block_kind kind_;
    std::uint32_t count_, text_units_ = 0;
    std::size_t bytes_;
    void* memory_;
    block_share share_;
};

/// Finds the block of a living token. The caller then holds it, whatever another thread releases.
[[nodiscard]] khaoz_status acquire_block(khaoz_worldstore_token token, std::shared_ptr<const native_block>& value);

} // namespace khaoz::worlddata::tiles
