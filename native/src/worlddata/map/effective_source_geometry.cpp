#include "effective_source_geometry.hpp"
#include "lattice_answer.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"
#include "wide_rational.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <ranges>
#include <type_traits>

namespace khaoz::worlddata::map {
namespace {

class bounds_accumulator {
  public:
    void add(exact_xz point) noexcept {
        if (!bounds_) {
            bounds_ = {point, point};
            return;
        }
        bounds_->minimum.x = std::min(bounds_->minimum.x, point.x);
        bounds_->minimum.z = std::min(bounds_->minimum.z, point.z);
        bounds_->maximum.x = std::max(bounds_->maximum.x, point.x);
        bounds_->maximum.z = std::max(bounds_->maximum.z, point.z);
    }

    void add(std::span<const exact_xz> points) noexcept {
        for (const auto point : points)
            add(point);
    }

    void add(const std::optional<membership_rect>& other) noexcept {
        if (other) {
            add(other->minimum);
            add(other->maximum);
        }
    }

    [[nodiscard]] std::optional<membership_rect> bounds() const noexcept { return bounds_; }

  private:
    std::optional<membership_rect> bounds_;
};

int cell_area(const cell_polygon& polygon) {
    std::array<std::uint64_t, 32> sum_storage{}, next_sum{}, xz_storage{}, zx_storage{}, cross_storage{};
    std::array<std::uint64_t, 512> scratch{};
    auto sum = wide_rational::from(0);
    const auto origin = wide_xz::from(polygon.front());
    for (std::size_t index = 1; index + 1 < polygon.size(); ++index) {
        const auto point = wide_xz::from(polygon[index]);
        const auto next = wide_xz::from(polygon[index + 1]);
        std::array<std::uint64_t, 32> bx_storage{}, bz_storage{}, cx_storage{}, cz_storage{};
        wide_rational bx, bz, cx, cz, xz, zx, cross, next_value;
        require(point.x.subtract(origin.x, {bx_storage, scratch}, bx));
        require(point.z.subtract(origin.z, {bz_storage, scratch}, bz));
        require(next.x.subtract(origin.x, {cx_storage, scratch}, cx));
        require(next.z.subtract(origin.z, {cz_storage, scratch}, cz));
        require(bx.multiply(cz, {xz_storage, scratch}, xz));
        require(bz.multiply(cx, {zx_storage, scratch}, zx));
        require(xz.subtract(zx, {cross_storage, scratch}, cross));
        auto output = index % 2 == 0 ? std::span(sum_storage) : std::span(next_sum);
        require(sum.add(cross, {output, scratch}, next_value));
        sum = next_value;
    }
    wide_rational half;
    require(sum.absolute().divide_by(wide_rational::from(2), {cross_storage, scratch}, half));
    exact_value narrowed{};
    require(half.try_narrow(narrowed));
    return narrowed.sign();
}

/// The ground under a range of cells.
membership_rect cells_extent(const fp::FpScope& scope, const ground_frame& frame, std::optional<space_pose> pose,
                             const surface_slot_rect& cells) {
    const auto stands = pose ? std::optional(pose_of(*pose)) : std::nullopt;
    bounds_accumulator bounds;
    for (const auto address : {lattice_address{cells.min_x, cells.min_z, 1},
                               {cells.max_x, cells.min_z, 1},
                               {cells.max_x, cells.max_z, 1},
                               {cells.min_x, cells.max_z, 1}})
        bounds.add(lattice_value(surface_vertex(scope, frame, stands ? &*stands : nullptr, address)));
    return bounds.bounds().value_or(membership_rect{});
}

} // namespace

std::optional<space_pose> effective_record_transform(std::span<const effective_record_pose> poses,
                                                     std::string_view id) noexcept {
    const auto found = std::ranges::lower_bound(poses, id, ordinal_less{}, &effective_record_pose::id);
    return found != poses.end() && found->id == id ? std::optional(found->pose) : std::nullopt;
}

exact_xz effective_source_geometry::vertex(lattice_vertex value) const {
    const auto& surface = surface_(value.surface_id);
    const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
    return lattice_value(surface_vertex(scope_, surface.ground.frame, pose ? &*pose : nullptr, value.address));
}

cell_polygon effective_source_geometry::cell(patch_key_view key, std::int32_t index) const {
    const auto& surface = surface_(key.surface_id);
    const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
    return lattice_value(surface_cell_polygon(scope_, surface.ground.frame, pose ? &*pose : nullptr, key, index));
}

membership_rect effective_source_geometry::patch(const surface_patch_view& patch) const {
    const auto& rectangle = patch.rectangle;
    const auto& surface = surface_(patch.key.surface_id);
    const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
    for (std::int32_t z = 0; z < rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < rectangle.width; ++x) {
            const auto index =
                static_cast<std::size_t>(z) * static_cast<std::size_t>(rectangle.width) + static_cast<std::size_t>(x);
            if ((patch.presence[index / 64] & (std::uint64_t{1} << (index % 64))) == 0)
                continue;
            const auto local = (z + rectangle.min_z) * 64 + x + rectangle.min_x;
            const auto corners = lattice_value(
                surface_cell_polygon(scope_, surface.ground.frame, pose ? &*pose : nullptr, patch.key, local));
            if (cell_area(corners) == 0)
                reject(refusal(refusal_reason::geometry_not_representable)
                           .surface_id(patch.key.surface_id)
                           .patch(patch.key)
                           .cell_x(x)
                           .cell_z(z));
        }
    }
    return patch_extent(scope_, surface.ground.frame, surface.pose, patch);
}

membership_rect effective_source_geometry::prism(const prism_domain& value, std::string_view id) const {
    bounds_accumulator bounds;
    const ground_frame frame{value.footprint.frame, 0};
    const auto transform = effective_record_transform(poses_, id);
    const auto pose = transform ? std::optional(pose_of(*transform)) : std::nullopt;
    const auto add = [&](lattice_address address) {
        exact_xz local{};
        require(frame_world(frame, address, local));
        if (!pose) {
            bounds.add(local);
            return;
        }
        const auto point = lattice_value(pose->point(scope_, {local.x, {}, local.z}));
        bounds.add({point.x, point.z});
    };
    for (const auto rect : value.footprint.rects)
        for (const auto address : {lattice_address{rect.min_x, rect.min_z, 1},
                                   {rect.max_x, rect.min_z, 1},
                                   {rect.max_x, rect.max_z, 1},
                                   {rect.min_x, rect.max_z, 1}})
            add(address);
    for (const auto ring : value.footprint.rings)
        for (const auto address : ring)
            add(address);
    return bounds.bounds().value_or(membership_rect{});
}

std::optional<membership_rect> effective_source_geometry::record(const topology_record& row) const {
    return std::visit(
        [&]<typename T>(const T& value) -> std::optional<membership_rect> {
            bounds_accumulator bounds;
            if constexpr (std::is_same_v<T, prism_domain>) {
                if (value.footprint.rects.empty() && std::ranges::all_of(value.footprint.rings, &water_ring::empty))
                    return std::nullopt;
                return prism(value, row.id);
            } else if constexpr (std::is_same_v<T, space_footprint>) {
                for (const auto index : value.slot_cells)
                    bounds.add(cell(value.lattice, index));
            } else if constexpr (std::is_same_v<T, horizontal_opening>) {
                for (const auto index : value.slot_cells)
                    bounds.add(cell(value.patch, index));
            } else if constexpr (std::is_same_v<T, boundary_chain>) {
                for (const auto& point : value.vertices)
                    bounds.add(vertex(point.vertex));
            } else if constexpr (std::is_same_v<T, cave_portal>) {
                for (const auto point : value.interval)
                    bounds.add(vertex(point));
            } else if constexpr (std::is_same_v<T, surface_seam>) {
                for (const auto& edge : {value.first, value.second}) {
                    bounds.add(vertex(edge.from));
                    bounds.add(vertex(edge.to));
                }
            } else if constexpr (std::is_same_v<T, wall_strip>) {
                const std::array chains{records_(value.lower_chain), records_(value.upper_chain)};
                if (!std::ranges::all_of(chains, [](const auto* chain) {
                        return chain && std::holds_alternative<boundary_chain>(chain->value);
                    }))
                    return std::nullopt;
                for (const auto* chain : chains)
                    bounds.add(record(*chain));
            } else if constexpr (std::is_same_v<T, vertical_link>) {
                const auto carriers = carriers_of(value);
                if (!std::ranges::all_of(carriers | std::views::join,
                                         [&](const auto& reference) { return records_(reference) != nullptr; }))
                    return std::nullopt;
                for (const auto& reference : carriers | std::views::join)
                    if (const auto& carrier = *records_(reference);
                        !std::holds_alternative<vertical_link>(carrier.value))
                        bounds.add(record(carrier));
            }
            return bounds.bounds();
        },
        row.value);
}

membership_rect patch_extent(const fp::FpScope& scope, const ground_frame& frame, std::optional<space_pose> pose,
                             const surface_patch_view& patch) {
    surface_slot_rect cells{};
    require(patch_cells(patch, cells));
    return cells_extent(scope, frame, pose, cells);
}

membership_rect slots_around(const fp::FpScope& scope, patch_key_view key, const record_places& places) {
    constexpr auto last = std::numeric_limits<std::int64_t>::max() / slot_cells_per_side;
    const auto from = [](std::int64_t slot) { return (std::max(slot, 1 - last) - 1) * slot_cells_per_side; };
    const auto to = [](std::int64_t slot) { return (std::min(slot, last - 2) + 2) * slot_cells_per_side; };
    const auto& surface = places.surface(key.surface_id);
    return cells_extent(scope, surface.ground.frame, surface.pose,
                        {from(key.slot_x), from(key.slot_z), to(key.slot_x), to(key.slot_z)});
}

std::optional<membership_rect> record_extent(const fp::FpScope& scope, const topology_record& record,
                                             const record_places& places) {
    if (const auto* wall = std::get_if<wall_strip>(&record.value)) {
        bounds_accumulator bounds;
        for (const auto& line : {wall->lower_chain, wall->upper_chain})
            if (const auto* chain = places.stored(line); chain && std::holds_alternative<boundary_chain>(chain->value))
                bounds.add(record_extent(scope, *chain, places));
        return bounds.bounds();
    }
    if (std::holds_alternative<vertical_link>(record.value))
        return std::nullopt;
    const auto pose = places.pose(record.id);
    const auto row = pose ? std::optional(effective_record_pose{record.id, *pose}) : std::nullopt;
    return effective_source_geometry(scope, places.surface, places.stored,
                                     row ? std::span(&*row, 1) : std::span<const effective_record_pose>())
        .record(record);
}

} // namespace khaoz::worlddata::map
