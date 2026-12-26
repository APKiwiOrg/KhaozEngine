#include "channel_text.hpp"

#include "manifest.hpp"

#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::tiles {

text_range add_units(row_tally<std::uint8_t>& text, std::u16string_view units) {
    const text_range range{narrow_count(text.size()), narrow_count(units.size() * 2), true};
    add_utf16le(text, units);
    return range;
}

text_range add_text(row_tally<std::uint8_t>& text, const nullable_manifest_text& value) {
    return value ? add_units(text, required_row(ordinal_key(*value))) : text_range{};
}

text_range key_texts::range_of(const nullable_manifest_text& key) {
    if (!key)
        return {};
    const auto [found, added] = ranges_.try_emplace(required_row(ordinal_key(*key)));
    if (added)
        found->second = add_units(text_, found->first);
    return found->second;
}

} // namespace khaoz::worlddata::tiles
