#include "water_query.hpp"

#include "water_query_bytes.hpp"

#include <type_traits>

namespace khaoz::worlddata::map {
namespace charge = water_query_bytes;

static_assert(!charge::release_container_layout || sizeof(water_query) <= charge::query);
static_assert(!charge::release_container_layout || sizeof(water_query_entry) <= charge::entry);
static_assert(!charge::release_container_layout || sizeof(water_query_entry::compiled) <= charge::compiled);
static_assert(!charge::release_container_layout || sizeof(water_query_entry::fragment) <= charge::fragment);
static_assert(!charge::release_container_layout || sizeof(water_query_entry::region) <= charge::region);
static_assert(!charge::release_container_layout || sizeof(water_query_entry::contour) <= charge::contour);
static_assert(!charge::release_container_layout || sizeof(water_query_candidates) <= charge::index);
static_assert(!charge::release_container_layout || sizeof(water_polygon) <= charge::polygon);
static_assert(!charge::release_container_layout || sizeof(std::string) <= charge::text);
static_assert(std::is_nothrow_move_constructible_v<water_query>);
static_assert(sizeof(wide_xz) <= charge::wide_point);
static_assert(sizeof(surface_triangle) <= charge::triangle);
static_assert(sizeof(std::uint64_t) == charge::limb);
static_assert(charge::digest_text == charge::text_payload(64));

std::uint64_t water_query_entry::compiled_inventory() const noexcept {
    if (!effective)
        return 0;
    auto bytes = charge::compiled + charge::digest_text + charge::limb * limb_count +
                 (effective->domain ? effective->domain->inventory() : 0U);
    bytes += (charge::fragment + charge::digest_text) * fragments.size();
    for (const auto& group : fragments) {
        bytes += charge::polygon * group.parts.size() + charge::region * group.regions.size() +
                 charge::contour * group.contours.size();
        for (const auto& part : group.parts)
            bytes += charge::wide_point * part.size();
        for (const auto& region_row : group.regions) {
            bytes += charge::triangle * region_row.triangles.size() + charge::polygon * region_row.semantic.size();
            for (const auto& polygon : region_row.semantic)
                bytes += charge::wide_point * polygon.size();
        }
    }
    return bytes;
}

std::uint64_t water_query_entry::index_inventory() const noexcept {
    return pieces ? charge::index + pieces->inventory() : 0U;
}

std::uint64_t water_query::excluded_inventory() const noexcept {
    auto bytes = charge::query + charge::entry * bodies_.size() + charge::digest_text;
    for (const auto& entry : bodies_)
        bytes += charge::text_payload(entry.detail.size()) + (entry.domain ? entry.domain->inventory() : 0U);
    return bytes;
}

std::uint64_t water_query::inventory() const noexcept {
    auto bytes = excluded_inventory() + charge::cover * covers_.size() + incomplete_.inventory();
    for (const auto& entry : bodies_)
        bytes += entry.compiled_inventory() + entry.index_inventory();
    static_assert(!charge::release_container_layout || sizeof(spatial_index) <= charge::spatial_index);
    bytes += charge::spatial_index * spatial_.size();
    for (const auto& row : spatial_)
        bytes += row.candidates.inventory();
    return bytes;
}

} // namespace khaoz::worlddata::map
