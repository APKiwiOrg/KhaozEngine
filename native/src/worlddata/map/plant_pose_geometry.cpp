#include "plant_pose_geometry.hpp"

#include "plant_paint.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

std::int64_t tile_floor(float value) noexcept {
    constexpr auto low = std::numeric_limits<std::int64_t>::min(), high = std::numeric_limits<std::int64_t>::max();
    constexpr float edge = 0x1p63F;
    if (!(value > -edge))
        return low;
    if (value >= edge)
        return high;
    return static_cast<std::int64_t>(std::floor(value));
}

struct slot_extent {
    int min_x = 64;
    int min_z = 64;
    int max_x = -1;
    int max_z = -1;

    void add(std::int32_t slot) noexcept {
        const auto x = slot % 64, z = slot / 64;
        min_x = std::min(min_x, x);
        min_z = std::min(min_z, z);
        max_x = std::max(max_x, x);
        max_z = std::max(max_z, z);
    }

    [[nodiscard]] std::optional<lattice_rect> on(patch_key_view key) const noexcept {
        const auto first = demand_coordinates(key, min_z * 64 + min_x);
        const auto last = demand_coordinates(key, max_z * 64 + max_x);
        constexpr auto limit = std::numeric_limits<std::int64_t>::max();
        if (!first || !last || max_x < 0 || last->x == limit || last->z == limit)
            return std::nullopt;
        return lattice_rect{first->x, first->z, last->x + 1, last->z + 1};
    }
};

} // namespace

bool plant_read_reach::include(const fp::FpScope& scope, const effective_surface& surface) noexcept {
    const auto unit = surface.ground.frame.lattice.cell_unit_metres;
    exact_value size;
    if (exact_value::make(unit.numerator, unit.denominator, size) != exact_status::ok)
        return false;
    const auto scale = surface.pose ? surface.pose->scale : 1.0;
    const auto cell_size = size.to_double(scope) * scale;
    const bool yawed = surface.pose && surface.pose->yaw_radians != 0;
    centre_ = std::max(centre_, (yawed ? 0.71 : 0.5) * cell_size);
    neighbour_ = std::max(neighbour_, (yawed ? 1.6 : 1.5) * cell_size);
    return true;
}

plant_grid_coordinates::plant_grid_coordinates(const fp::FpScope& scope, const effective_surface& surface,
                                               float unit) noexcept
    : frame_(surface.ground.frame), unit_(unit), pose_(pose_for(surface.pose)) {
    if (pose_) {
        const auto [sine, cosine] = yaw_sin_cos(scope, pose_->transform().yaw_radians);
        sine_ = sine;
        cosine_ = cosine;
    }
}

plant_tile_location plant_grid_coordinates::locate(float_xz world) const noexcept {
    const auto [x, z] = world;
    const bool negative = frame_.lattice.rows == row_direction::negative_z;
    float tx, tz;
    if (pose_) {
        const auto& p = pose_->transform();
        const double dx = static_cast<double>(x) - p.x, dz = static_cast<double>(z) - p.z;
        const double lx = (cosine_ * dx - sine_ * dz) / p.scale;
        const double lz = (sine_ * dx + cosine_ * dz) / p.scale;
        tx = static_cast<float>(lx / static_cast<double>(unit_));
        tz = static_cast<float>((negative ? -lz : lz) / static_cast<double>(unit_));
    } else {
        tx = x / unit_;
        tz = (negative ? -z : z) / unit_;
    }
    return {tile_floor(tx), tile_floor(tz), tx, tz};
}

std::variant<float_xz, plant_status> plant_grid_coordinates::centre(const fp::FpScope& scope, lattice_cell cell) const {
    const auto x = signed_product(cell.x, 2) + int128{1};
    const auto z = signed_product(cell.z, 2) + int128{1};
    exact_xz local;
    if (!fits_int64(x) || !fits_int64(z) ||
        frame_world(frame_, {low_int64(x), low_int64(z), 2}, local) != exact_status::ok)
        return plant_status::not_representable;
    if (pose_) {
        const auto answer = pose_->point(scope, {local.x, {}, local.z});
        if (const auto* error = std::get_if<refusal>(&answer))
            return plant_point_transform_status(*error);
        const auto* placed = prepared_geometry_value(answer);
        if (placed == nullptr)
            return plant_status::not_representable;
        local = horizontal(*placed);
    }
    return float_xz{local.x.to_single(), local.z.to_single()};
}

float plant_grid_coordinates::world_cell_size() const noexcept {
    return unit_ * (pose_ ? static_cast<float>(pose_->transform().scale) : 1.0F);
}

std::optional<membership_rect> plant_pose_bounds::corners(lattice_rect cells) const noexcept {
    const std::array<lattice_address, 4> addresses{{{cells.min_x, cells.min_z, 1},
                                                    {cells.min_x, cells.max_z, 1},
                                                    {cells.max_x, cells.min_z, 1},
                                                    {cells.max_x, cells.max_z, 1}}};
    std::array<exact_xz, 4> vertices;
    for (std::size_t i = 0; i < addresses.size(); ++i) {
        const auto found = surface_vertex(scope_, frame_, pose_, addresses[i]);
        const auto* point = std::get_if<exact_xz>(&found);
        if (point == nullptr)
            return std::nullopt;
        vertices[i] = *point;
    }
    return polygon_extent(vertices);
}

std::optional<membership_rect> plant_pose_bounds::certified(lattice_rect cells) const noexcept {
    constexpr int128 limit{static_cast<std::int64_t>(std::uint64_t{1} << 53U)};
    for (const auto index : {cells.min_x, cells.min_z, cells.max_x, cells.max_z}) {
        const auto scaled = signed_product(index, frame_.lattice.cell_unit_metres.numerator);
        if (scaled < -limit || scaled > limit)
            return std::nullopt;
    }
    return corners(cells);
}

std::optional<membership_rect> plant_pose_bounds::slots(patch_key_view key,
                                                        std::span<const std::int32_t> cells) const noexcept {
    slot_extent extent;
    for (const auto slot : cells)
        extent.add(slot);
    const auto bounds = extent.on(key);
    return bounds ? certified(*bounds) : std::nullopt;
}

std::optional<membership_rect> plant_pose_bounds::physical(const ground_shape_view& shape) const noexcept {
    slot_extent extent;
    for (const auto& face : shape.faces)
        extent.add(face.slot_cell);
    const auto bounds = extent.on(shape.key);
    return bounds ? certified(*bounds) : std::nullopt;
}

std::optional<membership_rect> plant_pose_bounds::room(const water_domain& domain) const noexcept {
    std::optional<membership_rect> bounds;
    const auto include = [&](membership_rect box) {
        if (bounds)
            bounds = membership_rect{
                {std::min(bounds->minimum.x, box.minimum.x), std::min(bounds->minimum.z, box.minimum.z)},
                {std::max(bounds->maximum.x, box.maximum.x), std::max(bounds->maximum.z, box.maximum.z)}};
        else
            bounds = box;
    };
    for (const auto& rect : domain.rects) {
        const auto bounds_of_rect = corners({rect.min_x, rect.min_z, rect.max_x, rect.max_z});
        if (!bounds_of_rect)
            return std::nullopt;
        include(*bounds_of_rect);
    }
    for (const auto ring : domain.rings)
        for (const auto address : ring) {
            const auto found = surface_vertex(scope_, frame_, pose_, address);
            const auto* point = std::get_if<exact_xz>(&found);
            if (point == nullptr)
                return std::nullopt;
            include({*point, *point});
        }
    return bounds;
}

void plant_bounds_index::build(std::vector<membership_rect> boxes) {
    if (boxes.empty())
        return;
    nodes_.reserve(boxes.size() + boxes.size() - 1);
    add(boxes);
}

void plant_bounds_index::add(std::span<membership_rect> boxes) {
    auto extent = boxes.front();
    for (const auto& box : boxes.subspan(1)) {
        extent.minimum.x = std::min(extent.minimum.x, box.minimum.x);
        extent.minimum.z = std::min(extent.minimum.z, box.minimum.z);
        extent.maximum.x = std::max(extent.maximum.x, box.maximum.x);
        extent.maximum.z = std::max(extent.maximum.z, box.maximum.z);
    }
    const auto at = nodes_.size();
    nodes_.push_back({extent, 0});
    if (boxes.size() < 2)
        return;
    exact_value width, depth;
    const bool horizontal = extent.maximum.x.subtract(extent.minimum.x, width) == exact_status::ok &&
                            extent.maximum.z.subtract(extent.minimum.z, depth) == exact_status::ok && width >= depth;
    const auto middle = boxes.size() / 2;
    std::ranges::nth_element(boxes, boxes.begin() + static_cast<std::ptrdiff_t>(middle), {},
                             [&](const auto& box) { return horizontal ? box.minimum.x : box.minimum.z; });
    add(boxes.first(middle));
    nodes_[at].right = nodes_.size();
    add(boxes.subspan(middle));
}

bool plant_bounds_index::touches(std::size_t at, const membership_rect& area) const noexcept {
    const auto& row = nodes_[at];
    return row.bounds.touches(area) && (row.right == 0 || touches(at + 1, area) || touches(row.right, area));
}

bool plant_bounds_index::touches(membership_rect area) const noexcept { return !nodes_.empty() && touches(0, area); }

} // namespace khaoz::worlddata::map
