#include "water_query.hpp"

namespace khaoz::worlddata::map {

void* water_query_limbs::do_allocate(std::size_t bytes, std::size_t alignment) {
    if (work_)
        work_->reserve(bytes);
    try {
        auto* address = std::pmr::new_delete_resource()->allocate(bytes, alignment);
        bytes_ += bytes;
        return address;
    } catch (const std::bad_alloc&) {
        if (work_)
            work_->release(bytes);
        throw;
    }
}

void water_query_limbs::do_deallocate(void* address, std::size_t bytes, std::size_t alignment) {
    std::pmr::new_delete_resource()->deallocate(address, bytes, alignment);
    bytes_ -= bytes;
    if (work_)
        work_->release(bytes);
}

std::uint64_t water_query_entry::compiled_inventory() const noexcept {
    if (!effective)
        return 0;
    auto bytes = sizeof(compiled) + effective->digest.size() +
                 (limbs ? sizeof(water_query_limbs) + limbs->bytes() : 0U) +
                 (exact ? sizeof(water_exact_storage) : 0U) + (effective->domain ? effective->domain->inventory() : 0U);
    for (const auto& [id, group] : fragments) {
        bytes += 64U + sizeof(fragment) + id.size() + sizeof(water_polygon) * group.parts.capacity() +
                 sizeof(region) * group.regions.capacity() + sizeof(contour) * group.contours.capacity();
        for (const auto& part : group.parts)
            bytes += sizeof(wide_xz) * part.capacity();
        for (const auto& row : group.regions) {
            bytes +=
                sizeof(surface_triangle) * row.triangles.capacity() + sizeof(water_polygon) * row.semantic.capacity();
            for (const auto& polygon : row.semantic)
                bytes += sizeof(wide_xz) * polygon.capacity();
        }
    }
    return bytes;
}

std::uint64_t water_query_entry::index_inventory() const noexcept {
    return pieces ? sizeof(water_query_candidates) + pieces->inventory() : 0U;
}

std::uint64_t water_query::excluded_inventory() const noexcept {
    auto bytes = sizeof(water_query) + sizeof(water_query_entry) * bodies_.capacity() + digest_.size();
    for (const auto& entry : bodies_)
        bytes += entry.detail.size() + (entry.domain ? entry.domain->inventory() : 0U);
    return bytes;
}

std::uint64_t water_query::inventory() const noexcept {
    auto bytes = excluded_inventory() + sizeof(cover) * covers_.capacity() + incomplete_.inventory();
    for (const auto& entry : bodies_)
        bytes += entry.compiled_inventory() + entry.index_inventory();
    for (const auto& [key, index] : spatial_) {
        static_cast<void>(key);
        bytes += 64U + sizeof(water_query_candidates) + index.inventory();
    }
    return bytes;
}

} // namespace khaoz::worlddata::map
