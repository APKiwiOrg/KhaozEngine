#include "shared_planes.hpp"

#include "layer_list.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <optional>

namespace khaoz::worlddata::tiles {
namespace {

bool has_valid_masks(const khaoz_tiles_shared_plane& row) noexcept {
    return row.coverage <= region_plane::full && (unsigned{row.presence} & ~unsigned{row.coverage}) == 0 &&
           std::ranges::all_of(row.reserved, [](auto byte) { return byte == 0; });
}

template <layer_element T>
khaoz_status share_layer(khaoz_worldstore_token token, bool present, std::optional<layer<T>>& values) {
    if (!present)
        return token == 0 ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<const layer_buffer> buffer;
    if (const auto status = acquire_layer(token, buffer); status != KHAOZ_OK)
        return status == KHAOZ_ERROR_STALE_HANDLE ? status : KHAOZ_ERROR_INVALID_ARGUMENT;
    if (buffer->shape().element_size != sizeof(T))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    values.emplace(*buffer);
    return KHAOZ_OK;
}

} // namespace

khaoz_status share_planes(std::span<const khaoz_tiles_shared_plane> table, std::vector<region_plane>& planes) {
    planes.reserve(planes.size() + table.size());
    bool stale = false, invalid = false;
    for (const auto& row : table) {
        if (!has_valid_masks(row))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        auto& plane = planes.emplace_back();
        plane.coverage = row.coverage;
        const std::span tokens(row.layers);
        each_layer([&](layer_row place, auto values) {
            const auto slot = static_cast<std::size_t>(std::countr_zero(place.bit));
            const auto status = share_layer(tokens[slot], (row.presence & place.bit) != 0, plane.*values);
            stale = stale || status == KHAOZ_ERROR_STALE_HANDLE;
            invalid = invalid || status == KHAOZ_ERROR_INVALID_ARGUMENT;
        });
    }
    if (invalid)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return stale ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
