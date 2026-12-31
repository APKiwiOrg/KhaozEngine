#include "plant_chunk_summary.hpp"

#include "flat_array_digest.hpp"
#include "managed_order.hpp"
#include "map_text.hpp"
#include "plant_row_bounds.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

bool finite(float3 value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

bool affine(const tiles::world_matrix& transform) noexcept {
    for (const auto& row : transform.rows)
        for (const auto value : row)
            if (!std::isfinite(value))
                return false;
    return transform.rows[0][3] == 0 && transform.rows[1][3] == 0 && transform.rows[2][3] == 0 &&
           transform.rows[3][3] == 1;
}

std::optional<std::int64_t> anchor_of(float lowest) noexcept {
    // The first double past the range is exact, the last one inside it is not.
    constexpr double past = 9'223'372'036'854'775'808.0;
    const auto floor = std::floor(static_cast<double>(lowest));
    if (floor < -past || floor >= past)
        return std::nullopt;
    return static_cast<std::int64_t>(floor);
}

/// The extent of every model of the chunk, in the order of its table.
std::optional<std::vector<const plant_model_extent*>> extents_of(const std::vector<std::string>& models,
                                                                 std::span<const plant_model_extent> extents) {
    std::vector<const plant_model_extent*> sorted;
    sorted.reserve(extents.size());
    for (const auto& extent : extents) {
        if (blank(extent.asset_id) || !valid_plant_extent(extent))
            return std::nullopt;
        sorted.push_back(&extent);
    }
    const auto by_id = [](const plant_model_extent* extent) { return extent->asset_id; };
    std::ranges::sort(sorted, {}, by_id);
    if (std::ranges::adjacent_find(sorted, {}, by_id) != sorted.end())
        return std::nullopt;
    std::vector<const plant_model_extent*> found;
    found.reserve(models.size());
    for (const auto& model : models) {
        const auto at = std::ranges::lower_bound(sorted, std::string_view(model), {}, by_id);
        found.push_back(at != sorted.end() && (*at)->asset_id == model ? *at : nullptr);
    }
    return found;
}

plant_chunk_summary_result summarize(const fp::FpScope& scope, const plant_columns& columns, std::string_view layer,
                                     foliage::coord key, std::span<const plant_model_extent> extents,
                                     fp::runtime_math math) {
    const auto models = extents_of(columns.models, extents);
    if (!models)
        return {plant_status::invalid};
    const auto rows = columns.transforms.size();
    if (rows == 0)
        return {};
    plant_chunk_summary summary;
    summary.ranges.reserve((rows + plant_range_rows - 1) / plant_range_rows);
    for (std::size_t row = 0; row < rows; ++row) {
        const auto& transform = columns.transforms[row];
        const auto* extent = (*models)[static_cast<std::size_t>(columns.model_indices[row])];
        if (extent == nullptr || !affine(transform))
            return {plant_status::invalid};
        const auto& position = columns.positions[row];
        if (row % plant_range_rows == 0) {
            constexpr auto far = std::numeric_limits<float>::infinity();
            summary.ranges.push_back({far, far, -far, -far});
        }
        auto& range = summary.ranges.back();
        range = {managed_min(range.min_x, position.x), managed_min(range.min_z, position.z),
                 managed_max(range.max_x, position.x), managed_max(range.max_z, position.z)};
    }
    const auto bounds = plant_row_bounds(scope, {columns.transforms, columns.model_indices, *models},
                                         render::animation::lanes::form_for(math.fused_steps));
    if (!bounds)
        return {plant_status::invalid};
    summary.bounds = *bounds;
    const auto anchor = plant_rows_anchor(columns.transforms);
    if (!anchor)
        return {plant_status::not_representable};
    summary.anchor = *anchor;

    const auto name = plant_chunk_name(layer, key);
    summary.digest = plant_rows_digest({name, false, summary.anchor}, columns);
    return {plant_status::complete, std::move(summary)};
}

} // namespace

bool valid_plant_extent(const plant_model_extent& extent) noexcept {
    const auto &low = extent.minimum, &high = extent.maximum;
    return std::isfinite(extent.units_to_metres) && extent.units_to_metres > 0 &&
           std::isfinite(extent.motion_padding) && extent.motion_padding >= 0 && finite(low) && finite(high) &&
           low.x <= high.x && low.y <= high.y && low.z <= high.z;
}

std::string plant_chunk_name(std::string_view layer, foliage::coord key) {
    std::string name(layer);
    name.append("/").append(std::to_string(key.x)).append("/").append(std::to_string(key.z));
    return name;
}

std::string plant_rows_digest(const plant_rows_owner& owner, const plant_columns& columns) {
    flat_array_digest digest;
    digest.quoted("kemap/native-foliage-rows/3");
    digest.quoted(owner.name);
    digest.literal(owner.placement ? "true" : "false");
    digest.integer(owner.placement ? 1 : 0);
    for (const auto axis : {owner.anchor.x, owner.anchor.y, owner.anchor.z})
        digest.integer(axis);
    for (const auto& model : columns.models)
        digest.quoted(model);
    for (std::size_t row = 0; row < columns.transforms.size(); ++row) {
        for (const auto& matrix_row : columns.transforms[row].rows)
            for (const auto value : matrix_row)
                digest.bits(value);
        digest.bits(columns.ranks[row]);
        digest.integer(columns.model_indices[row]);
    }
    return digest.finish();
}

std::optional<plant_anchor> plant_rows_anchor(std::span<const tiles::world_matrix> rows) noexcept {
    if (rows.empty())
        return plant_anchor{};
    auto lowest = rows.front().rows[3];
    for (const auto& row : rows)
        for (std::size_t axis = 0; axis < 3; ++axis)
            lowest[axis] = std::min(lowest[axis], row.rows[3][axis]);
    const auto x = anchor_of(lowest[0]), y = anchor_of(lowest[1]), z = anchor_of(lowest[2]);
    return x && y && z ? std::optional(plant_anchor{*x, *y, *z}) : std::nullopt;
}

plant_chunk_summary_result summarize_plant_chunk(const plant_columns& columns, std::string_view layer,
                                                 foliage::coord key, std::span<const plant_model_extent> extents,
                                                 fp::runtime_math math) noexcept {
    try {
        const fp::FpScope scope;
        return summarize(scope, columns, layer, key, extents, math);
    } catch (const std::bad_alloc&) {
        return {plant_status::capacity_exceeded};
    } catch (const std::length_error&) {
        return {plant_status::capacity_exceeded};
    }
}

} // namespace khaoz::worlddata::map
