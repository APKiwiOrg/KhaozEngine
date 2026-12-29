#include "water_domain.hpp"

#include "water_query_bytes.hpp"

#include "exact_affine.hpp"
#include "ground_lattice.hpp"
#include "membership_ring.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "surface_records.hpp"
#include "water_ears.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <ranges>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t domain_pieces = 65'536;
constexpr std::size_t domain_vertices = 262'144;

struct piece_key {
    std::size_t index;
    bool rect;

    std::string_view list() const { return rect ? "Rects" : "Rings"; }
    std::string_view kind() const { return rect ? "rect" : "ring"; }
    std::int32_t rank() const { return static_cast<std::int32_t>(index); }
};

refusal piece_finding(refusal_reason reason, piece_key piece) {
    return refusal(reason).field_path(indexed_path(piece.list(), piece.rank())).index(piece.rank());
}

refusal domain_capacity(std::string_view name, std::size_t count, std::size_t limit) {
    return refusal(refusal_reason::work_capacity_exceeded)
        .budget(name)
        .field_path("Domain")
        .actual_count(static_cast<std::int64_t>(count))
        .limit(static_cast<std::int64_t>(limit));
}

std::optional<refusal> fixed_limits(const water_domain& domain) {
    const auto pieces = domain.rects.size() + domain.rings.size();
    if (pieces > domain_pieces)
        return domain_capacity("WaterDomainPieces", pieces, domain_pieces);
    auto vertices = 4 * domain.rects.size();
    for (const auto ring : domain.rings)
        vertices += ring.size();
    if (vertices > domain_vertices)
        return domain_capacity("WaterDomainVertices", vertices, domain_vertices);
    if (pieces == 0)
        return refusal(refusal_reason::water_domain_empty).field_path("Domain").actual_count(0);
    return std::nullopt;
}

std::optional<refusal> pose_failure(const resource_pose& pose) {
    const auto& transform = pose.transform();
    using component = std::pair<std::string_view, double>;
    const std::array parts{component{"Placement.X", transform.x}, component{"Placement.Y", transform.y},
                           component{"Placement.Z", transform.z},
                           component{"Placement.YawRadians", transform.yaw_radians},
                           component{"Placement.Scale", transform.scale}};
    for (const auto& [name, value] : parts) {
        if (!std::isfinite(value))
            return refusal(refusal_reason::value_nonfinite).field_path(name).actual_number(value);
        if (name == "Placement.Scale" && value <= 0.)
            return refusal(refusal_reason::value_outside_range)
                .field_path(name)
                .actual_number(value)
                .minimum_number(0.);
    }
    return std::nullopt;
}

exact_xz local_corner(const ground_frame& frame, lattice_address source, piece_key piece) {
    exact_xz point;
    if (frame_world(frame, source, point) != exact_status::ok)
        reject(piece_finding(refusal_reason::geometry_not_representable, piece).operation("water domain"));
    return point;
}

void place_piece(const fp::FpScope& scope, std::span<exact_xz> vertices, const resource_pose& pose, piece_key piece) {
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        const auto moved = pose.xz(scope, vertices[i]);
        if (const auto* point = std::get_if<exact_xz>(&moved)) {
            vertices[i] = *point;
            continue;
        }
        if (const auto* reason = std::get_if<refusal>(&moved))
            reject(*reason);
        reject(piece_finding(refusal_reason::geometry_not_representable, piece)
                   .operation("water placement")
                   .subject_kind(piece.kind())
                   .other_index(static_cast<std::int32_t>(i)));
    }
}

std::vector<exact_xz> rect_corners(const ground_frame& frame, const water_rect& row, piece_key piece) {
    const auto first = local_corner(frame, {row.min_x, row.min_z, 1}, piece);
    const auto last = local_corner(frame, {row.max_x, row.max_z, 1}, piece);
    const auto min_x = std::min(first.x, last.x);
    const auto min_z = std::min(first.z, last.z);
    const auto max_x = std::max(first.x, last.x);
    const auto max_z = std::max(first.z, last.z);
    return {{min_x, min_z}, {max_x, min_z}, {max_x, max_z}, {min_x, max_z}};
}

membership_rect include(membership_rect bounds, exact_xz point) {
    bounds.minimum = {std::min(bounds.minimum.x, point.x), std::min(bounds.minimum.z, point.z)};
    bounds.maximum = {std::max(bounds.maximum.x, point.x), std::max(bounds.maximum.z, point.z)};
    return bounds;
}

membership_rect extent_of(std::span<const exact_xz> vertices) {
    membership_rect box{vertices.front(), vertices.front()};
    for (auto point : vertices.subspan(1))
        box = include(box, point);
    return box;
}

std::vector<wide_xz> widen(std::span<const exact_xz> vertices) {
    std::vector<wide_xz> result;
    result.reserve(vertices.size());
    for (auto point : vertices)
        result.push_back(wide_xz::from(point));
    return result;
}

class domain_builder {
  public:
    domain_builder(const fp::FpScope& scope, const water_domain& domain, const resource_pose* pose,
                   water_pair_budget& pairs, std::pmr::memory_resource& scratch)
        : scope_(scope), domain_(domain), pose_(pose), pairs_(pairs), scratch_(scratch), frame_{domain.frame} {}

    water_domain_result build() {
        shape_.pieces.reserve(domain_.rects.size() + domain_.rings.size());
        try {
            for (std::size_t index = 0; index < domain_.rects.size(); ++index)
                add_rect(index);
            for (std::size_t index = 0; index < domain_.rings.size(); ++index)
                add_ring(index);
        } catch (const refusal_error& error) {
            failures_.push_back(error.detail);
        } catch (const water_work_refusal& error) {
            if (error.capacity_requested)
                throw;
            failures_.push_back(error.finding);
        }
        if (!failures_.empty())
            return water_domain_failure{std::move(failures_)};

        shape_.extent = shape_.pieces.front().extent();
        for (const auto& piece : std::span(shape_.pieces).subspan(1))
            shape_.extent = include(include(shape_.extent, piece.extent().minimum), piece.extent().maximum);
        return std::move(shape_);
    }

  private:
    void add_rect(std::size_t index) {
        const piece_key piece{index, true};
        const auto& row = domain_.rects[index];
        if (row.min_x >= row.max_x || row.min_z >= row.max_z) {
            failures_.push_back(piece_finding(refusal_reason::bounds_invalid, piece).subject_kind(piece.kind()));
            return;
        }
        accept(rect_corners(frame_, row, piece), piece);
    }

    void add_ring(std::size_t index) {
        const piece_key piece{index, false};
        const auto ring = domain_.rings[index];
        if (ring.size() < 3) {
            failures_.push_back(refusal(refusal_reason::value_outside_range)
                                    .field_path(indexed_path(piece.list(), piece.rank(), ".Vertices"))
                                    .index(piece.rank())
                                    .actual_count(static_cast<std::int64_t>(ring.size()))
                                    .minimum_integer(3));
            return;
        }
        std::vector<exact_xz> vertices;
        vertices.reserve(ring.size());
        for (auto source : ring)
            vertices.push_back(local_corner(frame_, source, piece));
        accept(std::move(vertices), piece);
    }

    void accept(std::vector<exact_xz> vertices, piece_key piece) {
        if (pose_ != nullptr)
            place_piece(scope_, vertices, *pose_, piece);
        if (!piece.rect || pose_ != nullptr) {
            const ring_charge_callback charge{&pairs_, [](void* meter) {
                                                  static_cast<water_pair_budget*>(meter)->charge(1);
                                                  return true;
                                              }};
            const auto fault = check_ring(scope_, vertices, charge, scratch_);
            if (fault != ring_fault::none) {
                const auto reason = fault == ring_fault::zero_area ? refusal_reason::water_domain_zero_area
                                                                   : refusal_reason::water_domain_self_intersects;
                failures_.push_back(piece_finding(reason, piece).subject_kind(piece.kind()));
                return;
            }
            water_exact_storage area_store(scratch_);
            if (water_geometry::signed_area(area_store, widen(vertices)).sign() < 0)
                std::ranges::reverse(vertices);
        }
        shape_.pieces.emplace_back(std::move(vertices), piece.index, piece.rect);
    }

    const fp::FpScope& scope_;
    const water_domain& domain_;
    const resource_pose* pose_;
    water_pair_budget& pairs_;
    std::pmr::memory_resource& scratch_;
    ground_frame frame_;
    water_domain_shape shape_{};
    std::vector<refusal> failures_;
};

} // namespace

water_domain_piece::water_domain_piece(std::vector<exact_xz> ring, std::size_t index, bool rectangle)
    : ring_(std::move(ring)), widened_(widen(ring_)), extent_(extent_of(ring_)), index_(index), rectangle_(rectangle) {}

bool water_domain_piece::contains(exact_xz point) const {
    return extent_.contains(point) && water_geometry::ring_contains(widened_, wide_xz::from(point));
}

std::uint64_t water_domain_piece::inventory() const noexcept {
    namespace charge = water_query_bytes;
    static_assert(sizeof(exact_xz) <= charge::narrow_point);
    static_assert(sizeof(water_convex_part) <= charge::convex_part);
    return charge::narrow_point * ring_.size() + charge::wide_point * widened_.size() +
           3U * charge::wide_point * triangulated_.size() + (convex_ ? charge::convex_part * convex_->size() : 0U);
}

std::span<const water_convex_part> water_domain_piece::convex_parts(const fp::FpScope& scope,
                                                                    water_pair_budget& pairs) {
    if (const auto& compiled = convex_; compiled)
        return *compiled;

    const auto vertices = ring();
    bool convex = true;
    for (std::size_t i = 0; i < vertices.size() && convex; ++i)
        convex = exact_affine::orientation(scope, vertices[i], vertices[(i + 1) % vertices.size()],
                                           vertices[(i + 2) % vertices.size()])
                     .sign >= 0;
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto part = [&](std::span<const wide_xz> shape) {
        const auto box = paint::polygon_bounds(math, shape);
        return water_convex_part{shape, {box.minimum, box.maximum}};
    };
    if (convex)
        return convex_.emplace(1, part(widened_));

    const auto ears = water_ears(scope, vertices, pairs);
    if (!ears) {
        const piece_key piece{index_, rectangle_};
        reject(piece_finding(refusal_reason::water_domain_triangulation_failed, piece).subject_kind(piece.kind()));
    }

    std::vector<std::array<wide_xz, 3>> triangles;
    std::vector<water_convex_part> parts;
    triangles.reserve(ears->size());
    parts.reserve(ears->size());
    for (const auto& ear : *ears)
        parts.push_back(part(triangles.emplace_back(std::array{widened_[ear[0]], widened_[ear[1]], widened_[ear[2]]})));
    triangulated_ = std::move(triangles);
    return convex_.emplace(std::move(parts));
}

bool water_domain_shape::contains(exact_xz point) const {
    return extent.contains(point) &&
           std::ranges::any_of(pieces, [&](const auto& piece) { return piece.contains(point); });
}

std::uint64_t water_domain_shape::inventory() const noexcept {
    static_assert(!water_query_bytes::release_container_layout ||
                  sizeof(water_domain_piece) <= water_query_bytes::domain_piece);
    auto bytes = water_query_bytes::domain_piece * pieces.size();
    for (const auto& piece : pieces)
        bytes += piece.inventory();
    return bytes;
}

water_domain_result compile_water_domain(const fp::FpScope& scope, const water_domain& domain,
                                         const resource_pose* pose, water_pair_budget& pairs,
                                         std::pmr::memory_resource& scratch) {
    if (auto reason = fixed_limits(domain))
        return water_domain_failure{{*reason}};
    if (pose != nullptr)
        if (auto reason = pose_failure(*pose))
            return water_domain_failure{{*reason}};
    return domain_builder(scope, domain, pose, pairs, scratch).build();
}

} // namespace khaoz::worlddata::map
