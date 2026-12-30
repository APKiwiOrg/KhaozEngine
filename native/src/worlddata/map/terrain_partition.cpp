#include "terrain_partition.hpp"

#include "exact_affine.hpp"
#include "int128.hpp"
#include "space_geometry.hpp"

#include "common/fp_scope.hpp"
#include "paint_clip.hpp"
#include "terrain_byte_sizes.hpp"
#include "terrain_preparation.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <new>
#include <optional>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

namespace charge = terrain_byte_sizes;

static_assert(!membership_byte_sizes::release_container_layout || sizeof(terrain_partition) <= charge::partition);
static_assert(sizeof(wide_xz) <= charge::wide_xz);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(paint::polygon) <= charge::polygon);
static_assert(sizeof(exact_point) <= membership_byte_sizes::exact_point);

std::uint64_t clip_workspace(const terrain_partition_input& input) {
    std::uint64_t edges = 3;
    for (const auto* region : input.regions)
        edges += region->polygon.size();
    if (input.regions.size() == 1)
        return (6U + 5U * edges) * charge::wide_xz + (2U * edges + 1U) * charge::polygon;

    const auto squared = product(edges, edges);
    constexpr auto max_bytes = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    constexpr auto per_squared = 4U * charge::polygon + 16U * charge::wide_xz;
    if (squared > uint128::from(max_bytes / per_squared))
        return std::numeric_limits<std::uint64_t>::max();
    const auto piece_rows = squared.low + edges + 1;
    const auto vertex_rows = 4U * squared.low + 4U * edges + 3;
    return 4U * (piece_rows * charge::polygon + vertex_rows * charge::wide_xz);
}

surface_triangle bare_triangle(const fp::FpScope& scope, surface_triangle triangle) {
    const auto sign =
        exact_affine::orientation(scope, horizontal(triangle[0]), horizontal(triangle[1]), horizontal(triangle[2]))
            .sign;
    if (sign == 0)
        throw paint::precision_error{};
    if (sign < 0)
        std::ranges::reverse(triangle);
    const auto first = std::ranges::min_element(
        triangle, [](const auto& a, const auto& b) { return std::tie(a.z, a.x) < std::tie(b.z, b.x); });
    std::rotate(triangle.begin(), first, triangle.end());
    return triangle;
}

paint::polygon project(paint::arithmetic& math, std::span<const exact_point> source,
                       std::pmr::memory_resource& memory) {
    paint::polygon polygon(&memory);
    polygon.reserve(source.size());
    for (const auto& point : source)
        polygon.push_back(wide_point::from(point).xz());
    paint::normalize(math, polygon);
    return polygon;
}

void subtract(paint::arithmetic& destination, std::pmr::vector<paint::polygon>& next, std::span<const wide_xz> inside,
              std::span<const wide_xz> clip, std::pmr::memory_resource& memory) {
    std::array<std::optional<paint::arithmetic>, 2> stages;
    paint::polygon clipped(&memory);
    for (std::size_t edge = 0; edge < clip.size() && inside.size() >= 3; ++edge) {
        const auto first = clip[edge];
        const auto last = clip[(edge + 1) % clip.size()];
        paint::arithmetic::limb_scope candidate(destination);
        auto outside = paint::half_plane(destination, inside, first, last, -1, memory, true);
        if (paint::area_sign(destination, outside) != 0) {
            paint::normalize(destination, outside);
            next.push_back(std::move(outside));
            candidate.keep_all();
        }
        auto& stage = stages[edge % 2].emplace(memory, destination.workspace());
        clipped = paint::half_plane(stage, inside, first, last, 1, memory, true);
        inside = clipped;
        stages[(edge + 1) % 2].reset();
    }
}

} // namespace

std::pmr::vector<terrain_partition> partition_terrain_rows(const fp::FpScope& scope,
                                                           const terrain_partition_input& input,
                                                           scene_acquisition_admission::workspace& admission,
                                                           std::pmr::memory_resource& memory) {
    std::pmr::vector<terrain_partition> rows(&memory);
    if (input.wall || input.regions.empty()) {
        const auto triangle = input.wall ? input.triangle : bare_triangle(scope, input.triangle);
        admission.reserve(charge::partition + membership_byte_sizes::exact_point * triangle.size());
        rows.reserve(1);
        rows.push_back({{}, input.base_paint, {triangle.begin(), triangle.end(), &memory}});
        return rows;
    }

    auto scratch = admission.subscope();
    scratch.reserve(clip_workspace(input));
    std::array<std::optional<paint::arithmetic>, 2> stages;
    paint::arithmetic projection(memory, &scratch);
    std::pmr::vector<paint::polygon> remaining(&memory);
    remaining.reserve(1);
    remaining.push_back(project(projection, input.triangle, memory));
    std::size_t stage = 0;
    for (const auto* source : input.regions) {
        const auto clip = project(projection, source->polygon, memory);
        auto& destination = stages[stage % 2].emplace(memory, &scratch);
        std::pmr::vector<paint::polygon> next(&memory);
        for (const auto& piece : remaining)
            subtract(destination, next, piece, clip, memory);
        remaining = std::move(next);
        stages[(++stage) % 2].reset();
    }
    const auto count = input.regions.size() + remaining.size();
    admission.reserve(charge::partition * count);
    rows.reserve(count);
    const auto reserve_polygon = [&](std::size_t size) {
        const auto bytes = membership_byte_sizes::exact_point * size;
        admission.reserve(bytes);
    };
    for (const auto* source : input.regions) {
        reserve_polygon(source->polygon.size());
        rows.push_back({{source->paint_id, source->priority, true},
                        source->material,
                        {source->polygon.begin(), source->polygon.end(), &memory}});
    }
    for (const auto& piece : remaining) {
        reserve_polygon(piece.size());
        std::pmr::vector<exact_point> polygon(&memory);
        polygon.reserve(piece.size());
        for (const auto& point : piece)
            polygon.push_back(paint::lift(projection, input.triangle, point));
        rows.push_back({{}, input.base_paint, std::move(polygon)});
    }
    return rows;
}

terrain_partition_result partition_terrain(const terrain_partition_input& input,
                                           const scene_acquisition_admission& scene,
                                           std::pmr::memory_resource& memory) noexcept {
    try {
        auto admission = scene.begin();
        const fp::FpScope scope;
        auto rows = partition_terrain_rows(scope, input, admission, memory);
        const auto retained = terrain_published_bytes(admission);
        auto ownership = publish_terrain(admission);
        return terrain_partitions{std::move(ownership), std::move(rows), retained, scene.counts().peak_bytes};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const paint::precision_error&) {
        return refusal(refusal_reason::geometry_not_representable);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::geometry_not_representable);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
