#include "channel_text.hpp"

#include "manifest.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::tiles {

text_range add_units(row_tally<std::uint8_t>& text, std::u16string_view units) {
    const text_range range{narrow_count(text.size()), narrow_count(units.size() * 2), true};
    add_utf16le(text, units);
    return range;
}

text_range add_text(row_tally<std::uint8_t>& text, const text_ref& value) {
    if (!value)
        return {};
    if (const auto* units = value.units())
        return add_units(text, *units);
    return add_units(text, required_row(ordinal_key(value)));
}

text_range add_text(row_tally<std::uint8_t>& text, const nullable_manifest_text& value) {
    return add_text(text, text_ref(value));
}

text_range key_texts::range_of(const text_ref& key) {
    if (!key)
        return {};
    std::optional<std::u16string> decoded;
    std::u16string_view units;
    if (const auto* held = key.units()) {
        units = *held;
    } else {
        decoded = ordinal_key(key);
        units = required_row(decoded);
    }
    if (const auto known = ranges_.find(units); known != ranges_.end())
        return known->second;
    const auto range = add_units(text_, units);
    ranges_.emplace(units, range);
    return range;
}

} // namespace khaoz::worlddata::tiles
