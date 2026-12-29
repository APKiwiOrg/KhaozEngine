#include "terrain_partition.hpp"

#include "int128.hpp"
#include "paint_clip.hpp"
#include "terrain_byte_sizes.hpp"
#include "terrain_preparation.hpp"

#include <cstddef>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

namespace charge = terrain_byte_sizes;

static_assert(!membership_byte_sizes::release_container_layout || sizeof(terrain_partition) <= charge::partition);
static_assert(sizeof(wide_xz) <= charge::wide_xz);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(paint::polygon) <= charge::polygon);
static_assert(sizeof(exact_point) <= membership_byte_sizes::exact_point);

std::uint64_t clip_workspace(const terrain_partition_input& input) {
    if (input.regions.empty())
        return 2U * (3U * charge::wide_xz + charge::polygon);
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

paint::polygon project(paint::arithmetic& math, std::span<const exact_point> source,
                       std::pmr::memory_resource& memory) {
    paint::polygon polygon(&memory);
    polygon.reserve(source.size());
    for (const auto& point : source)
        polygon.push_back(wide_point::from(point).xz());
    paint::normalize(math, polygon);
    return polygon;
}

void subtract(paint::arithmetic& math, std::pmr::vector<paint::polygon>& next, paint::polygon inside,
              std::span<const wide_xz> clip, std::pmr::memory_resource& memory) {
    for (std::size_t edge = 0; edge < clip.size() && inside.size() >= 3; ++edge) {
        const auto first = clip[edge];
        const auto last = clip[(edge + 1) % clip.size()];
        auto outside = paint::half_plane(math, inside, first, last, -1, memory);
        if (paint::area_sign(math, outside) != 0) {
            paint::normalize(math, outside);
            next.push_back(std::move(outside));
        }
        inside = paint::half_plane(math, inside, first, last, 1, memory);
    }
}

} // namespace

std::pmr::vector<terrain_partition> partition_terrain_rows(const terrain_partition_input& input,
                                                           scene_acquisition_admission::workspace& admission,
                                                           std::pmr::memory_resource& memory) {
    std::pmr::vector<terrain_partition> rows(&memory);
    if (input.wall) {
        admission.reserve(charge::partition + membership_byte_sizes::exact_point * input.triangle.size());
        rows.reserve(1);
        rows.push_back({std::nullopt, input.base_paint, {input.triangle.begin(), input.triangle.end(), &memory}});
        return rows;
    }

    auto scratch = admission.subscope();
    scratch.reserve(clip_workspace(input));
    paint::arithmetic math(memory, &scratch);
    std::pmr::vector<paint::polygon> remaining(&memory);
    remaining.reserve(1);
    remaining.push_back(project(math, input.triangle, memory));
    for (const auto* source : input.regions) {
        const auto clip = project(math, source->polygon, memory);
        std::pmr::vector<paint::polygon> next(&memory);
        for (auto& piece : remaining)
            subtract(math, next, std::move(piece), clip, memory);
        remaining = std::move(next);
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
        rows.push_back({source->paint_id, source->material, {source->polygon.begin(), source->polygon.end(), &memory}});
    }
    for (const auto& piece : remaining) {
        reserve_polygon(piece.size());
        std::pmr::vector<exact_point> polygon(&memory);
        polygon.reserve(piece.size());
        for (const auto& point : piece)
            polygon.push_back(paint::lift(math, input.triangle, point));
        rows.push_back({std::nullopt, input.base_paint, std::move(polygon)});
    }
    return rows;
}

terrain_partition_result partition_terrain(const terrain_partition_input& input,
                                           const scene_acquisition_admission& scene,
                                           std::pmr::memory_resource& memory) noexcept {
    try {
        auto admission = scene.begin();
        auto rows = partition_terrain_rows(input, admission, memory);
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
