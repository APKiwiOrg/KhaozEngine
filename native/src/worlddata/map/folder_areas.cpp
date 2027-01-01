#include "folder_areas.hpp"

#include "answer_errors.hpp"
#include "composed_source.hpp"
#include "exact_value.hpp"
#include "ground_lattice.hpp"
#include "int128.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t square_low = -32768;
constexpr std::int64_t square_high = 32767;
constexpr std::int32_t centimetres = 100;

struct axis_range {
    std::int32_t first;
    std::int32_t last;
};

axis_range inside_world(std::int64_t first, std::int64_t last) noexcept {
    return {static_cast<std::int32_t>(std::clamp(first, square_low, square_high + 1)),
            static_cast<std::int32_t>(std::clamp(last, square_low - 1, square_high))};
}

/// The exact product of a double and a hundred, rounded down.
std::int64_t centimetres_below(double metres) {
    // A coordinate stays far below this, and so its centimetres fit.
    constexpr double most = 1e15;
    if (!(std::abs(metres) < most))
        throw not_exact(exact_status::overflow);
    constexpr int digits = std::numeric_limits<double>::digits;
    int exponent = 0;
    const auto digits_of = std::ldexp(std::frexp(metres, &exponent), digits);
    const auto scaled = static_cast<std::int64_t>(digits_of) * centimetres;
    const auto drop = digits - exponent;
    // The most that the check above lets through still has fraction digits here.
    if (drop > 62)
        return scaled < 0 ? -1 : 0;
    const auto unit = static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(drop));
    return scaled / unit - (scaled % unit < 0 ? 1 : 0);
}

axis_range widened(double low, double high) noexcept {
    const auto square = [](double metres) {
        return static_cast<std::int64_t>(std::floor(std::clamp(metres / square_metres, -40'000.0, 40'000.0)));
    };
    return inside_world(square(low), square(high));
}

exact_value divided(const exact_value& metres) {
    exact_value squares;
    require(metres.divide_by_positive(square_metres, squares));
    return squares;
}

axis_range exact(const exact_value& low, const exact_value& high) {
    return inside_world(divided(low).floor(), divided(high).ceiling() - 1);
}

/// The squares that touch a range of whole centimetres.
axis_range touched(std::int64_t low, std::int64_t high) noexcept {
    constexpr std::int64_t side = std::int64_t{square_metres} * centimetres;
    const auto below = [](std::int64_t at) { return at / side - (at % side < 0 ? 1 : 0); };
    return inside_world(below(low) - (low % side == 0 ? 1 : 0), below(high));
}

struct exact_corners {
    exact_xz lower;
    exact_xz upper;
};

std::int64_t checked(int128 value) {
    if (!fits_int64(value))
        throw not_exact(exact_status::overflow);
    return low_int64(value);
}

std::int64_t sum(std::int64_t a, std::int64_t b) { return checked(int128{a} + int128{b}); }

/// The number of a cell in the whole lattice, from its slot and its place in it.
std::int64_t cell_of(std::int64_t slot, std::int64_t inside) {
    return checked(signed_product(slot, slot_cells_per_side) + int128{inside});
}

void add_corners(lattice_points& all, const lattice_rect& rect) {
    for (const auto x : {rect.min_x, rect.max_x})
        for (const auto z : {rect.min_z, rect.max_z})
            all.points.push_back({x, z, 1});
}

constexpr effective_transform standing_still{0, 0, 0, 0, 1};

exact_value hundredfold(const exact_value& metres) {
    exact_value hundred, all;
    require(exact_value::make(centimetres, 1, hundred));
    require(metres.multiply(hundred, all));
    return all;
}

} // namespace

std::uint64_t reach_area::squares() const noexcept {
    if (first.x > last.x || first.z > last.z)
        return 0;
    const auto side = [](std::int32_t low, std::int32_t high) { return static_cast<std::uint64_t>(high - low) + 1; };
    return side(first.x, last.x) * side(first.z, last.z);
}

reach_area widened_area(const scene_box& box) {
    const auto x = widened(box.min_x, box.max_x), z = widened(box.min_z, box.max_z);
    return {{x.first, z.first},
            {x.last, z.last},
            {centimetres_below(box.min_x), centimetres_below(box.min_z), -centimetres_below(-box.max_x),
             -centimetres_below(-box.max_z)}};
}

lattice_points points_of(const water_domain& domain, const std::optional<effective_transform>& pose) {
    lattice_points all{domain.frame, {}, pose};
    for (const auto& rect : domain.rects)
        add_corners(all, {rect.min_x, rect.min_z, rect.max_x, rect.max_z});
    for (const auto& ring : domain.rings)
        all.points.insert(all.points.end(), ring.begin(), ring.end());
    return all;
}

lattice_points points_of(const surface_patch_view& patch, const lattice_frame& frame,
                         const std::optional<effective_transform>& pose) {
    lattice_points all{frame, {}, pose};
    const auto& cells = patch.rectangle;
    const auto x = cell_of(patch.key.slot_x, cells.min_x), z = cell_of(patch.key.slot_z, cells.min_z);
    add_corners(all, {x, z, sum(x, cells.width), sum(z, cells.depth)});
    return all;
}

void add_points(floor_points& floors, const topology_record& record) {
    const auto add = [&](const lattice_vertex& vertex) {
        floors[std::string(vertex.surface_id)].push_back(vertex.address);
    };
    const auto add_cells = [&](const patch_key_view& patch, std::span<const std::int32_t> cells) {
        if (cells.empty())
            return;
        lattice_rect box{slot_cells_per_side, slot_cells_per_side, 0, 0};
        for (const std::int64_t cell : cells) {
            const auto x = cell % slot_cells_per_side, z = cell / slot_cells_per_side;
            box = {std::min(box.min_x, x), std::min(box.min_z, z), std::max(box.max_x, x + 1),
                   std::max(box.max_z, z + 1)};
        }
        auto& points = floors[std::string(patch.surface_id)];
        for (const auto x : {box.min_x, box.max_x})
            for (const auto z : {box.min_z, box.max_z})
                points.push_back({cell_of(patch.slot_x, x), cell_of(patch.slot_z, z), 1});
    };
    if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
        for (const auto& vertex : chain->vertices)
            add(vertex.vertex);
    } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
        for (const auto& vertex : portal->interval)
            add(vertex);
    } else if (const auto* seam = std::get_if<surface_seam>(&record.value)) {
        for (const auto* side : {&seam->first, &seam->second}) {
            add(side->from);
            add(side->to);
        }
    } else if (const auto* footprint = std::get_if<space_footprint>(&record.value)) {
        add_cells(footprint->lattice, footprint->slot_cells);
    } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
        add_cells(opening->patch, opening->slot_cells);
    }
}

scene_box widened_box(const lattice_points& points) {
    const water_ring ring(points.points);
    return scene_value(scene_domain({points.frame, {}, std::span(&ring, 1)}, points.pose.value_or(standing_still)));
}

std::vector<lattice_address> outermost(const lattice_frame& on, std::span<const lattice_address> points,
                                       const std::optional<effective_transform>& moved_by) {
    // Still points have exact sides, and moved ones have the sides of the widened box of each single point.
    struct sides {
        exact_xz still;
        scene_box moved;
    };
    struct compared {
        const sides& next;
        const sides& reach;
    };
    using is_farther = bool (*)(const compared&);
    constexpr std::array<is_farther, 8> farther{
        [](const compared& both) { return both.next.still.x < both.reach.still.x; },
        [](const compared& both) { return both.next.still.z < both.reach.still.z; },
        [](const compared& both) { return both.next.still.x > both.reach.still.x; },
        [](const compared& both) { return both.next.still.z > both.reach.still.z; },
        [](const compared& both) { return both.next.moved.min_x < both.reach.moved.min_x; },
        [](const compared& both) { return both.next.moved.min_z < both.reach.moved.min_z; },
        [](const compared& both) { return both.next.moved.max_x > both.reach.moved.max_x; },
        [](const compared& both) { return both.next.moved.max_z > both.reach.moved.max_z; }};
    if (points.size() <= farther.size())
        return {points.begin(), points.end()};
    const ground_frame frame{on, 0};
    if (const auto error = check_frame(frame))
        reject(*error);
    const auto pose = moved_by.value_or(standing_still);
    const auto sides_of = [&](const lattice_address& address) {
        sides found{};
        require(frame_world(frame, address, found.still));
        const water_ring ring(&address, 1);
        found.moved = scene_value(scene_domain({on, {}, std::span(&ring, 1)}, pose));
        return found;
    };
    struct farthest {
        sides reach;
        lattice_address point;
    };
    std::array<farthest, farther.size()> found{};
    found.fill({sides_of(points.front()), points.front()});
    for (const auto& address : points) {
        const auto next = sides_of(address);
        for (std::size_t side = 0; side < farther.size(); ++side)
            if (farther[side]({next, found[side].reach}))
                found[side] = {next, address};
    }
    std::vector<lattice_address> kept;
    kept.reserve(found.size());
    for (const auto& side : found)
        if (std::ranges::find(kept, side.point) == kept.end())
            kept.push_back(side.point);
    return kept;
}

reach_area area_of(std::span<const lattice_points> parts) {
    if (std::ranges::any_of(parts, [](const lattice_points& part) { return part.pose.has_value(); })) {
        std::optional<scene_box> box;
        for (const auto& part : parts)
            if (!part.points.empty())
                box = box ? scene_union(*box, widened_box(part)) : widened_box(part);
        return widened_area(box.value_or(scene_box{}));
    }
    std::optional<exact_corners> corners;
    for (const auto& part : parts) {
        const ground_frame frame{part.frame, 0};
        if (const auto error = check_frame(frame))
            reject(*error);
        for (const auto& address : part.points) {
            exact_xz point{};
            require(frame_world(frame, address, point));
            if (!corners)
                corners = {point, point};
            corners->lower = {std::min(corners->lower.x, point.x), std::min(corners->lower.z, point.z)};
            corners->upper = {std::max(corners->upper.x, point.x), std::max(corners->upper.z, point.z)};
        }
    }
    const auto& [lower, upper] = corners.value_or(exact_corners{});
    const auto x = exact(lower.x, upper.x), z = exact(lower.z, upper.z);
    return {{x.first, z.first},
            {x.last, z.last},
            {hundredfold(lower.x).floor(), hundredfold(lower.z).floor(), hundredfold(upper.x).ceiling(),
             hundredfold(upper.z).ceiling()}};
}

reach_area with_borders(reach_area area) noexcept {
    const auto x = touched(area.box[0], area.box[2]), z = touched(area.box[1], area.box[3]);
    area.first = {x.first, z.first};
    area.last = {x.last, z.last};
    return area;
}

reach_area search_area(const fp::FpScope& scope, const surface_patch_view& patch, const lattice_frame& frame,
                       const std::optional<effective_transform>& pose) {
    const auto corners = points_of(patch, frame, pose);
    exact_value cell;
    require(exact_value::make(frame.cell_unit_metres.numerator, frame.cell_unit_metres.denominator, cell));
    searched_floor floor{cell.to_double(scope), 1, 0};
    if (pose) {
        // The rounding depends on the numbers beside this patch, so a patch that comes far away changes no other row.
        const auto &first = corners.points.front(), &last = corners.points.back();
        floor.scale = pose->scale;
        floor.farthest_cell = farthest_cell({first.x, first.z, last.x, last.z});
    }
    const auto reach = search_reach(scope, floor);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    auto box = widened_box(corners);
    box.min_x = std::nextafter(box.min_x - reach, -infinity);
    box.min_z = std::nextafter(box.min_z - reach, -infinity);
    box.max_x = std::nextafter(box.max_x + reach, infinity);
    box.max_z = std::nextafter(box.max_z + reach, infinity);
    return with_borders(widened_area(box));
}

bool is_turned(const std::optional<effective_transform>& pose) noexcept { return pose && pose->yaw_radians != 0; }

double turned_reach(const scene_box& window) noexcept {
    return std::max(window.max_x - window.min_x, window.max_z - window.min_z) / 2;
}

} // namespace khaoz::worlddata::map
