#pragma once

#include "manifest.hpp"
#include "manifest_text.hpp"
#include "region.hpp"

#include <cstddef>
#include <cstdint>

// The one place where a reader learns how a region stores its objects and markers.
namespace khaoz::worlddata::tiles {

template <class Row> class region_handle {
  public:
    region_handle() = default;
    region_handle(std::nullptr_t) noexcept {}
    explicit region_handle(const Row* row) noexcept : row_(row) {}

    [[nodiscard]] explicit operator bool() const noexcept { return row_ != nullptr; }
    [[nodiscard]] bool operator==(const region_handle&) const = default;

    [[nodiscard]] const Row& row() const noexcept { return *row_; }

  private:
    const Row* row_ = nullptr;
};

using object_handle = region_handle<region_object>;
using marker_handle = region_handle<manifest_marker>;

/// The values of one object with its texts borrowed, passed by value.
struct object_ref {
    std::int64_t id = 0;
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0;
    text_ref archetype_id;
    tags_ref tags;

    object_ref() = default;
    // Implicit, so that a row stands wherever a borrowed object is asked for.
    object_ref(const region_object& row) noexcept
        : id(row.id), x(row.x), z(row.z), plane(row.plane), rotation(row.rotation), archetype_id(row.archetype_id),
          tags(row.tags) {}
};

/// The same for one marker.
struct marker_ref {
    text_ref name;
    std::int32_t x = 0, z = 0, plane = 0;
    tags_ref tags;

    explicit marker_ref(const manifest_marker& row) noexcept
        : name(row.name), x(row.x), z(row.z), plane(row.plane), tags(row.tags) {}
};

/// The slots of a list, empty ones included.
[[nodiscard]] inline std::size_t object_count(const region_block& body) noexcept { return body.objects.size(); }
[[nodiscard]] inline std::size_t marker_count(const region_block& body) noexcept { return body.markers.size(); }

/// Null for an empty slot and for one past the end.
[[nodiscard]] inline object_handle object_in(const region_block& body, std::size_t slot) noexcept {
    if (slot >= body.objects.size())
        return nullptr;
    const auto& row = body.objects[slot];
    return object_handle(row ? &*row : nullptr);
}
[[nodiscard]] inline marker_handle marker_in(const region_block& body, std::size_t slot) noexcept {
    if (slot >= body.markers.size())
        return nullptr;
    const auto& row = body.markers[slot];
    return marker_handle(row ? &*row : nullptr);
}

/// The row behind a handle that is not null.
[[nodiscard]] inline object_ref borrowed(object_handle held) noexcept { return object_ref(held.row()); }
[[nodiscard]] inline marker_ref borrowed(marker_handle held) noexcept { return marker_ref(held.row()); }

[[nodiscard]] inline bool holds_every_object(const region_block& body) noexcept {
    for (std::size_t slot = 0; slot < object_count(body); ++slot)
        if (!object_in(body, slot))
            return false;
    return true;
}

} // namespace khaoz::worlddata::tiles
