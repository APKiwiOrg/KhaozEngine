#pragma once

#include "worlddata/tiles/region_things.hpp"

#include <cstddef>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::test {

struct region_draft {
    worlddata::tiles::region_coord coord;
    std::vector<worlddata::tiles::region_plane> planes;
    bool objects_covered = true;
    bool markers_covered = true;
    std::vector<std::optional<worlddata::tiles::region_object>> objects;
    std::vector<std::optional<worlddata::tiles::manifest_marker>> markers;
};

[[nodiscard]] inline worlddata::tiles::region_block store_region(region_draft draft) {
    worlddata::tiles::region_block body;
    body.coord = draft.coord;
    body.planes = std::move(draft.planes);
    body.objects_covered = draft.objects_covered;
    body.markers_covered = draft.markers_covered;
    body.objects = std::move(draft.objects);
    body.markers = std::move(draft.markers);
    return body;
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

[[nodiscard]] inline std::vector<std::optional<worlddata::tiles::manifest_marker>>
copy_region_markers(const worlddata::tiles::region_block& body) {
    std::vector<std::optional<worlddata::tiles::manifest_marker>> rows(marker_count(body));
    for (std::size_t slot = 0; slot < rows.size(); ++slot)
        if (const auto held = marker_in(body, slot)) {
            const auto marker = borrowed(held);
            rows[slot] = worlddata::tiles::manifest_marker{copy_region_text(marker.name), marker.x, marker.z,
                                                           marker.plane, copy_region_tags(marker.tags)};
        }
    return rows;
}

[[nodiscard]] inline region_draft copy_region(const worlddata::tiles::region_block& body) {
    region_draft draft;
    draft.coord = body.coord;
    draft.planes = body.planes;
    draft.objects_covered = body.objects_covered;
    draft.markers_covered = body.markers_covered;
    draft.objects.resize(object_count(body));
    for (std::size_t slot = 0; slot < draft.objects.size(); ++slot)
        if (const auto held = object_in(body, slot)) {
            const auto object = borrowed(held);
            draft.objects[slot] = worlddata::tiles::region_object{
                object.id,       copy_region_text(object.archetype_id), object.x, object.z, object.plane,
                object.rotation, copy_region_tags(object.tags)};
        }
    draft.markers = copy_region_markers(body);
    return draft;
}

} // namespace khaoz::test
