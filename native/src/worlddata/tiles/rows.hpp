#pragma once

#include "native_block.hpp"

#include <concepts>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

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

/// The tags of one row, read one after the other out of their run. It borrows the block.
class tag_run {
  public:
    class iterator {
      public:
        using value_type = std::optional<std::u16string_view>;
        using difference_type = std::ptrdiff_t;
        iterator() = default;
        [[nodiscard]] value_type operator*() const noexcept;
        iterator& operator++() noexcept;
        void operator++(int) noexcept { ++*this; }
        [[nodiscard]] bool operator==(const iterator&) const = default;

      private:
        friend class tag_run;
        iterator(const char16_t* at, std::uint32_t left) noexcept : at_(at), left_(left) {}
        const char16_t* at_ = nullptr;
        std::uint32_t left_ = 0;
    };

    tag_run() = default;
    explicit tag_run(std::u16string_view units) noexcept : units_(units) {}
    [[nodiscard]] std::uint32_t size() const noexcept;
    [[nodiscard]] iterator begin() const noexcept;
    [[nodiscard]] iterator end() const noexcept;

  private:
    std::u16string_view units_;
};
static_assert(std::input_iterator<tag_run::iterator>);

/// The rows of one list. A copy holds the same block, and nothing writes the block of a list.
template <row_slot Slot> class row_list {
  public:
    /// No row and no block.
    row_list() = default;
    /// Throws std::invalid_argument for a block of another kind. The block has checked everything else when it was
    /// made.
    explicit row_list(const native_block& block);

    [[nodiscard]] std::size_t size() const noexcept { return count_; }
    [[nodiscard]] bool empty() const noexcept { return count_ == 0; }
    [[nodiscard]] const Slot* begin() const noexcept { return static_cast<const Slot*>(share_.data()); }
    [[nodiscard]] const Slot* end() const noexcept { return begin() + count_; }
    // Through a span, because the hardened standard libraries check its index and nobody checks that of a pointer.
    [[nodiscard]] const Slot& operator[](std::size_t row) const noexcept { return std::span(begin(), count_)[row]; }

    /// The units of a place of one of these rows, or nothing for a null text.
    [[nodiscard]] std::optional<std::u16string_view> text(khaoz_tiles_text_place place) const noexcept;
    [[nodiscard]] std::optional<tag_run> tags(khaoz_tiles_text_place place) const noexcept;

    /// Whether both are the same block, or both have none. Equal rows in two blocks do not count.
    [[nodiscard]] bool is_same(const row_list& other) const noexcept { return share_.data() == other.share_.data(); }

  private:
    block_share share_;
    std::size_t count_ = 0;
};

using object_rows = row_list<khaoz_tiles_object_slot>;
using marker_rows = row_list<khaoz_tiles_marker_slot>;

/// The 32-bit FNV-1a of all units, which only finds the texts that may be equal.
[[nodiscard]] std::uint32_t text_hash(std::u16string_view units) noexcept;

/// Makes the rows of a list in C++. Equal texts are stored once.
template <row_slot Slot> class row_builder {
  public:
    [[nodiscard]] khaoz_tiles_text_place place(std::optional<std::u16string_view> text);
    [[nodiscard]] khaoz_tiles_text_place place_tags(std::span<const std::optional<std::u16string_view>> tags);
    void add(const Slot& row) { rows_.push_back(row); }
    /// Gives a list without a block when there is no row.
    [[nodiscard]] row_list<Slot> finish() &&;

  private:
    void append(std::u16string_view units);
    void append_number(std::uint32_t number);
    /// The place of the units from start to the end, which go again where equal ones stand already.
    khaoz_tiles_text_place keep(std::size_t start);

    std::vector<Slot> rows_;
    std::u16string texts_;
    std::unordered_multimap<std::uint32_t, khaoz_tiles_text_place> places_;
};

} // namespace khaoz::worlddata::tiles
