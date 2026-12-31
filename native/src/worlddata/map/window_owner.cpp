#include "window_owner.hpp"

namespace khaoz::worlddata::map {

khaoz_status window_owner::share(std::uint32_t chunk,
                                 std::shared_ptr<const worlddata::plant_chunk_view>& view) noexcept {
    if (chunk >= chunk_count())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::scoped_lock lock(mutex_);
    const auto& rows = plants_->chunks[chunk];
    if (!rows)
        return KHAOZ_ERROR_STALE_HANDLE;
    view = std::shared_ptr<const worlddata::plant_chunk_view>(rows, &rows->view);
    return KHAOZ_OK;
}

khaoz_status window_owner::drop(std::uint32_t chunk) noexcept {
    if (chunk >= chunk_count())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    // The last share frees the rows, so it ends outside the lock.
    std::shared_ptr<const window_plant_chunk> ended;
    std::scoped_lock lock(mutex_);
    ended.swap(plants_->chunks[chunk]);
    return ended ? KHAOZ_OK : KHAOZ_ERROR_STALE_HANDLE;
}

} // namespace khaoz::worlddata::map
