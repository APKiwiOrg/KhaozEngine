#include "archetypes_channel.hpp"

#include "channel_text.hpp"
#include "row_tally.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct archetype_rows {
    std::vector<archetype_row> rows;
    std::vector<text_range> tags;
    std::vector<std::uint8_t> text;
    archetypes_channel channel{};

    archetype_rows() = default;
    archetype_rows(const archetype_rows&) = delete;
    archetype_rows& operator=(const archetype_rows&) = delete;
};

/// A lookup key with the place of its archetype.
using keyed_place = std::pair<std::u16string_view, std::size_t>;

/// Ascending by UTF-16 unit, without the empty key, which no object resolves.
std::vector<keyed_place> resolvable(const catalog_data& catalog) {
    std::vector<keyed_place> keys;
    keys.reserve(catalog.archetype_index.size());
    for (const auto& [key, place] : catalog.archetype_index)
        if (!key.empty())
            keys.emplace_back(key, place);
    std::ranges::sort(keys, {}, &keyed_place::first);
    return keys;
}

} // namespace

std::shared_ptr<const archetypes_channel> build_archetypes_channel(const product_view& view, std::uint64_t generation) {
    const auto keys = resolvable(*view.catalog);
    const auto built = std::make_shared<archetype_rows>();
    built->rows.reserve(keys.size());
    row_tally<std::uint8_t> text(built->text);
    for (const auto& [key, place] : keys) {
        const auto& archetype = view.catalog->archetypes.at(place);
        archetype_row row{};
        row.key = add_units(text, key);
        row.mesh = add_text(text, archetype.mesh_ref);
        row.lod_mesh = add_text(text, archetype.lod_mesh_ref);
        row.source_name = add_text(text, archetype.source_name);
        row.is_file = archetype.is_file;
        row.roof = archetype.is_roof;
        row.size_x = archetype.size_x;
        row.size_z = archetype.size_z;
        row.yaw_offset_degrees = archetype.yaw_offset_degrees;
        row.collision = archetype.collision;
        row.tag_offset = narrow_count(built->tags.size());
        if (archetype.tags)
            for (const auto& tag : *archetype.tags)
                built->tags.push_back(add_text(text, tag));
        row.tag_count = narrow_count(built->tags.size()) - row.tag_offset;
        built->rows.push_back(row);
    }
    built->tags.shrink_to_fit();
    built->text.shrink_to_fit();
    built->channel = {generation, built->rows, built->tags, built->text};
    return {built, &built->channel};
}

} // namespace khaoz::worlddata::tiles
