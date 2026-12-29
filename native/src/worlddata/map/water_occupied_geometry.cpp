#include "water_occupied_geometry.hpp"

#include "membership_byte_sizes.hpp"
#include "paint_clip.hpp"
#include "polygon_half_plane.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using polygon = paint::polygon;
constexpr std::uint64_t part_bytes = 544;
constexpr std::uint64_t point_bytes = 80;
constexpr std::uint64_t rank_bytes = 8;
constexpr std::uint64_t view_bytes = 16;
static_assert(!membership_byte_sizes::release_container_layout || sizeof(water_occupied_part) <= part_bytes);
static_assert(sizeof(wide_xz) <= point_bytes);
static_assert(sizeof(std::string_view) <= view_bytes);
static_assert(sizeof(std::size_t) <= rank_bytes);
static_assert(sizeof(std::unique_ptr<water_occupied_part>) <= rank_bytes);

template <typename Row>
void reserve_slot(std::vector<Row>& rows, std::size_t& slots, scene_acquisition_admission::workspace* work) {
    if (rows.size() < slots)
        return;
    const auto next = slots + std::max<std::size_t>(1, slots / 2);
    if (work)
        work->reserve(rank_bytes * next);
    rows.reserve(next);
    if (work)
        work->release(rank_bytes * slots);
    slots = next;
}

class occupied_geometry {
  public:
    occupied_geometry(scene_acquisition_admission::workspace* work = nullptr,
                      prism_coverage::occupied_clip_work* clips = nullptr)
        : memory_(*std::pmr::new_delete_resource()), math_(memory_, work), heights_(memory_, work), work_(work),
          clips_(clips) {}

    auto difference(const water_part_boundary& upper, const water_part_boundary& lower) {
        return [this, &upper, &lower](const wide_xz& point) {
            return math_.subtract(water_boundary_height(heights_, upper, point),
                                  water_boundary_height(heights_, lower, point));
        };
    }

    template <typename Distance> polygon clip(std::span<const wide_xz> input, Distance distance) {
        polygon output(&memory_);
        const auto side = [&](wide_xz point, wide_rational& result) {
            result = distance(point);
            return true;
        };
        const auto keep = [&](wide_xz point) {
            output.push_back(point);
            return true;
        };
        const auto crossing = [&](wide_xz a, wide_xz b, const wide_rational& from, const wide_rational& to) {
            const auto t = math_.divide(from, math_.subtract(from, to));
            const auto x = math_.add(a.x, math_.multiply(math_.subtract(b.x, a.x), t));
            const auto z = math_.add(a.z, math_.multiply(math_.subtract(b.z, a.z), t));
            return keep({x, z});
        };
        static_cast<void>(clip_polygon_side<wide_xz, wide_rational>(input, 1, side, crossing, keep));
        paint::distinct(math_, output);
        return output;
    }

    polygon intersect(std::span<const wide_xz> parent, std::span<const wide_xz> child) {
        std::array<std::optional<paint::arithmetic>, 2> stages;
        polygon current(&memory_);
        const bool counted =
            clips_ && prism_coverage::occupied_clip_work::tracks(std::max(parent.size(), child.size()));
        for (std::size_t edge = 0; edge < child.size() && !parent.empty(); ++edge) {
            if (counted)
                clips_->half_plane(parent.size());
            auto& stage = stages[edge % 2].emplace(memory_, work_);
            current = paint::half_plane(stage, parent, child[edge], child[(edge + 1) % child.size()], 1, memory_, true);
            parent = current;
            stages[(edge + 1) % 2].reset();
        }
        polygon result(&memory_);
        result.reserve(parent.size());
        for (const auto& point : parent)
            result.push_back({math_.copy(point.x), math_.copy(point.z)});
        return result;
    }

    bool positive(std::span<const wide_xz> points) {
        paint::arithmetic area(memory_, work_);
        return points.size() >= 3 && paint::area_sign(area, points) != 0;
    }

    template <typename Distance> bool above(std::span<const wide_xz> points, Distance distance) {
        return std::ranges::any_of(points, [&](const auto& point) { return distance(point).sign() > 0; });
    }

    template <typename Distance> bool tied(std::span<const wide_xz> points, Distance distance) {
        return std::ranges::all_of(points, [&](const auto& point) { return distance(point).sign() == 0; });
    }

    template <typename Emit> void outside(paint::intersection difference, Emit emit) {
        auto inside = difference.source;
        const auto removed = difference.clip;
        std::array<std::optional<paint::arithmetic>, 2> stages;
        polygon remaining(&memory_);
        const bool counted =
            clips_ && prism_coverage::occupied_clip_work::tracks(std::max(inside.size(), removed.size()));
        for (std::size_t i = 0; i < removed.size() && !inside.empty(); ++i) {
            if (counted)
                clips_->half_plane(inside.size());
            const auto& a = removed[i];
            const auto& b = removed[(i + 1) % removed.size()];
            {
                paint::arithmetic outside(memory_, work_);
                auto out = paint::half_plane(outside, inside, a, b, -1, memory_);
                if (positive(out))
                    emit(std::move(out));
            }
            if (counted)
                clips_->half_plane(inside.size());
            auto& stage = stages[i % 2].emplace(memory_, work_);
            remaining = paint::half_plane(stage, inside, a, b, 1, memory_, true);
            inside = remaining;
            stages[(i + 1) % 2].reset();
        }
    }

    void emit(water_occupied_collector& target, water_occupied_part description, polygon points) {
        paint::arithmetic canonical(memory_, work_);
        paint::normalize(canonical, points);
        target.append(std::move(description), points);
    }

  private:
    std::pmr::memory_resource& memory_;
    paint::arithmetic math_;
    water_exact_storage heights_;
    scene_acquisition_admission::workspace* work_;
    prism_coverage::occupied_clip_work* clips_;
};

} // namespace

std::string water_fragment_identity(const water_occupied_part& part) {
    return occupied_fragment(
        {part.space, {}, {}, {}, part.lower.identity, part.upper.identity, part.path, part.parent, false});
}

wide_rational water_boundary_height(water_exact_storage& storage, const water_part_boundary& boundary,
                                    const wide_xz& point) {
    if (const auto& height = boundary.height; height) {
        if (const auto* plane = std::get_if<exact_value>(&*height))
            return wide_rational::from(*plane);
        return water_wide_height(storage, std::get<surface_triangle>(*height), point);
    }
    throw paint::precision_error{};
}

void water_occupied_collector::append(water_occupied_part description, std::span<const wide_xz> normalized) {
    const auto count = vertices_ + static_cast<std::int64_t>(normalized.size());
    const auto next_face = static_cast<std::int64_t>(parts_.size()) + 1;
    const auto too_many_faces = next_face > limits_.faces;
    if (too_many_faces || count > limits_.vertices)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget(too_many_faces ? "MaxRefinementFaces" : "MaxRefinementVertices")
                   .actual_count(too_many_faces ? next_face : count)
                   .limit(too_many_faces ? limits_.faces : limits_.vertices)
                   .space_id(description.space));
    const auto bytes = part_bytes + point_bytes * normalized.size() + view_bytes * description.path.size();
    if (work_)
        work_->reserve(bytes);
    description.polygon.reserve(normalized.size());
    for (const auto& point : normalized)
        description.polygon.push_back(storage_.keep(point));

    auto at = by_space_.lower_bound(description.space);
    if (at == by_space_.end() || at->first != description.space) {
        if (work_)
            work_->reserve(space_index_bytes);
        at = by_space_.try_emplace(at, description.space);
    }
    auto& space = at->second;
    reserve_slot(space.ranks, space.slots, workspace());
    space.ranks.push_back(parts_.size());
    reserve_slot(parts_, slots_, workspace());
    parts_.push_back(std::make_unique<water_occupied_part>(std::move(description)));
    part_inventory_ += bytes;
    vertices_ = count;
}

std::span<const std::size_t> water_occupied_collector::for_space(std::string_view space) const noexcept {
    const auto found = by_space_.find(space);
    return found == by_space_.end() ? std::span<const std::size_t>{}
                                    : std::span<const std::size_t>(found->second.ranks);
}

std::vector<water_occupied_part> water_occupied_collector::take(scene_acquisition_admission::workspace* keep) && {
    const auto bytes = part_bytes * parts_.size();
    if (work_)
        work_->reserve(bytes);
    std::vector<water_occupied_part> result;
    result.reserve(parts_.size());
    for (auto& part : parts_) {
        result.push_back(std::move(*part));
        part.reset();
    }
    if (work_) {
        work_->release(bytes);
        if (keep)
            work_->transfer_to(*keep, part_inventory_);
    }
    return result;
}

void carve_water_part(water_occupied_collector& target, const water_occupied_part& parent,
                      const water_occupied_part& child, water_pair_budget& budget) {
    budget.charge(1);
    occupied_geometry geometry(target.workspace(), target.clips());
    auto inside = geometry.intersect(parent.polygon, child.polygon);
    const auto keep_parent = [&] {
        target.append({parent.space, parent.lower, parent.upper, {}, parent.path, parent.parent}, parent.polygon);
    };
    if (!geometry.positive(inside)) {
        keep_parent();
        return;
    }

    const auto child_over_parent_floor = geometry.difference(child.upper, parent.lower);
    const auto parent_over_child_floor = geometry.difference(parent.upper, child.lower);
    if (child.upper.height)
        inside = geometry.clip(inside, child_over_parent_floor);
    if (parent.upper.height)
        inside = geometry.clip(inside, parent_over_child_floor);
    if (!geometry.positive(inside) || (child.upper.height && !geometry.above(inside, child_over_parent_floor)) ||
        (parent.upper.height && !geometry.above(inside, parent_over_child_floor))) {
        keep_parent();
        return;
    }
    const auto emit = [&](const water_part_boundary& lower, const water_part_boundary& upper, polygon points) {
        geometry.emit(target, {parent.space, lower, upper, {}, parent.path, parent.parent}, std::move(points));
    };
    geometry.outside({parent.polygon, inside},
                     [&](polygon points) { emit(parent.lower, parent.upper, std::move(points)); });

    const auto below_distance = geometry.difference(child.lower, parent.lower);
    auto below = geometry.clip(inside, below_distance);
    if (geometry.positive(below) && geometry.above(below, below_distance))
        emit(parent.lower, child.lower, std::move(below));
    if (child.upper.height) {
        auto above = parent.upper.height ? geometry.clip(inside, geometry.difference(parent.upper, child.upper))
                                         : std::move(inside);
        if (geometry.positive(above) &&
            (!parent.upper.height || geometry.above(above, geometry.difference(parent.upper, child.upper))))
            emit(child.upper, parent.upper, std::move(above));
    }
}

void intersect_water_room(water_occupied_collector& target, const water_occupied_part& parent,
                          const water_room_volume& room, water_pair_budget& budget) {
    budget.charge(1);
    occupied_geometry geometry(target.workspace(), target.clips());
    const auto intersection = geometry.intersect(parent.polygon, room.polygon);
    if (!geometry.positive(intersection))
        return;
    static constexpr std::array choices{true, false};
    for (auto parent_low : choices) {
        const auto bottom_distance =
            parent_low ? geometry.difference(parent.lower, room.lower) : geometry.difference(room.lower, parent.lower);
        const auto bottom = geometry.clip(intersection, bottom_distance);
        if (!geometry.positive(bottom) || (!parent_low && geometry.tied(bottom, bottom_distance)))
            continue;
        for (auto parent_high : choices) {
            const auto open = !parent.upper.height;
            if (open && parent_high)
                continue;
            const auto top_distance = parent_high ? geometry.difference(room.upper, parent.upper)
                                                  : geometry.difference(parent.upper, room.upper);
            const auto clipped = open ? bottom : geometry.clip(bottom, top_distance);
            if (!geometry.positive(clipped) || (!open && !parent_high && geometry.tied(clipped, top_distance)))
                continue;
            const auto& lower = parent_low ? parent.lower : room.lower;
            const auto& upper = parent_high ? parent.upper : room.upper;
            const auto height = geometry.difference(upper, lower);
            auto wet = geometry.clip(clipped, height);
            if (!geometry.positive(wet) || !geometry.above(wet, height))
                continue;
            auto path = parent.path;
            path.insert(path.end(), {room.parent.id, parent.lower.identity.owner, parent.lower.identity.role,
                                     parent.upper.identity.owner, parent.upper.identity.role});
            geometry.emit(target, {room.space, lower, upper, {}, std::move(path), room.parent}, std::move(wet));
        }
    }
}

} // namespace khaoz::worlddata::map
