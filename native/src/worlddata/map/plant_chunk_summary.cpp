#include "plant_chunk_summary.hpp"

#include "map_text.hpp"
#include "root_surfaces.hpp"

#include "../common/sha256.hpp"
#include "../json/js_escape.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// Utf8JsonWriter's indented form of one flat array, hashed as it grows.
class row_digest {
  public:
    row_digest() { text_.push_back('['); }

    void quoted(std::string_view value) {
        separate();
        text_.push_back('"');
        json::append_escaped(text_, value);
        text_.push_back('"');
    }

    void literal(std::string_view value) {
        separate();
        text_.append(value);
    }

    void integer(std::int64_t value) {
        std::array<char, 21> digits{};
        const auto end = std::to_chars(digits.data(), digits.data() + digits.size(), value).ptr;
        literal({digits.data(), end});
    }

    void bits(float value) { integer(std::bit_cast<std::int32_t>(value)); }

    [[nodiscard]] std::string finish() {
        text_.append("\n]");
        flush();
        return hex_text(hash_.digest());
    }

  private:
    void separate() {
        constexpr std::size_t flush_at = 4096;
        if (text_.size() >= flush_at)
            flush();
        if (!std::exchange(first_, false))
            text_.push_back(',');
        text_.append("\n  ");
    }

    void flush() {
        hash_.append(std::as_bytes(std::span(text_)));
        text_.clear();
    }

    sha256_stream hash_;
    std::string text_;
    bool first_ = true;
};

// Math.Min and Math.Max of the runtime, which order the two zeros. The callers pass no NaN.
template <typename Number> Number managed_min(Number left, Number right) noexcept {
    if (left != right)
        return left < right ? left : right;
    return std::signbit(left) ? left : right;
}

template <typename Number> Number managed_max(Number left, Number right) noexcept {
    if (left != right)
        return left > right ? left : right;
    return std::signbit(right) ? left : right;
}

void unite(plant_box& into, const plant_box& other) noexcept {
    into.min_x = managed_min(into.min_x, other.min_x);
    into.min_y = managed_min(into.min_y, other.min_y);
    into.min_z = managed_min(into.min_z, other.min_z);
    into.max_x = managed_max(into.max_x, other.max_x);
    into.max_y = managed_max(into.max_y, other.max_y);
    into.max_z = managed_max(into.max_z, other.max_z);
}

bool finite(float3 value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

bool valid(const plant_model_extent& extent) noexcept {
    const auto &low = extent.minimum, &high = extent.maximum;
    return std::isfinite(extent.units_to_metres) && extent.units_to_metres > 0 &&
           std::isfinite(extent.motion_padding) && extent.motion_padding >= 0 && finite(low) && finite(high) &&
           low.x <= high.x && low.y <= high.y && low.z <= high.z;
}

bool affine(const tiles::world_matrix& transform) noexcept {
    for (const auto& row : transform.rows)
        for (const auto value : row)
            if (!std::isfinite(value))
                return false;
    return transform.rows[0][3] == 0 && transform.rows[1][3] == 0 && transform.rows[2][3] == 0 &&
           transform.rows[3][3] == 1;
}

// Vector3.Transform: the three products add up in one or two roundings each, the translation is a plain sum.
float3 transformed(float3 point, const tiles::world_matrix& matrix, bool fused) noexcept {
    const auto& [x, y, z, translation] = matrix.rows;
    const auto step = [fused](float left, float right, float sum) {
        return fused ? std::fma(left, right, sum) : left * right + sum;
    };
    const auto along = [&](std::size_t axis) {
        return step(z[axis], point.z, step(y[axis], point.y, x[axis] * point.x)) + translation[axis];
    };
    return {along(0), along(1), along(2)};
}

std::optional<plant_box> row_bounds(const plant_model_extent& extent, const tiles::world_matrix& transform,
                                    bool fused) noexcept {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    plant_box box{infinity, infinity, infinity, -infinity, -infinity, -infinity};
    for (unsigned corner = 0; corner < 8; ++corner) {
        const float3 source{(corner & 1U) == 0 ? extent.minimum.x : extent.maximum.x,
                            (corner & 2U) == 0 ? extent.minimum.y : extent.maximum.y,
                            (corner & 4U) == 0 ? extent.minimum.z : extent.maximum.z};
        const float3 scaled{source.x * extent.units_to_metres, source.y * extent.units_to_metres,
                            source.z * extent.units_to_metres};
        const auto point = transformed(scaled, transform, fused);
        if (!finite(point))
            return std::nullopt;
        unite(box, {point.x, point.y, point.z, point.x, point.y, point.z});
    }
    const double padding = extent.motion_padding;
    return plant_box{box.min_x - padding, box.min_y - padding, box.min_z - padding,
                     box.max_x + padding, box.max_y + padding, box.max_z + padding};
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
        if (blank(extent.asset_id) || !valid(extent))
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

plant_chunk_summary_result summarize(const plant_columns& columns, std::string_view layer, foliage::coord key,
                                     std::span<const plant_model_extent> extents, fp::runtime_math math) {
    const auto models = extents_of(columns.models, extents);
    if (!models)
        return {plant_status::invalid};
    const auto rows = columns.transforms.size();
    if (rows == 0)
        return {};
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    plant_chunk_summary summary;
    summary.bounds = {infinity, infinity, infinity, -infinity, -infinity, -infinity};
    summary.ranges.reserve((rows + plant_range_rows - 1) / plant_range_rows);
    auto lowest = columns.transforms.front().rows[3];
    for (std::size_t row = 0; row < rows; ++row) {
        const auto& transform = columns.transforms[row];
        const auto* extent = (*models)[static_cast<std::size_t>(columns.model_indices[row])];
        if (extent == nullptr || !affine(transform))
            return {plant_status::invalid};
        const auto box = row_bounds(*extent, transform, math.fused_steps);
        if (!box)
            return {plant_status::invalid};
        unite(summary.bounds, *box);
        for (std::size_t axis = 0; axis < 3; ++axis)
            lowest[axis] = std::min(lowest[axis], transform.rows[3][axis]);
        const auto& position = columns.positions[row];
        if (row % plant_range_rows == 0) {
            constexpr auto far = std::numeric_limits<float>::infinity();
            summary.ranges.push_back({far, far, -far, -far});
        }
        auto& range = summary.ranges.back();
        range = {managed_min(range.min_x, position.x), managed_min(range.min_z, position.z),
                 managed_max(range.max_x, position.x), managed_max(range.max_z, position.z)};
    }
    const auto x = anchor_of(lowest[0]), y = anchor_of(lowest[1]), z = anchor_of(lowest[2]);
    if (!x || !y || !z)
        return {plant_status::not_representable};
    summary.anchor = {*x, *y, *z};

    std::string owner(layer);
    owner.append("/").append(std::to_string(key.x)).append("/").append(std::to_string(key.z));
    row_digest digest;
    digest.quoted("kemap/native-foliage-rows/3");
    digest.quoted(owner);
    digest.literal("false");
    digest.integer(0);
    for (const auto axis : {summary.anchor.x, summary.anchor.y, summary.anchor.z})
        digest.integer(axis);
    for (const auto& model : columns.models)
        digest.quoted(model);
    for (std::size_t row = 0; row < rows; ++row) {
        for (const auto& matrix_row : columns.transforms[row].rows)
            for (const auto value : matrix_row)
                digest.bits(value);
        digest.bits(columns.ranks[row]);
        digest.integer(columns.model_indices[row]);
    }
    summary.digest = digest.finish();
    return {plant_status::complete, std::move(summary)};
}

} // namespace

plant_chunk_summary_result summarize_plant_chunk(const plant_columns& columns, std::string_view layer,
                                                 foliage::coord key, std::span<const plant_model_extent> extents,
                                                 fp::runtime_math math) noexcept {
    try {
        const fp::FpScope scope;
        return summarize(columns, layer, key, extents, math);
    } catch (const std::bad_alloc&) {
        return {plant_status::capacity_exceeded};
    } catch (const std::length_error&) {
        return {plant_status::capacity_exceeded};
    }
}

} // namespace khaoz::worlddata::map
