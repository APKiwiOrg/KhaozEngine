#include "terrain_partition.hpp"

#include "int128.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"

#include <cstddef>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto max_prepared_bytes = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
constexpr auto unmeasured_bytes = uint128::from(max_prepared_bytes + 1);

class partition_storage {
  public:
    explicit partition_storage(terrain_partition_allowance allowance)
        : limit_(allowance.limit) {
        reserve(uint128::from(allowance.already_prepared));
    }

    void reserve(uint128 request) {
        const auto next = request + uint128::from(bytes_);
        if (next >= unmeasured_bytes || next > uint128::from(limit_)) {
            auto fault = refusal(refusal_reason::work_capacity_exceeded).budget("MaxPreparedBytes");
            if (limit_ <= max_prepared_bytes)
                fault.limit(static_cast<std::int64_t>(limit_));
            if (next < unmeasured_bytes)
                fault.actual_count(static_cast<std::int64_t>(next.low));
            reject(fault);
        }
        bytes_ = next.low;
        if (bytes_ > peak_)
            peak_ = bytes_;
    }

    void release(std::uint64_t bytes) noexcept { bytes_ -= bytes; }

    [[nodiscard]] std::uint64_t current() const noexcept { return bytes_; }
    [[nodiscard]] std::uint64_t peak() const noexcept { return peak_; }

  private:
    std::uint64_t limit_;
    std::uint64_t bytes_ = 0;
    std::uint64_t peak_ = 0;
};

uint128 clip_workspace(const terrain_partition_input& input) {
    if (input.wall)
        return uint128::from(144);
    if (input.regions.empty())
        return uint128::from(2048);
    std::uint64_t edges = 3;
    for (const auto* source : input.regions) {
        if (source->polygon.size() > max_prepared_bytes - edges)
            return unmeasured_bytes;
        edges += source->polygon.size();
    }
    if (input.regions.size() == 1)
        return uint128::from(1024) + product(2048, edges);

    // The managed workspace check precedes the checked doubling of its result.
    const auto squared = product(edges, edges);
    if (squared > uint128::from(max_prepared_bytes / 1536))
        return unmeasured_bytes;
    const auto workspace = uint128::from(1792) + product(1536, squared.low) + product(1792, edges);
    if (workspace >= unmeasured_bytes)
        return unmeasured_bytes;
    if (workspace > uint128::from(max_prepared_bytes / 2))
        throw paint::precision_error{};
    return workspace + workspace;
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

void reserve_partition(partition_storage& bytes, std::size_t vertices) {
    bytes.reserve(uint128::from(128) + product(48, vertices));
}

void build_partitions(const terrain_partition_input& input, partition_storage& bytes,
                      std::pmr::vector<terrain_partition>& rows, std::pmr::memory_resource& memory) {
    if (input.wall) {
        reserve_partition(bytes, input.triangle.size());
        rows.push_back({std::nullopt, input.base_paint, {input.triangle.begin(), input.triangle.end(), &memory}});
        return;
    }

    paint::arithmetic math(memory);
    std::pmr::vector<paint::polygon> remaining(&memory);
    remaining.push_back(project(math, input.triangle, memory));
    for (const auto* source : input.regions) {
        const auto clip = project(math, source->polygon, memory);
        std::pmr::vector<paint::polygon> next(&memory);
        for (auto& piece : remaining)
            subtract(math, next, std::move(piece), clip, memory);
        remaining = std::move(next);
        reserve_partition(bytes, source->polygon.size());
        rows.push_back({source->paint_id, source->material, {source->polygon.begin(), source->polygon.end(), &memory}});
    }
    for (const auto& piece : remaining) {
        std::pmr::vector<exact_point> polygon(&memory);
        polygon.reserve(piece.size());
        for (const auto& point : piece)
            polygon.push_back(paint::lift(math, input.triangle, point));
        reserve_partition(bytes, polygon.size());
        rows.push_back({std::nullopt, input.base_paint, std::move(polygon)});
    }
}

} // namespace

terrain_partition_result partition_terrain(const terrain_partition_input& input, terrain_partition_allowance allowance,
                                            std::pmr::memory_resource& memory) noexcept {
    try {
        partition_storage storage(allowance);
        const auto region_bytes = product(16, input.regions.size());
        storage.reserve(region_bytes);
        const auto workspace = clip_workspace(input);
        storage.reserve(workspace);

        terrain_partitions result{std::pmr::vector<terrain_partition>(&memory), 0, 0};
        build_partitions(input, storage, result.rows, memory);
        storage.release(workspace.low);
        storage.release(region_bytes.low);
        result.retained_bytes = storage.current() - allowance.already_prepared;
        result.peak_bytes = storage.peak();
        return result;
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
