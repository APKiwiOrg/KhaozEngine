#pragma once

#include "native_block.hpp"
#include "tag_run.hpp"

#include <concepts>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

// The layout that TileLayoutTests and the C fixture compare from their sides.
static_assert(sizeof(khaoz_tiles_text_place) == 8);
static_assert(sizeof(khaoz_tiles_object_slot) == 40 && alignof(khaoz_tiles_object_slot) == 8);
static_assert(offsetof(khaoz_tiles_object_slot, x) == 8 && offsetof(khaoz_tiles_object_slot, rotation) == 20 &&
              offsetof(khaoz_tiles_object_slot, archetype) == 24 && offsetof(khaoz_tiles_object_slot, tags) == 32);
static_assert(sizeof(khaoz_tiles_marker_slot) == 28 && alignof(khaoz_tiles_marker_slot) == 4);
static_assert(offsetof(khaoz_tiles_marker_slot, name) == 12 && offsetof(khaoz_tiles_marker_slot, tags) == 20);

namespace khaoz::worlddata::tiles {

template <class T>
concept row_slot = std::same_as<T, khaoz_tiles_object_slot> || std::same_as<T, khaoz_tiles_marker_slot>;

/// The rows of one list. A copy holds the same block, and nothing writes the block of a list.
template <row_slot Slot> class row_list {
  public:
    /// No row and no block.
    row_list() = default;
    /// Throws std::invalid_argument for a block of another kind. The block has checked its rows already.
    explicit row_list(const native_block& row_payload);

    [[nodiscard]] std::size_t size() const noexcept { return count_; }
    [[nodiscard]] bool empty() const noexcept { return count_ == 0; }
    [[nodiscard]] const block_share& storage() const noexcept { return share_; }
    [[nodiscard]] std::uint32_t text_units() const noexcept { return text_units_; }
    [[nodiscard]] const Slot* begin() const noexcept { return static_cast<const Slot*>(share_.data()); }
    [[nodiscard]] const Slot* end() const noexcept { return begin() + count_; }
    // Through a span, because the hardened standard libraries check its index and nobody checks that of a pointer.
    [[nodiscard]] const Slot& operator[](std::size_t row) const noexcept { return std::span(begin(), count_)[row]; }

    /// The units of a place of one of these rows, or nothing for a null text.
    [[nodiscard]] std::optional<std::u16string_view> text(khaoz_tiles_text_place location) const noexcept;
    [[nodiscard]] std::optional<tag_run> tags(khaoz_tiles_text_place location) const noexcept;

    /// Whether both are the same block, or both have none. Equal rows in two blocks do not count.
    [[nodiscard]] bool is_same(const row_list& other) const noexcept { return share_.data() == other.share_.data(); }

  private:
    block_share share_;
    std::uint32_t count_ = 0, text_units_ = 0;
};

using object_rows = row_list<khaoz_tiles_object_slot>;
using marker_rows = row_list<khaoz_tiles_marker_slot>;

} // namespace khaoz::worlddata::tiles
