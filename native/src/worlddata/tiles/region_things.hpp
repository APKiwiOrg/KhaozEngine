#pragma once

#include "manifest.hpp"
#include "manifest_text.hpp"
#include "region.hpp"

#include <cstddef>
#include <cstdint>

// The one place where a reader learns how a region stores its objects and markers.
namespace khaoz::worlddata::tiles {

template <row_slot Slot> class region_handle {
  public:
    region_handle() = default;
    region_handle(std::nullptr_t) noexcept {}
    region_handle(const row_list<Slot>& rows, std::size_t slot) noexcept : rows_(&rows), row_(&rows[slot]) {}

    [[nodiscard]] explicit operator bool() const noexcept { return row_ != nullptr; }
    [[nodiscard]] bool operator==(const region_handle&) const = default;

    [[nodiscard]] const Slot& row() const noexcept { return *row_; }
    [[nodiscard]] text_ref text(khaoz_tiles_text_place location) const noexcept {
        return text_ref(rows_->text(location));
    }
    [[nodiscard]] tags_ref tags(khaoz_tiles_text_place location) const noexcept {
        return tags_ref(rows_->tags(location));
    }

  private:
    const row_list<Slot>* rows_ = nullptr;
    const Slot* row_ = nullptr;
};

using object_handle = region_handle<khaoz_tiles_object_slot>;
using marker_handle = region_handle<khaoz_tiles_marker_slot>;

/// The values of one object with its texts borrowed, passed by value.
struct object_ref {
    std::int64_t id = 0;
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0;
    text_ref archetype_id;
    tags_ref tags;
};

/// The same for one marker.
struct marker_ref {
    text_ref name;
    std::int32_t x = 0, z = 0, plane = 0;
    tags_ref tags;
};

[[nodiscard]] inline std::size_t object_count(const region_block& body) noexcept { return body.objects.size(); }
[[nodiscard]] inline std::size_t marker_count(const region_block& body) noexcept { return body.markers.size(); }

[[nodiscard]] inline object_handle object_in(const region_block& body, std::size_t slot) noexcept {
    return slot < object_count(body) ? object_handle(body.objects, slot) : nullptr;
}
[[nodiscard]] inline marker_handle marker_in(const region_block& body, std::size_t slot) noexcept {
    return slot < marker_count(body) ? marker_handle(body.markers, slot) : nullptr;
}

/// The row behind a handle that is not null.
[[nodiscard]] inline object_ref borrowed(object_handle held) noexcept {
    const auto& row = held.row();
    return {row.id, row.x, row.z, row.plane, row.rotation, held.text(row.archetype), held.tags(row.tags)};
}
[[nodiscard]] inline marker_ref borrowed(marker_handle held) noexcept {
    const auto& row = held.row();
    return {held.text(row.name), row.x, row.z, row.plane, held.tags(row.tags)};
}
[[nodiscard]] inline marker_ref borrowed(const manifest_marker& marker) noexcept {
    return {text_ref(marker.name), marker.x, marker.z, marker.plane, tags_ref(marker.tags)};
}

} // namespace khaoz::worlddata::tiles
