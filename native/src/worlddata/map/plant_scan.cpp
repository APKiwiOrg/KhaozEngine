#include "plant_scan.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

bool lattice_index(double value) noexcept {
    return value >= std::numeric_limits<std::int32_t>::min() && value <= std::numeric_limits<std::int32_t>::max();
}

} // namespace

std::variant<plant_scan, plant_status> plant_scan::of(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                                      std::optional<plant_rect> area) noexcept {
    const auto rectangle = plant_chunk_rectangle(scope, chunk);
    if (!rectangle)
        return plant_status::not_representable;
    const auto spacing = chunk.layer->spacing;
    plant_rect clip = *rectangle;
    if (area) {
        clip = {std::max(clip.min_x, area->min_x), std::max(clip.min_z, area->min_z), std::min(clip.max_x, area->max_x),
                std::min(clip.max_z, area->max_z)};
        if (clip.min_x >= clip.max_x || clip.min_z >= clip.max_z)
            return plant_scan(chunk, clip);
    }

    const auto min_x = std::floor(static_cast<double>(clip.min_x / spacing - 0.5F));
    const auto min_z = std::floor(static_cast<double>(clip.min_z / spacing - 0.5F));
    const auto max_x = std::ceil(static_cast<double>(clip.max_x / spacing + 0.5F));
    const auto max_z = std::ceil(static_cast<double>(clip.max_z / spacing + 0.5F));
    if (!lattice_index(min_x) || !lattice_index(min_z) || !lattice_index(max_x) || !lattice_index(max_z))
        return plant_status::not_representable;

    plant_scan scan(chunk, clip);
    scan.min_x_ = static_cast<std::int64_t>(min_x);
    scan.max_x_ = static_cast<std::int64_t>(max_x);
    scan.max_z_ = static_cast<std::int64_t>(max_z);
    scan.x_ = scan.min_x_;
    scan.z_ = static_cast<std::int64_t>(min_z);
    // A rectangle is ordered, so both sides hold at least one address. Their product can leave 64 bits.
    const auto width = static_cast<std::uint64_t>(scan.max_x_ - scan.min_x_) + 1;
    const auto depth = static_cast<std::uint64_t>(scan.max_z_ - scan.z_) + 1;
    if (width > static_cast<std::uint64_t>(chunk.limits.candidates) / depth)
        return plant_status::capacity_exceeded;
    return scan;
}

bool plant_scan::next(const fp::FpScope& scope, plant_candidate& candidate) noexcept {
    if (x_ > max_x_ || z_ > max_z_)
        return false;
    candidate.at = terrain::make_cover_candidate(
        scope, {static_cast<std::int32_t>(x_), static_cast<std::int32_t>(z_), chunk_->layer->seed},
        chunk_->layer->spacing);
    const auto x = candidate.at.world_x, z = candidate.at.world_z;
    if (x < clip_.min_x || x >= clip_.max_x || z < clip_.min_z || z >= clip_.max_z)
        candidate.place = plant_candidate_place::clipped;
    else
        candidate.place = plant_on_raster(scope, *chunk_->layer, x, z) ? plant_candidate_place::on_raster
                                                                       : plant_candidate_place::off_raster;
    if (x_ == max_x_) {
        x_ = min_x_;
        ++z_;
    } else
        ++x_;
    return true;
}

} // namespace khaoz::worlddata::map
