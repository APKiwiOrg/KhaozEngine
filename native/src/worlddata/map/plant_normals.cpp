#include "plant_normals.hpp"

#include "plant_paint.hpp"
#include "space_geometry.hpp"

#include "worlddata/tiles/vector_math.hpp"

namespace khaoz::worlddata::map {
namespace {

struct vertex {
    float x;
    float z;
    float height;
    float3 normal;
};

float3 normal_or_up(const fp::FpScope& scope, const float3& value) noexcept {
    return tiles::dot(scope, value, value) > 1e-12F ? tiles::normalize(scope, value) : float3{0.0F, 1.0F, 0.0F};
}

vertex corner(lattice_point point, const plant_cell_corners& c) noexcept {
    switch (point) {
    case lattice_point::se:
        return {1.0F, 0.0F, c.se, c.se_normal};
    case lattice_point::nw:
        return {0.0F, 1.0F, c.nw, c.nw_normal};
    case lattice_point::ne:
        return {1.0F, 1.0F, c.ne, c.ne_normal};
    default:
        return {0.0F, 0.0F, c.sw, c.sw_normal};
    }
}

vertex at(const fp::FpScope& scope, lattice_point point, const plant_cell_corners& corners) noexcept {
    const auto [first, second] = ends(point);
    const auto a = corner(first, corners);
    if (first == second)
        return a;
    const auto b = corner(second, corners);
    const float3 sum{a.normal.x + b.normal.x, a.normal.y + b.normal.y, a.normal.z + b.normal.z};
    return {(a.x + b.x) * 0.5F, (a.z + b.z) * 0.5F, (a.height + b.height) * 0.5F, normal_or_up(scope, sum)};
}

} // namespace

std::optional<plant_exact_rect> plant_acquired(const space_scope& scope) noexcept {
    const auto place = [](float local, std::int16_t frame, exact_value& out) {
        exact_value offset, value;
        return exact_value::make(std::int64_t{frame} * 128, 1, offset) == exact_status::ok &&
               exact_value::from_single(local, value) == exact_status::ok && value.add(offset, out) == exact_status::ok;
    };
    plant_exact_rect result;
    if (!place(scope.minimum.x, scope.frame.x, result.minimum.x) ||
        !place(scope.minimum.z, scope.frame.z, result.minimum.z) ||
        !place(scope.maximum.x, scope.frame.x, result.maximum.x) ||
        !place(scope.maximum.z, scope.frame.z, result.maximum.z))
        return std::nullopt;
    return result;
}

std::optional<float> plant_metres(const ground_frame& frame, std::int32_t units) noexcept {
    const auto unit = frame.lattice.height_unit_metres;
    if (unit.numerator == 1 && unit.denominator == 100)
        return static_cast<float>(units) * 0.01F;
    exact_value height, metres;
    if (exact_value::make(units, 1, height) != exact_status::ok ||
        frame_metres(frame, height, metres) != exact_status::ok)
        return std::nullopt;
    return metres.to_single();
}

plant_lattice::plant_lattice(const map_effective_view& view, const effective_surface& surface, float boundary_height)
    : view_(&view), surface_(&surface), pose_(pose_for(surface.pose)), boundary_(boundary_height) {
    const auto unit = surface.ground.frame.lattice.cell_unit_metres;
    exact_value size;
    if (exact_value::make(unit.numerator, unit.denominator, size) == exact_status::ok)
        span_ = 2.0F * size.to_single();
    else
        error_ = plant_status::not_representable;
}

void plant_lattice::prepare_patch(std::span<const std::uint64_t> vertices, lattice_cell origin) {
    vertex_origin_ = origin;
    vertices_ = plant_slot_index(vertices);
    normals_.assign(vertices_.count(), std::nullopt);
}

std::optional<float3> plant_lattice::normal(const fp::FpScope& scope, std::int64_t x, std::int64_t z) {
    const auto slot = static_cast<std::size_t>((z - vertex_origin_.z) * (slot_cells_per_side + 1) +
                                               (x - vertex_origin_.x));
    const auto vertex = vertices_.find(slot);
    if (!vertex) {
        error_ = plant_status::not_representable;
        return std::nullopt;
    }
    auto& kept = normals_[*vertex];
    if (kept)
        return kept;
    const auto east = height(scope, x + 1, z);
    if (!east)
        return std::nullopt;
    const auto west = height(scope, x - 1, z);
    if (!west)
        return std::nullopt;
    const auto north = height(scope, x, z + 1);
    if (!north)
        return std::nullopt;
    const auto south = height(scope, x, z - 1);
    if (!south)
        return std::nullopt;
    const float hx = *east - *west, hz = *north - *south;
    // Lattice z runs against world z on a negative row direction, so the world gradient changes its sign.
    const bool flipped = surface_->ground.frame.lattice.rows == row_direction::negative_z;
    kept = tiles::normalize(scope, {-hx / span_, 1.0F, flipped ? hz / span_ : -hz / span_});
    return kept;
}

std::optional<float> plant_lattice::height(const fp::FpScope& scope, std::int64_t x, std::int64_t z) {
    for (const auto& [cell_x, cell_z] : {std::pair{x, z}, {x - 1, z}, {x, z - 1}, {x - 1, z - 1}}) {
        const auto slot_x = floor_slot(cell_x), slot_z = floor_slot(cell_z);
        const auto found = patch(scope, slot_x, slot_z, {x, z, 1});
        if (!found)
            return std::nullopt;
        if (*found == nullptr)
            continue;
        const auto& data = (*found)->data();
        const auto local_x = x - slot_x * slot_cells_per_side - data.rectangle.min_x;
        const auto local_z = z - slot_z * slot_cells_per_side - data.rectangle.min_z;
        if (local_x < 0 || local_x > data.rectangle.width || local_z < 0 || local_z > data.rectangle.depth)
            continue;
        const auto metres = plant_metres(surface_->ground.frame, corner_height(data, static_cast<std::int32_t>(local_x),
                                                                               static_cast<std::int32_t>(local_z)));
        if (!metres)
            error_ = plant_status::not_representable;
        return metres;
    }
    return boundary_;
}

std::optional<const surface_patch*> plant_lattice::patch(const fp::FpScope& scope, std::int64_t slot_x,
                                                         std::int64_t slot_z, const lattice_address& corner) {
    const auto slot = std::pair{slot_x, slot_z};
    const auto known = slots_.find(slot);
    if (known != slots_.end())
        return known->second;
    const patch_key_view key{surface_->ground.id, slot_x, slot_z};
    const auto found = view_->patch(key);
    const surface_patch* payload = nullptr;
    if (found.status == surface_patch_status::present || found.status == surface_patch_status::known_empty)
        payload = found.payload;
    else if (view_->read(key) != nullptr || view_->status != space_acquire_status::complete ||
             !in_scope(scope, corner)) {
        if (error_ == plant_status::complete)
            error_ = plant_status::unavailable;
        return std::nullopt;
    }
    // A complete acquisition reads every patch of its scope, so an unread slot with a corner in it has none.
    slots_.emplace(slot, payload);
    return payload;
}

bool plant_lattice::in_scope(const fp::FpScope& scope, const lattice_address& corner) {
    const auto acquired = plant_acquired(view_->scope);
    const auto found = surface_vertex(scope, surface_->ground.frame, pose_ptr(pose_), corner);
    if (const auto* error = std::get_if<refusal>(&found)) {
        error_ = plant_status_of(*error);
        return false;
    }
    const auto* world = std::get_if<exact_xz>(&found);
    if (!acquired || world == nullptr) {
        error_ = plant_status::not_representable;
        return false;
    }
    return world->x >= acquired->minimum.x && world->x <= acquired->maximum.x && world->z >= acquired->minimum.z &&
           world->z <= acquired->maximum.z;
}

std::optional<plant_ground_point> plant_ground_at(const fp::FpScope& scope, const plant_cell_corners& corners,
                                                  const surface_cell& cell, bool split, float fx, float fz) noexcept {
    cell_triangles triangles{};
    const auto full = std::uint8_t{0};
    const auto count = triangulate(cell.overlay == 0 ? full : cell.cut, cell.rotation, split, triangles);
    for (std::size_t i = 0; i < count; ++i) {
        const auto a = at(scope, triangles[i].a, corners), b = at(scope, triangles[i].b, corners),
                   c = at(scope, triangles[i].c, corners);
        const float denominator = ((b.z - c.z) * (a.x - c.x)) + ((c.x - b.x) * (a.z - c.z));
        const float wa = (((b.z - c.z) * (fx - c.x)) + ((c.x - b.x) * (fz - c.z))) / denominator;
        const float wb = (((c.z - a.z) * (fx - c.x)) + ((a.x - c.x) * (fz - c.z))) / denominator;
        const float wc = 1.0F - wa - wb;
        if (!(wa >= -1e-5F && wb >= -1e-5F && wc >= -1e-5F))
            continue;
        const float3 blend{a.normal.x * wa + b.normal.x * wb + c.normal.x * wc,
                           a.normal.y * wa + b.normal.y * wb + c.normal.y * wc,
                           a.normal.z * wa + b.normal.z * wb + c.normal.z * wc};
        return plant_ground_point{a.height * wa + b.height * wb + c.height * wc, normal_or_up(scope, blend),
                                  static_cast<std::uint8_t>(i)};
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
