#pragma once

#include "khaoz/worlddata/tiles_read.hpp"
#include "manifest_text.hpp"
#include "row_tally.hpp"

#include <cstdint>
#include <functional>
#include <map>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Appends the units and names their bytes.
[[nodiscard]] text_range add_units(row_tally<std::uint8_t>& text, std::u16string_view units);

/// The same for a stored text. An absent one appends nothing and is two zeros.
[[nodiscard]] text_range add_text(row_tally<std::uint8_t>& text, const text_ref& value);
[[nodiscard]] text_range add_text(row_tally<std::uint8_t>& text, const nullable_manifest_text& value);

/// Stores each key of a channel once, for all the rows that name it.
class key_texts {
  public:
    explicit key_texts(std::vector<std::uint8_t>& bytes) noexcept : text_(bytes) {}

    /// An absent key is two zeros.
    [[nodiscard]] text_range range_of(const text_ref& key);
    [[nodiscard]] text_range range_of(const nullable_manifest_text& key) { return range_of(text_ref(key)); }

  private:
    row_tally<std::uint8_t> text_;
    std::map<std::u16string, text_range, std::less<>> ranges_;
};

} // namespace khaoz::worlddata::tiles
