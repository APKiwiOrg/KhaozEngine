#include "water_cell_storage.hpp"

#include <tuple>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint64_t text_row = 64;
constexpr std::uint64_t boundary_row = 80;
constexpr std::uint64_t fragment_row = 80;

static_assert(sizeof(water_resource_cell) <= water_cell_storage::cell_bytes);
static_assert(sizeof(water_cell_region) <= water_cell_storage::region_bytes);
static_assert(sizeof(surface_triangle) <= water_cell_storage::triangle_bytes);

} // namespace

bool water_cell_storage::boundary_less::operator()(const water_cell_boundary& left,
                                                   const water_cell_boundary& right) const noexcept {
    return std::tie(left.owner, left.role, left.semantic_digest) <
           std::tie(right.owner, right.role, right.semantic_digest);
}

bool water_cell_storage::fragment_less::operator()(const water_cell_fragment& left,
                                                   const water_cell_fragment& right) const noexcept {
    return (*this)(left, right.id);
}

bool water_cell_storage::fragment_less::operator()(const water_cell_fragment& left,
                                                   std::string_view right) const noexcept {
    return ordinal_compare(left.id, right) < 0;
}

bool water_cell_storage::fragment_less::operator()(std::string_view left,
                                                   const water_cell_fragment& right) const noexcept {
    return ordinal_compare(left, right.id) < 0;
}

std::string_view water_cell_storage::text(std::string_view value, scene_acquisition_admission::workspace& work) {
    if (value.empty())
        return {};
    if (const auto found = texts_.find(value); found != texts_.end())
        return *found;
    work.reserve(text_row + value.size());
    return *texts_.emplace(value).first;
}

const water_cell_boundary* water_cell_storage::boundary(const membership_boundary_identity& value,
                                                        scene_acquisition_admission::workspace& work) {
    const water_cell_boundary key{value.owner, value.role, value.digest};
    if (const auto found = boundaries_.find(key); found != boundaries_.end())
        return &*found;
    work.reserve(boundary_row);
    return &*boundaries_
                 .emplace(
                     water_cell_boundary{text(value.owner, work), text(value.role, work), text(value.digest, work)})
                 .first;
}

const water_cell_fragment* water_cell_storage::fragment(const water_region_fragment& value,
                                                        scene_acquisition_admission::workspace& work) {
    if (const auto found = fragments_.find(std::string_view(value.id)); found != fragments_.end())
        return &*found;
    work.reserve(fragment_row);
    return &*fragments_
                 .emplace(water_cell_fragment{text(value.id, work), text(value.space, work),
                                              boundary(value.lower, work), boundary(value.upper, work)})
                 .first;
}

std::uint64_t water_cell_storage::inventory() const noexcept {
    auto bytes = boundary_row * boundaries_.size() + fragment_row * fragments_.size();
    for (const auto& row : texts_)
        bytes += text_row + row.size();
    return bytes;
}

std::uint64_t water_cell_inventory(const water_resource_cell& cell) noexcept {
    auto bytes = water_cell_storage::cell_bytes + water_cell_storage::region_bytes * cell.regions.capacity();
    for (const auto& region : cell.regions)
        bytes += water_cell_storage::triangle_bytes * region.triangles.capacity();
    return bytes;
}

} // namespace khaoz::worlddata::map
