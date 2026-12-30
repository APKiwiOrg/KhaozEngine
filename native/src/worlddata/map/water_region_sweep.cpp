#include "water_region_sweep.hpp"

#include "paint_clip.hpp"
#include "water_bound_chunks.hpp"

#include <algorithm>
#include <iterator>
#include <memory_resource>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

water_geometry::bounds extent(paint::arithmetic& math, std::span<const wide_xz> ring) {
    const auto result = paint::polygon_bounds(math, ring);
    return {result.minimum, result.maximum};
}

bool within(paint::arithmetic& math, const water_geometry::bounds& box, const wide_xz& point) {
    return math.compare(box.minimum.x, point.x) <= 0 && math.compare(point.x, box.maximum.x) <= 0 &&
           math.compare(box.minimum.z, point.z) <= 0 && math.compare(point.z, box.maximum.z) <= 0;
}

water_polygon rect(const water_geometry::bounds& box) {
    return {box.minimum, {box.maximum.x, box.minimum.z}, box.maximum, {box.minimum.x, box.maximum.z}};
}

std::optional<water_geometry::interval> inner(paint::arithmetic& math,
                                              const std::optional<water_geometry::interval>& low,
                                              const std::optional<water_geometry::interval>& high) {
    if (!low || !high)
        return std::nullopt;
    const auto minimum = math.compare(low->minimum, high->minimum) >= 0 ? low->minimum : high->minimum;
    const auto maximum = math.compare(low->maximum, high->maximum) <= 0 ? low->maximum : high->maximum;
    if (math.compare(minimum, maximum) >= 0)
        return std::nullopt;
    return water_geometry::interval{minimum, maximum};
}

template <typename Hole>
std::vector<water_polygon> subtract(water_exact_storage& storage, std::vector<water_polygon> pieces,
                                    std::span<const Hole> holes, water_pair_budget& pairs) {
    for (const auto& hole : holes) {
        std::vector<water_polygon> next;
        for (auto& piece : pieces) {
            pairs.charge(1);
            auto outside = water_geometry::subtract_convex(storage, {piece, hole});
            next.insert(next.end(), std::make_move_iterator(outside.begin()), std::make_move_iterator(outside.end()));
        }
        pieces = std::move(next);
    }
    return pieces;
}

void cell_sweep(water_exact_storage& storage, paint::arithmetic& math, const water_geometry::bounds& box,
                water_polygon piece, bool inside, const water_region_cell* cell, std::vector<water_polygon>& gaps,
                const water_sweep_effects& visit, water_work_meter& meter) {
    if (cell == nullptr || (cell->faces.empty() && !cell->legacy)) {
        gaps.push_back(std::move(piece));
        return;
    }
    if (const auto& legacy = cell->legacy; legacy) {
        visit.legacy(*legacy);
        return;
    }

    wide_rational coverage;
    std::vector<std::span<const wide_xz>> holes;
    holes.reserve(cell->faces.size());
    for (const auto& face : cell->faces) {
        meter.pairs().charge(1);
        holes.push_back(face.ring);
        if (inside && std::ranges::all_of(face.ring, [&](const auto& point) { return within(math, box, point); })) {
            coverage = math.add(coverage, face.area);
            visit.face(face, face.ring, true);
            continue;
        }
        auto clipped = water_geometry::clip_to_convex(storage, {piece, face.ring});
        if (!clipped.empty()) {
            coverage = math.add(coverage, water_geometry::signed_area(storage, clipped));
            visit.face(face, clipped, false);
        }
    }
    if (math.compare(coverage, water_geometry::signed_area(storage, piece)) < 0) {
        std::vector<water_polygon> whole;
        whole.push_back(std::move(piece));
        auto missing =
            subtract(storage, std::move(whole), std::span<const std::span<const wide_xz>>(holes), meter.pairs());
        gaps.insert(gaps.end(), std::make_move_iterator(missing.begin()), std::make_move_iterator(missing.end()));
    }
}

} // namespace

std::vector<water_polygon> subtract_water_gaps(water_exact_storage& storage, std::vector<water_polygon> polygons,
                                               const std::vector<water_polygon>& holes, water_pair_budget& pairs) {
    return subtract(storage, std::move(polygons), std::span(holes), pairs);
}

void sweep_water_bound(water_exact_storage& storage, std::span<const wide_xz> part, const water_region_cells& cells,
                       std::vector<water_polygon>& gaps, const water_sweep_effects& visit, water_work_meter& meter) {
    if (!cells.frame()) {
        gaps.emplace_back(part.begin(), part.end());
        return;
    }
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto bounds = extent(math, part);
    const auto candidate = cells.range(bounds);
    meter.charge_bound_traversal({{}, water_bound_candidates(candidate).cells});
    for (auto row = candidate.min_z; row < candidate.max_z; ++row) {
        const auto z = cells.row_edges(storage, row);
        const auto band =
            water_geometry::clip_to_rect(storage, part, {{bounds.minimum.x, z.minimum}, {bounds.maximum.x, z.maximum}});
        if (band.empty())
            continue;
        const auto inside_band = inner(math, water_geometry::chord_at(storage, part, z.minimum),
                                       water_geometry::chord_at(storage, part, z.maximum));
        const auto row_cells = cells.range(extent(math, band));
        std::optional<std::int64_t> run;
        const auto flush = [&](std::int64_t end) {
            if (const auto first = run; first) {
                gaps.push_back(rect({{cells.edge(storage, *first), z.minimum}, {cells.edge(storage, end), z.maximum}}));
                run.reset();
            }
        };
        for (auto col = row_cells.min_x; col < row_cells.max_x; ++col) {
            const auto x0 = cells.edge(storage, col);
            const auto x1 = cells.edge(storage, col + 1);
            const bool inside = inside_band && math.compare(inside_band->minimum, x0) <= 0 &&
                                math.compare(x1, inside_band->maximum) <= 0;
            const auto* cell = cells.find({col, row});
            if (inside && (cell == nullptr || (cell->faces.empty() && !cell->legacy))) {
                if (!run)
                    run = col;
                continue;
            }
            flush(col);
            const water_geometry::bounds box{{x0, z.minimum}, {x1, z.maximum}};
            auto share = inside ? rect(box) : water_geometry::clip_to_rect(storage, band, box);
            if (!share.empty())
                cell_sweep(storage, math, box, std::move(share), inside, cell, gaps, visit, meter);
        }
        flush(row_cells.max_x);
    }
}

} // namespace khaoz::worlddata::map
