#include "scene_bounds.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "water_block.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

scene_box scene_union(scene_box left, scene_box right) noexcept {
    return {std::min(left.min_x, right.min_x), std::min(left.min_y, right.min_y), std::min(left.min_z, right.min_z),
            std::max(left.max_x, right.max_x), std::max(left.max_y, right.max_y), std::max(left.max_z, right.max_z)};
}

namespace {

constexpr double bounds_infinity = std::numeric_limits<double>::infinity();

template <typename T, typename Read> lattice_result<T> guard_bounds(Read read) noexcept {
    try {
        const fp::FpScope scope;
        return read(scope);
    } catch (const not_exact& error) {
        return error.status;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::schema_malformed).operation("SceneResource.Bounds");
    }
}

struct horizontal_box {
    double min_x;
    double min_z;
    double max_x;
    double max_z;
};

scene_box outward(horizontal_box box) {
    constexpr double quantum = 1.0 / pose_quantum;
    if (!std::isfinite(box.min_x) || !std::isfinite(box.min_z) || !std::isfinite(box.max_x) ||
        !std::isfinite(box.max_z))
        throw not_exact(exact_status::overflow);
    return {std::nextafter(box.min_x - quantum, -bounds_infinity),
            -bounds_infinity,
            std::nextafter(box.min_z - quantum, -bounds_infinity),
            std::nextafter(box.max_x + quantum, bounds_infinity),
            bounds_infinity,
            std::nextafter(box.max_z + quantum, bounds_infinity)};
}

class scene_projection {
  public:
    scene_projection(const fp::FpScope& scope, const effective_transform& pose) noexcept : scope_(scope), pose_(pose) {}

    scene_box point(double x, double z) const {
        const auto [sine, cosine] = yaw();
        const auto wx = pose_.x + (cosine * x + sine * z) * pose_.scale;
        const auto wz = pose_.z + (-sine * x + cosine * z) * pose_.scale;
        return outward({wx, wz, wx, wz});
    }

    scene_box light(const prefab_light& light) const {
        auto box = point(light.position.x, light.position.z);
        const auto radius = light.radius * pose_.scale;
        box.min_x -= radius;
        box.max_x += radius;
        box.min_z -= radius;
        box.max_z += radius;
        return box;
    }

    scene_box rectangle(lattice_rect cells, const ground_frame& frame) const {
        if (const auto error = check_frame(frame))
            reject(*error);
        auto bounds = corner(frame, {cells.min_x, cells.min_z, 1});
        bounds = scene_union(bounds, corner(frame, {cells.min_x, cells.max_z, 1}));
        bounds = scene_union(bounds, corner(frame, {cells.max_x, cells.min_z, 1}));
        return scene_union(bounds, corner(frame, {cells.max_x, cells.max_z, 1}));
    }

    scene_box domain(const water_domain& domain) const {
        const ground_frame frame{domain.frame, 0};
        std::optional<scene_box> bounds;
        if (!domain.rects.empty() || std::ranges::any_of(domain.rings, [](water_ring ring) { return !ring.empty(); }))
            if (const auto error = check_frame(frame))
                reject(*error);
        for (const auto rect : domain.rects) {
            const std::array addresses{
                lattice_address{rect.min_x, rect.min_z, 1}, lattice_address{rect.max_x, rect.min_z, 1},
                lattice_address{rect.max_x, rect.max_z, 1}, lattice_address{rect.min_x, rect.max_z, 1}};
            for (const auto address : addresses)
                append(bounds, corner(frame, address));
        }
        for (const auto ring : domain.rings)
            for (const auto address : ring)
                append(bounds, corner(frame, address));
        if (!bounds)
            reject(refusal(refusal_reason::bounds_invalid).operation("SceneResource.Bounds"));
        return *bounds;
    }

    scene_box placement(const asset_descriptor& asset, scene_shape_reach& shapes, scene_scan& scan) const {
        const auto checked = valid_pose(scope_, pose_);
        if (const auto* error = std::get_if<refusal>(&checked))
            reject(*error);
        const double units = asset.source_units_to_metres;
        auto bounds = asset_box(asset.render_bounds, units);
        if (asset.lod_bounds)
            bounds = scene_union(bounds, asset_box(*asset.lod_bounds, units));
        if (asset.light_bounds)
            bounds = scene_union(bounds, asset_box(*asset.light_bounds, units));
        const auto shape_radius = shapes.radius(asset, scan);
        if (const auto* error = std::get_if<refusal>(&shape_radius))
            reject(*error);
        const auto radius = *std::get_if<double>(&shape_radius) * units * pose_.scale;
        if (radius > 0)
            bounds =
                scene_union(bounds, outward({pose_.x - radius, pose_.z - radius, pose_.x + radius, pose_.z + radius}));
        return scene_union(bounds, point(0, 0));
    }

    std::optional<scene_box> surface(const prefab_surface_child& value) const {
        const auto& from = value.surface.frame;
        const ground_frame frame{
            {from.cell_unit, from.height_unit,
             from.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z},
            0};
        std::optional<scene_box> bounds;
        for (const auto& patch : value.patches) {
            const auto& row = patch.data();
            const auto& cell = row.rectangle;
            const auto start_x = signed_product(row.key.slot_x, slot_cells_per_side);
            const auto start_z = signed_product(row.key.slot_z, slot_cells_per_side);
            const auto x = start_x + int128{cell.min_x};
            const auto z = start_z + int128{cell.min_z};
            const auto max_x = x + int128{cell.width};
            const auto max_z = z + int128{cell.depth};
            if (!fits_int64(start_x) || !fits_int64(start_z) || !fits_int64(x) || !fits_int64(z) ||
                !fits_int64(max_x) || !fits_int64(max_z))
                throw not_exact(exact_status::overflow);
            append(bounds, rectangle({low_int64(x), low_int64(z), low_int64(max_x), low_int64(max_z)}, frame));
        }
        return bounds;
    }

  private:
    static void append(std::optional<scene_box>& bounds, scene_box box) noexcept {
        bounds = bounds ? scene_union(*bounds, box) : box;
    }

    scene_box corner(const ground_frame& frame, lattice_address address) const {
        exact_xz location{};
        require(frame_world(frame, address, location));
        return point(location.x.to_double(scope_), location.z.to_double(scope_));
    }

    scene_box asset_box(const asset_bounds& box, double unit) const {
        const auto [sine, cosine] = yaw();
        horizontal_box bounds{bounds_infinity, bounds_infinity, -bounds_infinity, -bounds_infinity};
        for (const auto x : {box.minimum[0], box.maximum[0]})
            for (const auto z : {box.minimum[2], box.maximum[2]}) {
                const auto wx = pose_.x + (cosine * x + sine * z) * unit * pose_.scale;
                const auto wz = pose_.z + (-sine * x + cosine * z) * unit * pose_.scale;
                if (!std::isfinite(wx) || !std::isfinite(wz))
                    throw not_exact(exact_status::overflow);
                bounds.min_x = std::min(bounds.min_x, wx);
                bounds.min_z = std::min(bounds.min_z, wz);
                bounds.max_x = std::max(bounds.max_x, wx);
                bounds.max_z = std::max(bounds.max_z, wz);
            }
        return outward(bounds);
    }

    const fp::FpScope& scope_;
    const effective_transform& pose_;
    std::pair<double, double> yaw() const noexcept {
        if (!yaw_)
            yaw_ = yaw_sin_cos(scope_, pose_.yaw_radians);
        return *yaw_;
    }

    mutable std::optional<std::pair<double, double>> yaw_;
};

struct child_projection {
    const scene_projection& project;
    scene_shape_reach& shapes;
    scene_scan& scan;

    std::optional<scene_box> operator()(const prefab_placement& row) const {
        const auto id = row.asset_id.value_or("");
        const auto* asset = shapes.asset(id);
        if (!asset)
            reject(refusal(refusal_reason::reference_missing).asset_id(id).subject_kind("asset"));
        return project.placement(*asset, shapes, scan);
    }

    std::optional<scene_box> operator()(const prefab_light& row) const { return project.light(row); }
    std::optional<scene_box> operator()(const prefab_marker& row) const {
        return project.point(row.position.x, row.position.z);
    }
    std::optional<scene_box> operator()(const prefab_surface_child& row) const { return project.surface(row); }

    std::optional<scene_box> operator()(const prefab_water_child& row) const {
        const auto* block = dynamic_cast<const water_block*>(row.water.get());
        if (!block || block->bodies().empty())
            reject(refusal(refusal_reason::schema_value_required).operation("SceneResource.Bounds"));
        return project.domain(block->bodies().front().domain);
    }

    std::optional<scene_box> operator()(const prefab_record_child& row) const {
        const auto records = row.envelope.data().records;
        if (!records.empty())
            if (const auto* prism = std::get_if<prism_domain>(&records.front().value))
                return project.domain(prism->footprint);
        return {};
    }

    template <typename T> std::optional<scene_box> operator()(const T&) const { return {}; }
};

} // namespace

scene_box_result scene_point(prefab_vector point, const effective_transform& pose) noexcept {
    return guard_bounds<scene_box>(
        [&](const fp::FpScope& scope) { return scene_projection(scope, pose).point(point.x, point.z); });
}

scene_box_result scene_light(const prefab_light& light, const effective_transform& pose) noexcept {
    return guard_bounds<scene_box>(
        [&](const fp::FpScope& scope) { return scene_projection(scope, pose).light(light); });
}

scene_box_result scene_rectangle(lattice_rect cells, const ground_frame& frame,
                                 const effective_transform& pose) noexcept {
    return guard_bounds<scene_box>(
        [&](const fp::FpScope& scope) { return scene_projection(scope, pose).rectangle(cells, frame); });
}

scene_box_result scene_domain(const water_domain& domain, const effective_transform& pose) noexcept {
    return guard_bounds<scene_box>(
        [&](const fp::FpScope& scope) { return scene_projection(scope, pose).domain(domain); });
}

scene_child_box scene_child_bounds(const prefab_child& child, const effective_transform& pose,
                                   scene_shape_reach& shapes, scene_scan& scan) noexcept {
    return guard_bounds<std::optional<scene_box>>([&](const fp::FpScope& scope) {
        const scene_projection project(scope, pose);
        return std::visit(child_projection{project, shapes, scan}, child.value);
    });
}

lattice_result<double> scene_foliage_radius(const foliage::layer& layer, const asset_graph& assets) noexcept {
    const fp::FpScope scope;
    const double offset = std::abs(layer.root_offset);
    double radius = offset;
    for (const auto& model : layer.models) {
        const auto* asset = assets.find_asset(model.asset_id);
        if (!asset)
            return refusal(refusal_reason::reference_missing).asset_id(model.asset_id).subject_kind("asset");
        const auto include = [&](const asset_bounds& box) {
            const double x = std::max(std::abs(box.minimum[0]), std::abs(box.maximum[0]));
            const double y = std::max(std::abs(box.minimum[1]), std::abs(box.maximum[1]));
            const double z = std::max(std::abs(box.minimum[2]), std::abs(box.maximum[2]));
            radius = std::max(
                radius, std::sqrt(x * x + y * y + z * z) * asset->source_units_to_metres * layer.scale_max + offset);
        };
        include(asset->render_bounds);
        if (asset->lod_bounds)
            include(*asset->lod_bounds);
        if (asset->light_bounds)
            include(*asset->light_bounds);
    }
    return radius;
}

scene_box_result scene_foliage_bounds(const foliage::layer& layer, foliage::coord chunk, double radius) noexcept {
    return guard_bounds<scene_box>([&](const fp::FpScope&) {
        const auto edge = [&](float origin, std::int64_t index) {
            return static_cast<double>(
                static_cast<float>(origin + static_cast<double>(index) * (32.0 * layer.cell_size)));
        };
        return outward({edge(layer.origin_x, chunk.x) - radius, edge(layer.origin_z, chunk.z) - radius,
                        edge(layer.origin_x, static_cast<std::int64_t>(chunk.x) + 1) + radius,
                        edge(layer.origin_z, static_cast<std::int64_t>(chunk.z) + 1) + radius});
    });
}

} // namespace khaoz::worlddata::map
