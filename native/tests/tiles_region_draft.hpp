#pragma once

#include "worlddata/tiles/region_draft.hpp"
#include "worlddata/tiles/region_things.hpp"

#include <cstddef>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::test {

using worlddata::tiles::region_draft;
using worlddata::tiles::store_region;

[[nodiscard]] inline worlddata::tiles::object_ref object_view_of(const worlddata::tiles::region_object& row) noexcept {
    return {row.id,
            row.x,
            row.z,
            row.plane,
            row.rotation,
            worlddata::tiles::text_ref(row.archetype_id),
            worlddata::tiles::tags_ref(row.tags)};
}

[[nodiscard]] inline worlddata::tiles::nullable_manifest_text copy_region_text(worlddata::tiles::text_ref text) {
    if (const auto* bytes = text.bytes())
        return std::string(*bytes);
    if (const auto* units = text.units())
        return std::u16string(*units);
    return std::nullopt;
}

[[nodiscard]] inline std::optional<worlddata::tiles::manifest_text_rows>
copy_region_tags(worlddata::tiles::tags_ref tags) {
    if (!tags)
        return std::nullopt;
    worlddata::tiles::manifest_text_rows rows;
    rows.reserve(tags.size());
    for (const auto tag : tags.texts())
        rows.push_back(copy_region_text(tag));
    return rows;
}

template <class Row = worlddata::tiles::manifest_marker>
[[nodiscard]] std::vector<Row> copy_region_markers(const worlddata::tiles::region_block& body) {
    std::vector<Row> rows;
    rows.reserve(marker_count(body));
    for (std::size_t slot = 0; slot < marker_count(body); ++slot) {
        const auto marker = borrowed(marker_in(body, slot));
        rows.emplace_back(worlddata::tiles::manifest_marker{copy_region_text(marker.name), marker.x, marker.z,
                                                            marker.plane, copy_region_tags(marker.tags)});
    }
    return rows;
}

[[nodiscard]] inline region_draft copy_region(const worlddata::tiles::region_block& body) {
    region_draft draft;
    draft.coord = body.coord;
    draft.planes = body.planes;
    draft.objects_covered = body.objects_covered;
    draft.markers_covered = body.markers_covered;
    draft.objects.reserve(object_count(body));
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto object = borrowed(object_in(body, slot));
        draft.objects.push_back({object.id, copy_region_text(object.archetype_id), object.x, object.z, object.plane,
                                 object.rotation, copy_region_tags(object.tags)});
    }
    draft.markers = copy_region_markers(body);
    return draft;
}

} // namespace khaoz::test
