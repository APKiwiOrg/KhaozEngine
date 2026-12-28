#include "posed_surface.hpp"

#include "exact_affine.hpp"
#include "ground_legacy.hpp"
#include "ground_query.hpp"
#include "wide_rational.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <exception>

namespace khaoz::worlddata::map {
namespace {

/// Products and differences for one normal or one unit-cell chart, before any floating-point rounding.
class wide_geometry {
  public:
    wide_rational cross(wide_xz a, wide_xz b, wide_xz c) noexcept {
        return determinant(subtract(b.x, a.x), subtract(b.z, a.z), subtract(c.x, a.x), subtract(c.z, a.z));
    }

    wide_point subtract(const wide_point& a, const wide_point& b) noexcept {
        return {subtract(a.x, b.x), subtract(a.y, b.y), subtract(a.z, b.z)};
    }

    wide_rational determinant(const wide_rational& ax, const wide_rational& ay, const wide_rational& bx,
                              const wide_rational& by) noexcept {
        return subtract(apply(&wide_rational::multiply, ax, by), apply(&wide_rational::multiply, ay, bx));
    }

    wide_rational divide(const wide_rational& a, const wide_rational& b) noexcept {
        return apply(&wide_rational::divide_by, a, b);
    }

    wide_rational add(const wide_rational& a, const wide_rational& b) noexcept {
        return apply(&wide_rational::add, a, b);
    }

    [[nodiscard]] exact_status status() const noexcept { return status_; }

  private:
    using operation = exact_status (wide_rational::*)(const wide_rational&, wide_rational_storage,
                                                      wide_rational&) const noexcept;

    wide_rational subtract(const wide_rational& a, const wide_rational& b) noexcept {
        return apply(&wide_rational::subtract, a, b);
    }

    wide_rational apply(operation run, const wide_rational& a, const wide_rational& b) noexcept {
        if (status_ != exact_status::ok)
            return {};
        const auto x = a.parts(), y = b.parts();
        const auto longest =
            std::max({x.numerator.size(), x.denominator.size(), y.numerator.size(), y.denominator.size()});
        const auto need = wide_rational_storage::result_limbs(longest);
        const auto scratch = wide_rational_storage::scratch_limbs(longest);
        if (need > results_.size() - used_ || scratch > scratch_.size()) {
            status_ = exact_status::capacity;
            return {};
        }
        const wide_rational_storage storage{std::span(results_).subspan(used_, need),
                                            std::span(scratch_).first(scratch)};
        used_ += need;
        wide_rational out;
        status_ = (a.*run)(b, storage, out);
        return out;
    }

    std::array<std::uint64_t, 512> results_;
    std::array<std::uint64_t, wide_rational_storage::scratch_limbs(16)> scratch_;
    std::size_t used_ = 0;
    exact_status status_ = exact_status::ok;
};

exact_xz xz(exact_point point) noexcept { return {point.x, point.z}; }

bool chart_holds(const fp::FpScope& scope, const std::array<exact_xz, 3>& triangle, exact_xz point) noexcept {
    const auto& [a, b, c] = triangle;
    const auto winding = exact_affine::orientation(scope, a, b, c).sign;
    return winding != 0 && exact_affine::orientation(scope, a, b, point).sign != -winding &&
           exact_affine::orientation(scope, b, c, point).sign != -winding &&
           exact_affine::orientation(scope, c, a, point).sign != -winding;
}

lattice_result<cell_fraction> legacy_fractions(const fp::FpScope& scope, const cell_polygon& polygon, exact_xz point,
                                               patch_key_view key, std::int32_t slot) noexcept {
    const std::array lower{polygon[0], polygon[1], polygon[2]};
    const std::array upper{polygon[0], polygon[2], polygon[3]};
    const bool first = chart_holds(scope, lower, point);
    if (!first && !chart_holds(scope, upper, point))
        return refusal(refusal_reason::surface_legacy_sample_out_of_cell)
            .surface_id(key.surface_id)
            .patch(key)
            .slot_cell(slot);

    const auto& triangle = first ? lower : upper;
    const auto a = wide_xz::from(triangle[0]), b = wide_xz::from(triangle[1]), c = wide_xz::from(triangle[2]);
    const auto p = wide_xz::from(point);
    wide_geometry math;
    const auto area = math.cross(a, b, c);
    const auto u = math.divide(math.cross(a, p, c), area);
    const auto v = math.divide(math.cross(a, b, p), area);
    const auto both = math.add(u, v);
    if (math.status() != exact_status::ok)
        return math.status();
    return cell_fraction{static_cast<float>((first ? both : u).to_double(scope)),
                         static_cast<float>((first ? v : both).to_double(scope))};
}

exact_status submission_offset(exact_point vertex, submission_anchor anchor, float3& out) noexcept {
    const auto difference = [](exact_value part, std::int64_t origin, float& into) {
        exact_value base;
        exact_value::make(origin, 1, base);
        exact_value relative;
        const auto status = part.subtract(base, relative);
        into = relative.to_single();
        return status;
    };
    if (const auto status = difference(vertex.x, anchor.x, out.x); status != exact_status::ok)
        return status;
    if (const auto status = difference(vertex.y, anchor.y, out.y); status != exact_status::ok)
        return status;
    return difference(vertex.z, anchor.z, out.z);
}

} // namespace

lattice_result<float3> surface_normal(const fp::FpScope& scope, const surface_triangle& triangle) noexcept {
    wide_geometry math;
    const auto a = wide_point::from(triangle[0]);
    const auto ab = math.subtract(wide_point::from(triangle[1]), a);
    const auto ac = math.subtract(wide_point::from(triangle[2]), a);
    const double x = math.determinant(ab.y, ab.z, ac.y, ac.z).to_double(scope);
    const double y = math.determinant(ab.z, ab.x, ac.z, ac.x).to_double(scope);
    const double z = math.determinant(ab.x, ab.y, ac.x, ac.y).to_double(scope);
    if (math.status() != exact_status::ok)
        return math.status();
    const double length = std::sqrt(x * x + y * y + z * z);
    if (!std::isfinite(length) || length == 0)
        return refusal(refusal_reason::geometry_not_representable).operation("Normal");
    return float3{static_cast<float>(x / length), static_cast<float>(y / length), static_cast<float>(z / length)};
}

lattice_result<std::optional<posed_patch>> transform_patch(const fp::FpScope& scope, const ground_shape_view& local,
                                                           const resource_pose* pose,
                                                           std::pmr::memory_resource& memory) noexcept {
    if (pose == nullptr || local.exact.empty())
        return std::optional<posed_patch>{};
    try {
        posed_patch result(local, memory);
        result.vertices_.reserve(local.exact.size());
        for (const auto& vertex : local.exact) {
            auto point = pose->point(scope, vertex);
            if (auto* error = std::get_if<refusal>(&point))
                return std::move(*error);
            if (const auto* status = std::get_if<exact_status>(&point))
                return *status;
            result.vertices_.push_back(*std::get_if<exact_point>(&point));
        }

        const auto& vertices = result.vertices_;
        const submission_anchor anchor{
            std::ranges::min(vertices, {}, &exact_point::x).x.floor(),
            std::ranges::min(vertices, {}, &exact_point::y).y.floor(),
            std::ranges::min(vertices, {}, &exact_point::z).z.floor(),
        };
        result.faces_.reserve(local.faces.size());
        for (auto face : local.faces) {
            auto normal = surface_normal(scope, {vertices[face.a], vertices[face.b], vertices[face.c]});
            if (auto* error = std::get_if<refusal>(&normal))
                return std::move(*error);
            if (const auto* status = std::get_if<exact_status>(&normal))
                return *status;
            face.normal = *std::get_if<float3>(&normal);
            result.faces_.push_back(face);
        }
        result.offsets_.reserve(vertices.size());
        for (const auto& vertex : vertices) {
            float3 offset{};
            if (const auto status = submission_offset(vertex, anchor, offset); status != exact_status::ok)
                return status;
            result.offsets_.push_back(offset);
        }
        result.view_.anchor = anchor;
        result.view_.exact = vertices;
        result.view_.offsets = result.offsets_;
        result.view_.faces = result.faces_;
        return std::optional<posed_patch>{std::move(result)};
    } catch (const std::exception&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

lattice_result<exact_value> posed_legacy_height(const fp::FpScope& scope, const validated_ground& patch,
                                                const resource_pose& pose, std::int32_t slot, exact_xz point) noexcept {
    const auto& surface = patch.surface();
    const auto& data = patch.patch();
    if (!is_imported_frame(surface.frame) || !patch.legacy())
        return refusal(refusal_reason::surface_legacy_recipe_required).surface_id(surface.id).patch(data.key);
    const auto x = slot % 64 - data.rectangle.min_x, z = slot / 64 - data.rectangle.min_z;
    const auto outside = [&] {
        return refusal(refusal_reason::surface_legacy_sample_out_of_cell)
            .surface_id(surface.id)
            .patch(data.key)
            .slot_cell(slot);
    };
    if (x < 0 || x >= data.rectangle.width || z < 0 || z >= data.rectangle.depth)
        return outside();
    auto corners = surface_cell_polygon(scope, surface.frame, &pose, data.key, slot);
    if (auto* error = std::get_if<refusal>(&corners))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&corners))
        return *status;
    const auto& polygon = *std::get_if<cell_polygon>(&corners);
    if (!surface_contains(scope, polygon, point, true))
        return outside();
    auto fractions = legacy_fractions(scope, polygon, point, data.key, slot);
    if (auto* error = std::get_if<refusal>(&fractions))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&fractions))
        return *status;
    const auto [fx, fz] = *std::get_if<cell_fraction>(&fractions);
    exact_value height;
    const auto input = legacy_bilinear(scope, heights_of(data, x, z), fx, fz);
    if (const auto status = exact_value::from_single(input, height); status != exact_status::ok)
        return status;
    return pose.height(scope, height);
}

lattice_result<std::optional<exact_value>> surface_span_height(const fp::FpScope& scope, const ground_shape_view& local,
                                                               const resource_pose* pose, std::int32_t slot,
                                                               exact_xz point, std::int64_t offset_units) noexcept {
    exact_value units, offset;
    exact_value::make(offset_units, 1, units);
    if (const auto status = frame_metres(local.frame, units, offset); status != exact_status::ok)
        return status;
    const auto first = std::ranges::lower_bound(local.faces, slot, {}, &ground_face::slot_cell);
    for (auto face = first; face != local.faces.end() && face->slot_cell == slot; ++face) {
        surface_triangle triangle{local.exact[face->a], local.exact[face->b], local.exact[face->c]};
        if (pose != nullptr) {
            for (auto& vertex : triangle) {
                if (const auto status = vertex.y.add(offset, vertex.y); status != exact_status::ok)
                    return status;
                auto raised = pose->point(scope, vertex);
                if (auto* error = std::get_if<refusal>(&raised))
                    return std::move(*error);
                if (const auto* status = std::get_if<exact_status>(&raised))
                    return *status;
                vertex = *std::get_if<exact_point>(&raised);
            }
        }
        const auto& [a, b, c] = triangle;
        const auto winding = exact_affine::orientation(scope, xz(a), xz(b), xz(c)).sign;
        if (winding == 0)
            continue;
        const auto role = winding > 0 ? surface_role::ceiling : surface_role::support_floor;
        auto hit = ground_face_reference(scope, a, b, c, point, role);
        if (hit.status == answer_status::not_representable)
            return exact_status::overflow;
        if (hit.status == answer_status::hit) {
            if (pose == nullptr) {
                if (const auto status = hit.height.add(offset, hit.height); status != exact_status::ok)
                    return status;
            }
            return std::optional{hit.height};
        }
    }
    return std::optional<exact_value>{};
}

} // namespace khaoz::worlddata::map
