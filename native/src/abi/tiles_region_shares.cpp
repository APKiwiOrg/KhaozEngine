#include "tiles_region_shares.hpp"

#include "tiles_handles.hpp"

#include <algorithm>

namespace khaoz::worlddata::tiles {
namespace {

struct region_shares {
    std::vector<khaoz_tiles_shared_plane> planes;
    khaoz_tiles_shared_region rows{};

    explicit region_shares(std::size_t count) : planes(count) {}
    region_shares(const region_shares&) = delete;
    region_shares& operator=(const region_shares&) = delete;

    ~region_shares() {
        for (const auto& plane : planes)
            for (const auto& slot : plane.layers)
                release(slot);
        release(rows.objects);
        release(rows.markers);
    }

    static void release(const khaoz_tiles_shared_block& block) noexcept {
        if (block.block != 0)
            khaoz_tiles_block_release(block.block);
    }

    void deliver(std::span<khaoz_tiles_shared_plane> destination, khaoz_tiles_shared_region& shared) noexcept {
        std::ranges::copy(planes, destination.begin());
        shared = rows;
        rows = {};
        planes.clear();
    }
};

template <layer_element T>
khaoz_status export_layer(const std::optional<layer<T>>& value, khaoz_tiles_shared_block& out) {
    if (!value)
        return KHAOZ_OK;
    return export_block_share(value->storage(), block_kind_of<T>, block_count(value->size()), 0, out);
}

template <row_slot Slot>
khaoz_status export_rows(const row_list<Slot>& list, khaoz_tiles_block_kind kind, khaoz_tiles_shared_block& out) {
    if (list.empty())
        return KHAOZ_OK;
    return export_block_share(list.storage(), kind, block_count(list.size()), list.text_units(), out);
}

khaoz_status export_plane(const region_plane& plane, khaoz_tiles_shared_plane& result) {
    if (const auto status = export_layer(plane.heights, result.layers[0]); status != KHAOZ_OK)
        return status;
    if (const auto status = export_layer(plane.underlay, result.layers[1]); status != KHAOZ_OK)
        return status;
    if (const auto status = export_layer(plane.overlay, result.layers[2]); status != KHAOZ_OK)
        return status;
    if (const auto status = export_layer(plane.overlay_shape, result.layers[3]); status != KHAOZ_OK)
        return status;
    if (const auto status = export_layer(plane.overlay_rotation, result.layers[4]); status != KHAOZ_OK)
        return status;
    return export_layer(plane.settings, result.layers[5]);
}

} // namespace

khaoz_status share_file_region(const region_block& region, std::span<khaoz_tiles_shared_plane> planes,
                               khaoz_tiles_shared_region& shared) {
    const auto count = region.planes.size();
    std::ranges::fill(planes.first(std::min(count, planes.size())), khaoz_tiles_shared_plane{});
    if (planes.size() < count) {
        shared.plane_count = block_count(count);
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    region_shares staged(count);
    for (std::size_t index = 0; index < count; ++index)
        if (const auto status = export_plane(region.planes[index], staged.planes[index]); status != KHAOZ_OK)
            return status;
    if (const auto status = export_rows(region.objects, KHAOZ_TILES_BLOCK_OBJECTS, staged.rows.objects);
        status != KHAOZ_OK)
        return status;
    if (const auto status = export_rows(region.markers, KHAOZ_TILES_BLOCK_MARKERS, staged.rows.markers);
        status != KHAOZ_OK)
        return status;
    staged.rows.plane_count = block_count(count);
    staged.deliver(planes, shared);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
