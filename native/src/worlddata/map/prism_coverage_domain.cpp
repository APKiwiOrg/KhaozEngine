#include "prism_coverage_domain.hpp"

#include "map_text.hpp"
#include "membership_prism.hpp"
#include "membership_prism_piece.hpp"
#include "membership_ring.hpp"
#include "paint_work.hpp"
#include "prism_coverage_bound.hpp"
#include "space_geometry.hpp"

#include <numeric>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

bool is_convex(arithmetic& math, polygon_view ring) {
    for (std::size_t i = 0; i < ring.size(); ++i)
        if (math.cross(ring[i], ring[(i + 1) % ring.size()], ring[(i + 2) % ring.size()]).sign() < 0)
            return false;
    return true;
}

refusal ring_refusal(refusal_reason reason, std::size_t index, bool rect) {
    const auto rank = static_cast<std::int32_t>(index);
    return refusal(reason)
        .index(rank)
        .subject_kind(rect ? "rect" : "ring")
        .field_path(indexed_path(rect ? "Rects" : "Rings", rank, ""));
}

void check_ring_shape(const fp::FpScope& fp, std::span<const exact_xz> points, ring_pair_budget& pairs,
                      std::size_t rank) {
    switch (check_ring(fp, points, pairs, *std::pmr::new_delete_resource())) {
    case ring_fault::none:
        return;
    case ring_fault::zero_area:
        reject(ring_refusal(refusal_reason::water_domain_zero_area, rank, false));
    case ring_fault::self_intersects:
        reject(ring_refusal(refusal_reason::water_domain_self_intersects, rank, false));
    case ring_fault::pair_capacity:
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget("WaterDomainPairChecks")
                   .actual_count(static_cast<std::int64_t>(pairs.charged))
                   .limit(static_cast<std::int64_t>(pairs.limit)));
    }
}

struct ear {
    std::size_t at;
    std::size_t before;
    std::size_t after;
};

bool is_ear(arithmetic& math, polygon_view ring, std::span<const std::size_t> remaining, ear trial) {
    const auto a = ring[remaining[trial.before]], b = ring[remaining[trial.at]], c = ring[remaining[trial.after]];
    for (std::size_t i = 0; i < remaining.size(); ++i) {
        if (i == trial.at || i == trial.before || i == trial.after)
            continue;
        const auto point = ring[remaining[i]];
        if (math.cross(a, b, point).sign() >= 0 && math.cross(b, c, point).sign() >= 0 &&
            math.cross(c, a, point).sign() >= 0)
            return false;
    }
    return true;
}

} // namespace

void pair_budget::charge(std::int64_t count) {
    charged_ += count;
    paint::require_count(charged_, limit_, "WaterDomainPairChecks");
}

std::size_t domain_bytes(const prism_domain& prism) { return 4096 + 256 * prism_vertex_count(prism.footprint); }

void compile_domain(const fp::FpScope& fp, const map_effective_view& view, room_domain& room, arithmetic& math,
                    std::pmr::memory_resource& storage) {
    if (auto failure = prism_payload_refusal(room.record->id, *room.prism))
        reject(failure->space_id(room.prism->space.id));
    const auto& domain = room.prism->footprint;
    const auto cost = prism_vertex_count(domain);
    paint::require_count(static_cast<std::int64_t>(cost), view.scope.limits.inspected_faces, "MaxInspectedFaces");
    const auto parts = domain.rects.size() + domain.rings.size();
    paint::require_count(static_cast<std::int64_t>(parts), max_prism_pieces, "WaterDomainPieces");
    paint::require_count(static_cast<std::int64_t>(cost), max_prism_vertices, "WaterDomainVertices");
    const auto* witness = view.record_witness(room.record->id);
    const auto pose = witness == nullptr ? std::nullopt : pose_for(witness->pose);
    auto local_checks = ring_pair_budget{};
    auto world_checks = ring_pair_budget{};
    std::vector<exact_xz> vertices;
    room.rings.reserve(parts);
    room.extents.reserve(parts);
    for (std::size_t i = 0; i < parts; ++i) {
        const membership_prism_piece piece{domain, i};
        vertices.resize(piece.size());
        room.largest = std::max(room.largest, vertices.size());
        for (std::size_t j = 0; j < vertices.size(); ++j)
            if (frame_world(ground_frame{domain.frame}, piece.address(j, true), vertices[j]) != exact_status::ok)
                throw paint::precision_error{};
        if (piece.rectangle() == nullptr)
            check_ring_shape(fp, vertices, local_checks, i - domain.rects.size());
        polygon ring(&storage);
        for (const auto point : vertices)
            ring.push_back(wide_xz::from(point));
        if (paint::area_sign(math, ring) < 0)
            std::ranges::reverse(ring);
        room.rings.push_back(std::move(ring));
    }
    room.world_rings = pose.has_value();
    for (std::size_t i = 0; i < parts; ++i) {
        auto& ring = room.rings[i];
        vertices.resize(ring.size());
        for (std::size_t j = 0; j < ring.size(); ++j) {
            exact_xz point{};
            if (ring[j].try_narrow(point) != exact_status::ok)
                throw paint::precision_error{};
            vertices[j] = pose ? paint::take(pose->xz(fp, point)) : point;
        }
        if (pose) {
            check_ring_shape(fp, vertices, world_checks, i);
            for (std::size_t j = 0; j < vertices.size(); ++j)
                ring[j] = wide_xz::from(vertices[j]);
            if (paint::area_sign(math, ring) < 0)
                std::ranges::reverse(ring);
        }
        const auto extent = extent_of(vertices);
        if (i == 0)
            room.extent = extent;
        else {
            room.extent.minimum = {std::min(room.extent.minimum.x, extent.minimum.x),
                                   std::min(room.extent.minimum.z, extent.minimum.z)};
            room.extent.maximum = {std::max(room.extent.maximum.x, extent.maximum.x),
                                   std::max(room.extent.maximum.z, extent.maximum.z)};
        }
        room.extents.push_back(paint::polygon_bounds(math, ring));
    }
}

std::vector<convex_piece> convex_parts(arithmetic& math, polygon_view ring, pair_budget& work, workspace::charge& bytes,
                                       const room_domain& room, std::size_t piece) {
    constexpr std::size_t piece_bytes = 512;
    static_assert(sizeof(convex_piece) <= piece_bytes);
    const bool convex = is_convex(math, ring);
    const auto count = convex ? std::size_t{1} : ring.size() - 2;
    bytes.reserve(count, piece_bytes);
    std::vector<convex_piece> result;
    result.reserve(count);
    if (convex) {
        const auto extent = paint::polygon_bounds(math, ring);
        result.push_back({ring, extent, is_rectangle(ring, extent)});
        return result;
    }
    std::vector<std::size_t> remaining(ring.size());
    std::iota(remaining.begin(), remaining.end(), std::size_t{0});
    std::size_t cursor = 0, since_clip = 0;
    const auto emit = [&](std::size_t a, std::size_t b, std::size_t c) {
        const convex_piece::triangle triangle{ring[remaining[a]], ring[remaining[b]], ring[remaining[c]]};
        const auto extent = paint::polygon_bounds(math, triangle);
        result.push_back({triangle, extent});
    };
    while (remaining.size() > 3) {
        const auto size = remaining.size();
        work.charge(static_cast<std::int64_t>(size));
        cursor %= size;
        const ear trial{cursor, (cursor + size - 1) % size, (cursor + 1) % size};
        std::pmr::monotonic_buffer_resource temporary;
        arithmetic clipping(temporary);
        const auto turn =
            clipping.cross(ring[remaining[trial.before]], ring[remaining[trial.at]], ring[remaining[trial.after]])
                .sign();
        if (turn == 0 || (turn > 0 && is_ear(clipping, ring, remaining, trial))) {
            if (turn > 0)
                emit(trial.before, trial.at, trial.after);
            remaining.erase(remaining.begin() + static_cast<std::ptrdiff_t>(cursor));
            since_clip = 0;
        } else {
            if (++since_clip > size) {
                const auto rects = room.world_rings ? std::size_t{0} : room.prism->footprint.rects.size();
                const bool rect = piece < rects;
                reject(ring_refusal(refusal_reason::water_domain_triangulation_failed, rect ? piece : piece - rects,
                                    rect));
            }
            ++cursor;
        }
    }
    if (math.cross(ring[remaining[0]], ring[remaining[1]], ring[remaining[2]]).sign() > 0)
        emit(0, 1, 2);
    return result;
}

vertical_bounds room_heights(const fp::FpScope& fp, const map_effective_view& view, const room_domain& room) {
    const auto* witness = view.record_witness(room.record->id);
    const auto pose = witness == nullptr ? std::nullopt : pose_for(witness->pose);
    const auto [lower, upper] = paint::take(placed_prism_heights(fp, *room.prism, pose_ptr(pose)));
    return {lower, height(upper)};
}

} // namespace khaoz::worlddata::map::prism_coverage
