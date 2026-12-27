#include "region_draft.hpp"

#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

std::optional<std::u16string_view> draft_units(const nullable_manifest_text& value, std::u16string& decoded) {
    if (!value)
        return std::nullopt;
    if (const auto* units = std::get_if<std::u16string>(&*value))
        return *units;
    auto units = ordinal_key(*value);
    if (!units)
        throw invalid_manifest_row{};
    decoded = std::move(*units);
    return decoded;
}

template <row_slot Slot> class draft_rows {
  public:
    [[nodiscard]] khaoz_tiles_text_place text(const nullable_manifest_text& value) {
        return rows_.place(draft_units(value, text_units_));
    }

    [[nodiscard]] khaoz_tiles_text_place tags(const std::optional<manifest_text_rows>& values) {
        if (!values)
            return {0, KHAOZ_TILES_NO_TEXT};
        tag_units_.resize(values->size());
        tag_views_.clear();
        tag_views_.reserve(values->size());
        for (std::size_t index = 0; index < values->size(); ++index)
            tag_views_.push_back(draft_units((*values)[index], tag_units_[index]));
        return rows_.place_tags(tag_views_);
    }

    void add(const Slot& slot) { rows_.add(slot); }
    [[nodiscard]] row_list<Slot> finish() && { return std::move(rows_).finish(); }

  private:
    row_builder<Slot> rows_;
    std::u16string text_units_;
    std::vector<std::u16string> tag_units_;
    std::vector<std::optional<std::u16string_view>> tag_views_;
};

template <class Region> void store_items(region_draft& draft, Region& body) {
    if constexpr (std::same_as<decltype(body.objects), object_rows>) {
        draft_rows<khaoz_tiles_object_slot> objects;
        for (const auto& object : draft.objects)
            objects.add({object.id, object.x, object.z, object.plane, object.rotation,
                         objects.text(object.archetype_id), objects.tags(object.tags)});
        body.objects = std::move(objects).finish();

        draft_rows<khaoz_tiles_marker_slot> markers;
        for (const auto& marker : draft.markers)
            markers.add({marker.x, marker.z, marker.plane, markers.text(marker.name), markers.tags(marker.tags)});
        body.markers = std::move(markers).finish();
    } else {
        body.objects.reserve(draft.objects.size());
        for (auto& object : draft.objects)
            body.objects.emplace_back(std::move(object));
        body.markers.reserve(draft.markers.size());
        for (auto& marker : draft.markers)
            body.markers.emplace_back(std::move(marker));
    }
}

} // namespace

region_block store_region(region_draft draft) {
    region_block body;
    body.coord = draft.coord;
    body.planes = std::move(draft.planes);
    body.objects_covered = draft.objects_covered;
    body.markers_covered = draft.markers_covered;
    try {
        store_items(draft, body);
    } catch (const std::length_error&) {
        throw invalid_manifest_row{};
    }
    return body;
}

} // namespace khaoz::worlddata::tiles
