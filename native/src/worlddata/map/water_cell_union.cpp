#include "water_cell_union.hpp"

#include "paint_clip.hpp"
#include "water_cell_plan.hpp"
#include "water_exact.hpp"
#include "water_region_builder.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <memory_resource>
#include <optional>
#include <ranges>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct line {
    const exact_xz* start;
    const exact_xz* stop;

    [[nodiscard]] wide_xz a() const noexcept { return wide_xz::from(*start); }
    [[nodiscard]] wide_xz b() const noexcept { return wide_xz::from(*stop); }
};

struct band_line {
    wide_rational slope;
    wide_rational offset;
};

struct band_key {
    band_line low;
    band_line high;
    std::size_t rank;
};

struct interval {
    line low;
    line high;
    wide_rational minimum;
    wide_rational maximum;
    std::size_t rank;
};

struct band {
    wide_rational left;
    wide_rational right;
    line low;
    line high;
};

using polygon = std::array<exact_xz, 3>;

constexpr std::uint64_t cut_node_bytes = 72;
constexpr std::uint64_t triangle_workspace_bytes = 384;
static_assert(sizeof(wide_rational) + 32 <= cut_node_bytes);
static_assert(sizeof(polygon) + 3 * (sizeof(line) + cut_node_bytes) <= triangle_workspace_bytes);

wide_rational at(paint::arithmetic& math, const line& line, const wide_rational& x) {
    return math.add(line.a().z,
                    math.divide(math.multiply(math.subtract(x, line.a().x), math.subtract(line.b().z, line.a().z)),
                                math.subtract(line.b().x, line.a().x)));
}

band_line canonical(paint::arithmetic& math, const line& line) {
    const auto slope = math.divide(math.subtract(line.b().z, line.a().z), math.subtract(line.b().x, line.a().x));
    return {slope, math.subtract(line.a().z, math.multiply(slope, line.a().x))};
}

int compare_line(paint::arithmetic& math, const band_line& a, const band_line& b) {
    const auto order = math.compare(a.slope, b.slope);
    return order == 0 ? math.compare(a.offset, b.offset) : order;
}

std::optional<wide_rational> crossing(paint::arithmetic& math, const line& a, const line& b) {
    const auto first_x = math.subtract(a.b().x, a.a().x);
    const auto first_z = math.subtract(a.b().z, a.a().z);
    const auto second_x = math.subtract(b.b().x, b.a().x);
    const auto second_z = math.subtract(b.b().z, b.a().z);
    const auto cross = math.subtract(math.multiply(first_x, second_z), math.multiply(first_z, second_x));
    if (cross.sign() == 0)
        return std::nullopt;

    const auto x = math.subtract(b.a().x, a.a().x);
    const auto z = math.subtract(b.a().z, a.a().z);
    const auto t = math.divide(math.subtract(math.multiply(x, second_z), math.multiply(z, second_x)), cross);
    const auto u = math.divide(math.subtract(math.multiply(x, first_z), math.multiply(z, first_x)), cross);
    const auto one = wide_rational::from(1);
    if (t.sign() <= 0 || u.sign() <= 0 || math.compare(t, one) >= 0 || math.compare(u, one) >= 0)
        return std::nullopt;
    return math.add(a.a().x, math.multiply(t, first_x));
}

struct cut_less {
    paint::arithmetic* math;
    bool operator()(const wide_rational& left, const wide_rational& right) const {
        return math->compare(left, right) < 0;
    }
};

std::set<wide_rational, cut_less> cuts(paint::arithmetic& comparisons, std::span<const polygon> polygons,
                                       water_pair_budget& pairs, water_exact_storage& retained,
                                       scene_acquisition_admission::workspace* workspace) {
    std::set<wide_rational, cut_less> positions(cut_less{&comparisons});
    std::vector<line> edges;
    edges.reserve(3 * polygons.size());
    for (const auto& triangle : polygons) {
        for (std::size_t i = 0; i < triangle.size(); ++i) {
            const auto& a = triangle[i];
            const auto& b = triangle[(i + 1) % triangle.size()];
            positions.insert(wide_rational::from(a.x));
            if (a.x != b.x)
                edges.push_back({&a, &b});
        }
    }
    if (!edges.empty())
        pairs.charge(static_cast<std::uint64_t>(edges.size()) * (edges.size() - 1) / 2);

    std::array<std::byte, 4096> inline_scratch;
    std::pmr::monotonic_buffer_resource scratch(inline_scratch.data(), inline_scratch.size());
    for (std::size_t i = 0; i < edges.size(); ++i)
        for (std::size_t j = 0; j < i; ++j) {
            scratch.release();
            paint::arithmetic intersection(scratch);
            if (const auto x = crossing(intersection, edges[i], edges[j]); x && !positions.contains(*x)) {
                if (workspace)
                    workspace->reserve(cut_node_bytes);
                positions.insert(retained.keep(*x));
            }
        }
    return positions;
}

bool spans(paint::arithmetic& math, const line& edge, const wide_rational& x) {
    const auto a = math.compare(edge.a().x, x);
    const auto b = math.compare(edge.b().x, x);
    return a * b < 0;
}

std::vector<interval> slab(paint::arithmetic& math, std::span<const polygon> polygons, const wide_rational& middle) {
    std::vector<interval> intervals;
    for (const auto& polygon : polygons) {
        std::array<line, 3> lines;
        std::size_t count = 0;
        for (std::size_t i = 0; i < polygon.size(); ++i) {
            const line edge{&polygon[i], &polygon[(i + 1) % polygon.size()]};
            if (spans(math, edge, middle))
                lines[count++] = edge;
        }
        if (count != 2)
            continue;
        auto first = at(math, lines[0], middle);
        auto second = at(math, lines[1], middle);
        if (math.compare(first, second) > 0) {
            std::swap(lines[0], lines[1]);
            std::swap(first, second);
        }
        intervals.push_back({lines[0], lines[1], first, second, intervals.size()});
    }
    // Equal minima in an open slab lie on the same supporting line because crossings make cuts.
    std::ranges::sort(intervals, [&](const interval& a, const interval& b) {
        const auto order = math.compare(a.minimum, b.minimum);
        return order == 0 ? a.rank < b.rank : order < 0;
    });
    std::vector<interval> merged;
    for (const auto& current : intervals) {
        if (merged.empty() || math.compare(merged.back().maximum, current.minimum) < 0) {
            merged.push_back(current);
        } else if (math.compare(merged.back().maximum, current.maximum) < 0) {
            merged.back().high = current.high;
            merged.back().maximum = current.maximum;
        }
    }
    return merged;
}

std::vector<band> bands(paint::arithmetic& math, std::span<const polygon> polygons, water_pair_budget& pairs,
                        water_exact_storage& retained, scene_acquisition_admission::workspace* workspace) {
    const auto xs = cuts(math, polygons, pairs, retained, workspace);
    auto& upstream = *std::pmr::new_delete_resource();
    std::array<std::optional<water_exact_storage>, 2> coordinates;
    struct band_order {
        paint::arithmetic* math;

        bool operator()(const band_key& a, const band_key& b) const {
            if (const auto order = compare_line(*math, a.low, b.low); order != 0)
                return order < 0;
            if (const auto order = compare_line(*math, a.high, b.high); order != 0)
                return order < 0;
            return a.rank < b.rank;
        }
    };
    std::set<band_key, band_order> previous(band_order{&math}), next(band_order{&math});
    std::vector<band> result;
    if (xs.empty())
        return result;
    std::size_t i = 0;
    for (auto right_edge = std::next(xs.begin()); right_edge != xs.end(); ++right_edge, ++i) {
        const auto& left = *std::prev(right_edge);
        const auto& right = *right_edge;
        paint::arithmetic intervals(upstream);
        const auto middle = intervals.divide(intervals.add(left, right), wide_rational::from(2));
        pairs.charge(polygons.size());
        auto& keys = coordinates[i % coordinates.size()].emplace(upstream);
        std::optional<scene_acquisition_admission::workspace> slab_work;
        if (workspace) {
            slab_work.emplace(workspace->subscope());
            slab_work->reserve(128U * polygons.size());
        }
        next.clear();
        const auto key_line = [&](const line& boundary) {
            const auto value = canonical(intervals, boundary);
            return band_line{keys.keep(value.slope), keys.keep(value.offset)};
        };
        for (const auto& row : slab(intervals, polygons, middle)) {
            band_key key{key_line(row.low), key_line(row.high), 0};
            const auto prior = previous.lower_bound(key);
            if (prior != previous.end() && compare_line(math, prior->low, key.low) == 0 &&
                compare_line(math, prior->high, key.high) == 0) {
                key.rank = prior->rank;
                result[key.rank].right = right;
                previous.erase(prior);
            } else {
                if (workspace)
                    workspace->reserve(192);
                key.rank = result.size();
                result.push_back({left, right, row.low, row.high});
            }
            next.insert(key);
        }
        previous.swap(next);
        next.clear();
    }
    return result;
}

struct cell_union_parameters {
    std::size_t count;
    float surface_y;
    std::int32_t vertex_allowance;
};

template <typename Triangles>
std::vector<surface_triangle> union_cell(const fp::FpScope& scope, Triangles& input, cell_union_parameters parameters,
                                         water_pair_budget& pairs, scene_acquisition_admission::workspace* scene) {
    const auto [count, surface_y, vertex_allowance] = parameters;
    if (count == 0)
        return {};
    auto& memory = *std::pmr::new_delete_resource();
    std::optional<scene_acquisition_admission::workspace> workspace;
    if (scene) {
        workspace.emplace(scene->subscope());
        workspace->reserve(512U + triangle_workspace_bytes * count);
    }
    paint::arithmetic math(memory);
    water_exact_storage retained(memory, workspace ? &*workspace : nullptr);
    std::vector<polygon> polygons;
    polygons.reserve(count);
    for (const auto& triangle : input)
        polygons.push_back({exact_xz{triangle[0].x, triangle[0].z}, exact_xz{triangle[1].x, triangle[1].z},
                            exact_xz{triangle[2].x, triangle[2].z}});
    const auto strips = bands(math, polygons, pairs, retained, workspace ? &*workspace : nullptr);
    if (6 * static_cast<std::int64_t>(strips.size()) > vertex_allowance)
        throw water_cell_capacity{water_cell_limit::vertices};
    if (workspace)
        workspace->reserve_compilation(2U * strips.size(), 288U * strips.size());

    struct ordered_band {
        const band* strip;
        wide_rational first;
        std::size_t rank;
    };
    std::vector<ordered_band> ordered;
    ordered.reserve(strips.size());
    std::size_t triangles = 0;
    for (const auto& strip : strips) {
        paint::arithmetic points(memory);
        const auto left = at(points, strip.low, strip.left);
        if (points.compare(left, at(points, strip.high, strip.left)) != 0)
            ++triangles;
        if (points.compare(at(points, strip.low, strip.right), at(points, strip.high, strip.right)) != 0)
            ++triangles;
        ordered.push_back({&strip, retained.keep(left), ordered.size()});
    }
    std::ranges::sort(ordered, [&](const ordered_band& a, const ordered_band& b) {
        if (const auto order = math.compare(a.strip->left, b.strip->left); order != 0)
            return order < 0;
        if (const auto order = math.compare(a.first, b.first); order != 0)
            return order < 0;
        const auto order = math.compare(a.strip->right, b.strip->right);
        return order == 0 ? a.rank < b.rank : order < 0;
    });

    exact_value level;
    if (exact_value::from_single(surface_y, level) != exact_status::ok)
        throw paint::precision_error{};
    const auto lift = [&](const wide_xz& point) {
        const auto drawing = water_drawing_point(scope, point);
        return exact_point{drawing.x, level, drawing.z};
    };
    std::vector<surface_triangle> result;
    result.reserve(triangles);
    for (const auto& row : ordered) {
        const auto& strip = *row.strip;
        paint::arithmetic fan(memory);
        paint::polygon points(
            {
                {strip.left, row.first},
                {strip.right, at(fan, strip.low, strip.right)},
                {strip.right, at(fan, strip.high, strip.right)},
                {strip.left, at(fan, strip.high, strip.left)},
            },
            &memory);
        paint::distinct(fan, points);
        if (points.size() < 3)
            continue;
        const auto first = lift(points.front());
        for (std::size_t i = 1; i + 1 < points.size(); ++i) {
            const surface_triangle triangle{first, lift(points[i + 1]), lift(points[i])};
            if (fan.cross(points.front(), points[i + 1], points[i]).sign() != 0)
                result.push_back(triangle);
        }
    }
    if (workspace)
        workspace->transfer_to(*scene, 144U * result.size());
    return result;
}

} // namespace

std::vector<surface_triangle> union_water_cell(const fp::FpScope& scope, std::span<const surface_triangle> input,
                                               float surface_y, water_pair_budget& pairs, std::int32_t vertex_allowance,
                                               scene_acquisition_admission::workspace* scene) {
    return union_cell(scope, input, {input.size(), surface_y, vertex_allowance}, pairs, scene);
}

std::vector<surface_triangle> union_water_cell(const fp::FpScope& scope, std::span<const water_region* const> rows,
                                               float surface_y, water_pair_budget& pairs, std::int32_t vertex_allowance,
                                               scene_acquisition_admission::workspace& workspace) {
    std::size_t count = 0;
    for (const auto* row : rows)
        count += row->triangles.size();
    auto input = rows | std::views::transform([](const water_region* row) { return std::span(row->triangles); }) |
                 std::views::join;
    return union_cell(scope, input, {count, surface_y, vertex_allowance}, pairs, &workspace);
}

} // namespace khaoz::worlddata::map
