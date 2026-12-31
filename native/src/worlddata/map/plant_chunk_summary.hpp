#pragma once

#include "scene_plant_chunk.hpp"

#include "common/matrix_inverse.hpp"

#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// MapFoliageModelExtent: the bounds of an asset before units and instance transforms.
struct plant_model_extent {
    std::string_view asset_id;
    float3 minimum;
    float3 maximum;
    float units_to_metres{};
    float motion_padding{};
};

struct plant_anchor {
    std::int64_t x{};
    std::int64_t y{};
    std::int64_t z{};
};

struct plant_box {
    double min_x{};
    double min_y{};
    double min_z{};
    double max_x{};
    double max_y{};
    double max_z{};
};

/// The ground rectangle of up to 128 rows in their order, as GroundCoverBatch keeps it.
struct plant_row_range {
    float min_x{};
    float min_z{};
    float max_x{};
    float max_z{};
};

struct plant_chunk_summary {
    plant_anchor anchor{};
    plant_box bounds{};
    std::vector<plant_row_range> ranges{};
    std::string digest{};
};

/// A chunk without plants has no summary, as it has no group.
struct plant_chunk_summary_result {
    plant_status status = plant_status::complete;
    std::optional<plant_chunk_summary> summary{};
};

inline constexpr std::size_t plant_range_rows = 128;

[[nodiscard]] bool valid_plant_extent(const plant_model_extent& extent) noexcept;

/// The name of a generated chunk among the ids of the placements.
[[nodiscard]] std::string plant_chunk_name(std::string_view layer, foliage::coord key);

/// Whose rows a digest covers. The matrices of a placement count from its anchor.
struct plant_rows_owner {
    std::string_view name;
    bool placement;
    plant_anchor anchor;
};

[[nodiscard]] std::string plant_rows_digest(const plant_rows_owner& owner, const plant_columns& columns);

/// The whole metres at or below the lowest translation on each axis, or none past the range of the anchor.
[[nodiscard]] std::optional<plant_anchor> plant_rows_anchor(std::span<const tiles::world_matrix> rows) noexcept;

/// What NativeMapFoliage.Group and MapFoliageRenderHandoff derive from the rows of one generated chunk.
[[nodiscard]] plant_chunk_summary_result summarize_plant_chunk(const plant_columns& columns, std::string_view layer,
                                                               foliage::coord key,
                                                               std::span<const plant_model_extent> extents,
                                                               fp::runtime_math math) noexcept;

} // namespace khaoz::worlddata::map
