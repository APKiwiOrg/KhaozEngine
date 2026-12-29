#include "plant_paint.hpp"

#include "exact_affine.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "polygon_half_plane.hpp"
#include "wide_rational.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint8_t indoor_flag = 2;
constexpr std::uint8_t front_side = 0;

auto face_parts(const plant_face& face) noexcept {
    return std::tuple{face.patch.slot_z, face.patch.slot_x, face.slot_cell, face.parent, face.child};
}

bool face_less(const plant_face& a, const plant_face& b) noexcept {
    const auto owner = ordinal_compare(a.patch.surface_id, b.patch.surface_id);
    return owner == 0 ? face_parts(a) < face_parts(b) : owner < 0;
}

plant_face face_of(const plant_paint_region* region) noexcept {
    return {region->patch, static_cast<std::uint16_t>(region->primitive), region->parent_triangle, region->child};
}

/// MapSubdividedTriangle.Cross, wide in between and narrow at the end. The parts stay below 8 limbs.
class wide_cross {
  public:
    [[nodiscard]] bool operator()(const exact_point& a, const exact_point& b, const exact_point& c,
                                  exact_value& out) noexcept {
        used_ = 0;
        failed_ = false;
        const auto wide = [](exact_value value) { return wide_rational::from(value); };
        const auto first = apply(&wide_rational::multiply, apply(&wide_rational::subtract, wide(b.x), wide(a.x)),
                                 apply(&wide_rational::subtract, wide(c.z), wide(a.z)));
        const auto second = apply(&wide_rational::multiply, apply(&wide_rational::subtract, wide(c.x), wide(a.x)),
                                  apply(&wide_rational::subtract, wide(b.z), wide(a.z)));
        const auto result = apply(&wide_rational::subtract, first, second);
        return !failed_ && result.try_narrow(out) == exact_status::ok;
    }

  private:
    using operation = exact_status (wide_rational::*)(const wide_rational&, wide_rational_storage,
                                                      wide_rational&) const noexcept;

    wide_rational apply(operation run, const wide_rational& a, const wide_rational& b) noexcept {
        const auto x = a.parts();
        const auto y = b.parts();
        const auto longest =
            std::max({x.numerator.size(), x.denominator.size(), y.numerator.size(), y.denominator.size()});
        const auto need = wide_rational_storage::result_limbs(longest);
        const auto scratch = wide_rational_storage::scratch_limbs(longest);
        wide_rational out;
        if (need > results_.size() - used_ || scratch > scratch_.size()) {
            failed_ = true;
            return out;
        }
        const wide_rational_storage storage{std::span(results_).subspan(used_, need),
                                            std::span(scratch_).first(scratch)};
        used_ += need;
        failed_ = failed_ || (a.*run)(b, storage, out) != exact_status::ok;
        return out;
    }

    std::array<std::uint64_t, 160> results_;
    std::array<std::uint64_t, 320> scratch_;
    std::size_t used_ = 0;
    bool failed_ = false;
};

using triangle = std::array<exact_point, 3>;

struct polygon {
    std::array<exact_point, 8> at;
    std::size_t count = 0;
};

triangle corners_of(const ground_shape_view& shape, const ground_face& face) noexcept {
    return {shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]};
}

/// One side of MapSurfacePaintOverride.Clip.
bool clip(wide_cross& cross, polygon& kept, int winding, const exact_point& a, const exact_point& b) noexcept {
    polygon next;
    const auto side = [&](const exact_point& point, exact_value& distance) { return cross(a, b, point, distance); };
    const auto keep = [&](const exact_point& point) {
        if (next.count == next.at.size())
            return false;
        next.at[next.count++] = point;
        return true;
    };
    const auto crossing = [&](const exact_point& previous, const exact_point& current, exact_value previous_distance,
                              exact_value distance) {
        exact_value span, t, step, x, z;
        if (previous_distance.subtract(distance, span) != exact_status::ok ||
            previous_distance.divide_by(span, t) != exact_status::ok ||
            current.x.subtract(previous.x, step) != exact_status::ok || step.multiply(t, step) != exact_status::ok ||
            previous.x.add(step, x) != exact_status::ok || current.z.subtract(previous.z, step) != exact_status::ok ||
            step.multiply(t, step) != exact_status::ok || previous.z.add(step, z) != exact_status::ok)
            return false;
        return keep({x, {}, z});
    };
    if (!clip_polygon_side<exact_point, exact_value>(std::span(kept.at).first(kept.count), winding, side, crossing,
                                                     keep))
        return false;
    kept = next;
    return true;
}

bool unsigned_cross(wide_cross& cross, const exact_point& a, const exact_point& b, const exact_point& c,
                    exact_value& out) noexcept {
    if (!cross(a, b, c, out))
        return false;
    return out.sign() >= 0 || out.negate(out) == exact_status::ok;
}

bool half(exact_value value, exact_value& out) noexcept { return value.divide_by_positive(2, out) == exact_status::ok; }

bool intersection_area(wide_cross& cross, polygon kept, const triangle& by, exact_value& out) noexcept {
    exact_value winding;
    if (!cross(by[0], by[1], by[2], winding))
        return false;
    for (std::size_t side = 0; side < 3; ++side)
        if (!clip(cross, kept, winding.sign(), by[side], by[(side + 1) % 3]))
            return false;
    exact_value area;
    for (std::size_t i = 1; i + 1 < kept.count; ++i) {
        exact_value part;
        if (!unsigned_cross(cross, kept.at[0], kept.at[i], kept.at[i + 1], part) ||
            area.add(part, area) != exact_status::ok)
            return false;
    }
    return half(area, out);
}

struct cell_range_local {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;
};

/// MapSurfacePaintOverride.Bounds, in cells of the rectangle of the paint patch.
bool painted_cells(const ground_frame& frame, const surface_patch_view& patch, const triangle& at,
                   cell_range_local& out) noexcept {
    const auto unit = frame.lattice.cell_unit_metres;
    exact_value size, origin_x, origin_z;
    if (exact_value::make(unit.numerator, unit.denominator, size) != exact_status::ok ||
        exact_value::make(patch.key.slot_x * slot_cells_per_side + patch.rectangle.min_x, 1, origin_x) !=
            exact_status::ok ||
        exact_value::make(patch.key.slot_z * slot_cells_per_side + patch.rectangle.min_z, 1, origin_z) !=
            exact_status::ok)
        return false;
    constexpr auto lowest = std::numeric_limits<std::int64_t>::min(),
                   highest = std::numeric_limits<std::int64_t>::max();
    cell_range_local found{highest, highest, lowest, lowest};
    for (const auto& point : at) {
        exact_value x, z;
        if (point.z.divide_by(size, z) != exact_status::ok ||
            (frame.lattice.rows == row_direction::negative_z && z.negate(z) != exact_status::ok) ||
            point.x.divide_by(size, x) != exact_status::ok || x.subtract(origin_x, x) != exact_status::ok ||
            z.subtract(origin_z, z) != exact_status::ok)
            return false;
        found = {std::min(found.min_x, x.floor()), std::min(found.min_z, z.floor()), std::max(found.max_x, x.floor()),
                 std::max(found.max_z, z.floor())};
    }
    const std::int64_t width = patch.rectangle.width, depth = patch.rectangle.depth;
    out = {std::clamp<std::int64_t>(found.min_x, 0, width), std::clamp<std::int64_t>(found.min_z, 0, depth),
           std::clamp<std::int64_t>(found.max_x, -1, width - 1), std::clamp<std::int64_t>(found.max_z, -1, depth - 1)};
    return true;
}

bool same(const paint_coverage& a, const paint_coverage& b) noexcept {
    return a.underlay == b.underlay && a.overlay == b.overlay && a.overlay_covers == b.overlay_covers &&
           a.feather == b.feather;
}

} // namespace

plant_status plant_status_of(const refusal& error) {
    // Of the released work capacities only the faces of one patch are a capacity here, MapGeometryRefusals.
    if (error.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    if (error.reason == refusal_reason::work_capacity_exceeded && error.budget().view() == "MaxFacesPerPatch")
        return plant_status::capacity_exceeded;
    return error.reason == refusal_reason::geometry_not_representable ? plant_status::not_representable
                                                                      : plant_status::invalid;
}

plant_status plant_point_transform_status(const refusal& error) {
    if (error.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    return error.reason == refusal_reason::geometry_not_representable ? plant_status::not_representable
                                                                      : plant_status::unavailable;
}

plant_status plant_apply_world_paint(const fp::FpScope&, const ground_shape_view& target,
                                     const effective_surface& source, const surface_patch& patch,
                                     std::span<paint_coverage> paint) {
    auto surface = source.ground;
    surface.role = static_cast<std::uint8_t>(surface_role::support_floor);
    surface.paint_priority = 0;
    const auto validated = validate_ground(surface, patch);
    if (const auto* error = std::get_if<refusal>(&validated))
        return plant_status_of(*error);
    const auto compiled = compile_ground(std::get<validated_ground>(validated));
    if (const auto* error = std::get_if<refusal>(&compiled))
        return plant_status_of(*error);
    const auto failure =
        apply_compiled_world_paint(target, patch.data(), std::get<ground_shape>(compiled).data(), paint);
    return failure ? plant_status_of(*failure) : plant_status::complete;
}

std::optional<refusal> apply_compiled_world_paint(const ground_shape_view& target, const surface_patch_view& patch,
                                                  const ground_shape_view& regions,
                                                  std::span<paint_coverage> paint) noexcept {
    const auto context = [&](refusal_reason reason) {
        return refusal(reason)
            .surface_id(regions.key.surface_id)
            .other_surface_id(target.key.surface_id)
            .patch(target.key);
    };
    const auto overflow = [&] {
        return context(refusal_reason::geometry_not_representable).operation("paint override");
    };
    const auto crosses = [&](std::size_t face, std::string_view field) {
        return context(refusal_reason::surface_paint_crosses_physical_face)
            .index(static_cast<std::int32_t>(face))
            .field_path(field);
    };

    wide_cross cross;
    for (std::size_t i = 0; i < target.faces.size(); ++i) {
        const auto face = corners_of(target, target.faces[i]);
        cell_range_local cells;
        if (!painted_cells(regions.frame, patch, face, cells))
            return overflow();
        exact_value covered;
        const paint_coverage* selected = nullptr;
        for (auto z = cells.min_z; z <= cells.max_z; ++z) {
            for (auto x = cells.min_x; x <= cells.max_x; ++x) {
                const auto cell = static_cast<std::size_t>(z * regions.rectangle.width + x);
                for (auto other = regions.first_face[cell]; other < regions.first_face[cell + 1]; ++other) {
                    exact_value area;
                    if (!intersection_area(cross, {{face[0], face[1], face[2]}, 3},
                                           corners_of(regions, regions.faces[other]), area))
                        return overflow();
                    if (area.sign() == 0)
                        continue;
                    const auto& next = regions.paint[other];
                    if (selected != nullptr && !same(*selected, next))
                        return crosses(i, "Material");
                    selected = &next;
                    if (covered.add(area, covered) != exact_status::ok)
                        return overflow();
                }
            }
        }
        if (selected == nullptr)
            continue;
        exact_value whole;
        if (!unsigned_cross(cross, face[0], face[1], face[2], whole) || !half(whole, whole))
            return overflow();
        if (covered != whole)
            return crosses(i, "Presence");
        paint[i] = *selected;
    }
    return std::nullopt;
}

plant_materials::plant_materials(const plant_chunk_view& chunk)
    : layer_(chunk.layer), materials_(stable_row_order(std::span(layer_->materials), [](const auto& a, const auto& b) {
          return static_cast<int>(a.id) - static_cast<int>(b.id);
      })) {
    for (const auto& region : chunk.paint_regions)
        if (region.side == front_side && region.owner_id == region.patch.surface_id && region.primitive >= 0 &&
            region.primitive < slot_cells_per_side * slot_cells_per_side)
            regions_.push_back(&region);
    std::ranges::sort(regions_, [](const plant_paint_region* a, const plant_paint_region* b) {
        const auto left = face_of(a), right = face_of(b);
        return left.patch == right.patch && face_parts(left) == face_parts(right) ? a < b : face_less(left, right);
    });
}

paint_coverage plant_materials::coverage(const fp::FpScope& scope, const plant_face& face,
                                         const paint_coverage& painted, exact_xz point,
                                         plant_material_work* work) const noexcept {
    const auto matching = std::ranges::equal_range(
        regions_, face,
        [&](const plant_face& a, const plant_face& b) {
            if (work != nullptr)
                ++work->regions;
            return face_less(a, b);
        },
        face_of);
    for (const auto* row : matching) {
        if (work != nullptr)
            ++work->regions;
        const auto& region = *row;
        // A closed convex polygon: its edges and vertices belong to it.
        const auto corners = region.polygon.size();
        int sign = 0;
        bool inside = corners >= 3;
        for (std::size_t i = 0; inside && i < corners; ++i) {
            const auto side =
                exact_affine::orientation(scope, region.polygon[i], region.polygon[(i + 1) % corners], point).sign;
            if (side == 0)
                continue;
            inside = sign == 0 || sign == side;
            sign = side;
        }
        if (inside)
            return region.material;
    }
    return painted;
}

plant_reason plant_materials::reason(const paint_coverage& coverage, std::uint8_t flags, std::uint16_t& visible,
                                     plant_material_work* work) const noexcept {
    visible = coverage.overlay_covers && coverage.overlay != 0 ? coverage.overlay : coverage.underlay;
    if (coverage.underlay == 0)
        return plant_reason::missing_underlay;
    if (!layer_->allowed_materials.empty() &&
        !std::ranges::binary_search(layer_->allowed_materials, visible, [&](std::uint16_t a, std::uint16_t b) {
            if (work != nullptr)
                ++work->allowed;
            return a < b;
        }))
        return plant_reason::material_not_allowed;
    const auto material = std::ranges::lower_bound(
        materials_, visible,
        [&](std::uint16_t a, std::uint16_t b) {
            if (work != nullptr)
                ++work->kinds;
            return a < b;
        },
        [](const auto* row) { return row->id; });
    if (material != materials_.end() && (*material)->id == visible &&
        (*material)->kind == foliage::material_kind::water)
        return plant_reason::water_material;
    if (layer_->exclude_indoors && (flags & indoor_flag) != 0)
        return plant_reason::indoor;
    return plant_reason::accepted;
}

} // namespace khaoz::worlddata::map
