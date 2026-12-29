#pragma once

#include "row_list.hpp"

#include <string>
#include <unordered_map>
#include <vector>

namespace khaoz::worlddata::tiles {

[[nodiscard]] std::size_t text_hash(std::u16string_view units);

/// Makes the rows of a list in C++. Equal texts are stored once.
template <row_slot Slot> class row_builder {
  public:
    using text_hasher = std::size_t (*)(std::u16string_view);
    explicit row_builder(text_hasher hash = text_hash) : hash_(hash) {}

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
    text_hasher hash_;
    std::unordered_multimap<std::size_t, khaoz_tiles_text_place> places_;
};

} // namespace khaoz::worlddata::tiles
