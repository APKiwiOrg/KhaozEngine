#include "prism_coverage_partition.hpp"

#include "answer_errors.hpp"
#include "filled.hpp"
#include "map_text.hpp"
#include "membership_byte_sizes.hpp"
#include "membership_prism.hpp"
#include "membership_work_limit.hpp"
#include "paint_work.hpp"
#include "prism_coverage_refinement.hpp"
#include "prism_footprint_cells.hpp"

#include <bit>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

constexpr std::size_t raw_bytes(std::size_t corners) { return 1024 + 256 * corners; }

void require_bound(const bound_plan& bound) {
    if (bound.refusal) {
        const auto status = bound.refusal->detail.reason == refusal_reason::work_capacity_exceeded
                                ? membership_status::capacity_exceeded
                                : membership_status::invalid;
        throw membership_cold_failure{status, bound.refusal};
    }
}

std::vector<std::int32_t> ordered_slots(const topology_record& row) {
    const auto source = std::get<space_footprint>(row.value).slot_cells;
    std::vector<std::int32_t> result(source.begin(), source.end());
    std::ranges::sort(result);
    return result;
}

struct planned_bounds {
    bound_plan lower;
    bound_plan upper;
};

std::optional<planned_bounds> plan_cell(const fp::FpScope& fp, const map_effective_view& view,
                                        const topology_record& row, std::int32_t slot, membership_rect room_extent,
                                        footprint_context& context, workspace::charge& temporary) {
    const auto& footprint = std::get<space_footprint>(row.value);
    context.validate_cell(row, slot, temporary);
    const auto extent = extent_of(corners(fp, view, {row, slot}));
    auto lower = context.plan({row, footprint, footprint.lower, extent, true}, temporary);
    if (lower.refusal)
        return std::nullopt;
    auto upper = footprint.upper.kind == bound_kind::open_top
                     ? bound_plan{}
                     : context.plan({row, footprint, footprint.upper, extent, false}, temporary);
    if (upper.refusal || !overlaps_open(extent, room_extent))
        return std::nullopt;
    return planned_bounds{std::move(lower), std::move(upper)};
}

std::optional<planned_bounds> plan_admissible_cell(const fp::FpScope& fp, const map_effective_view& view,
                                                   const topology_record& row, std::int32_t slot,
                                                   membership_rect room_extent, footprint_context& context,
                                                   workspace::charge& temporary) {
    // The emission pass evaluates a refused cell in footprint order before using its geometry.
    try {
        return plan_cell(fp, view, row, slot, room_extent, context, temporary);
    } catch (const membership_cold_failure& failure) {
        if (failure.status() == membership_status::capacity_exceeded)
            throw;
    } catch (const refusal_error& failure) {
        if (failure.detail.reason == refusal_reason::work_capacity_exceeded ||
            failure.detail.reason == refusal_reason::out_of_memory)
            throw;
    } catch (const paint::precision_error&) {
        return std::nullopt;
    } catch (const not_exact&) {
        return std::nullopt;
    }
    return std::nullopt;
}

void plan_footprints(const fp::FpScope& fp, const map_effective_view& view, const source_rooms& input,
                     footprint_context& context, workspace& bytes) {
    auto order = std::vector(input.footprints.begin(), input.footprints.end());
    std::ranges::sort(order, [](const auto* a, const auto* b) { return ordinal_less{}(a->id, b->id); });
    for (const auto* row : order) {
        for (const auto slot : ordered_slots(*row)) {
            workspace::charge temporary(bytes);
            if (const auto bounds = plan_admissible_cell(fp, view, *row, slot, input.extent, context, temporary)) {
                context.admit(bounds->lower.requests);
                context.admit(bounds->upper.requests);
            }
        }
    }
    context.compile();
}

} // namespace

void prepare_index(arithmetic& math, owner_pieces& pieces, workspace& bytes) {
    if (pieces.index)
        return;
    auto charge = std::make_unique<workspace::charge>(bytes);
    charge->reserve(512 + 512 * pieces.rows.size());
    pieces.index.emplace(math, pieces.boxes);
    pieces.bytes = std::move(charge);
}

partition::partition(const fp::FpScope& fp, const map_effective_view& view, const membership_space_index& spaces,
                     workspace& bytes, roof_preparation_counts& counts, membership_face_allowance& faces,
                     occupied_clip_work& clips)
    : fp_(fp), view_(view), spaces_(spaces), bytes_(bytes), clips_(clips), counts_(counts), face_allowance_(faces),
      limits_(view.scope.limits.refinement.value_or(space_refinement_limits{})), retained_(bytes),
      owners_(spaces.spaces().size()), rooms_by_owner_(spaces.spaces().size()) {}

void partition::build(const source_rooms& input) {
    paint::require_count(static_cast<std::int64_t>(input.rooms.size()), max_membership_rooms, membership_rooms_budget);
    std::int64_t vertices = 0;
    for (const auto& room : input.rooms)
        vertices += static_cast<std::int64_t>(prism_vertex_count(room.prism->footprint));
    paint::require_count(vertices, limits_.vertices, "MaxRefinementVertices");
    build_footprints(input);
    visits_.resize(input.rooms.size());
    for (std::size_t i = 0; i < input.rooms.size(); ++i)
        rooms_by_owner_[input.rooms[i].owner].push_back(i);
    for (auto& parents : rooms_by_owner_)
        std::ranges::sort(parents, {}, [&](std::size_t rank) { return input.rooms[rank].witness_rank; });
    pair_budget work(limits_.pair_checks);
    for (std::size_t i = 0; i < input.rooms.size(); ++i)
        build_room({i, 0}, input.rooms, work);
    for (auto& owner : owners_) {
        owner.index.reset();
        owner.bytes.reset();
    }
}

void partition::build_footprints(const source_rooms& input) {
    footprint_context context(fp_, view_, limits_, bytes_, face_allowance_);
    plan_footprints(fp_, view_, input, context, bytes_);
    std::optional<footprint_cells> cached;
    if (input.footprints.size() > 1)
        cached.emplace(bytes_);
    for (const auto* row : input.footprints) {
        const auto& footprint = std::get<space_footprint>(row->value);
        const auto owner = spaces_[spaces_.anchored(view_, footprint.space)].owner;
        for (const auto slot : footprint.slot_cells) {
            workspace::charge cell_workspace(bytes_);
            context.validate_cell(*row, slot, cell_workspace);
            if (const auto cell = cached ? cached->find(footprint, slot) : std::nullopt) {
                workspace::charge kernel(bytes_);
                kernel.kernel(cell->kernel_vertices, cell->kernel_rows);
                for (auto i = cell->first; i < cell->last; ++i) {
                    const auto& source = pieces_[i];
                    share(owner, source, source.vertical, true);
                }
                continue;
            }
            const auto polygon = corners(fp_, view_, {*row, slot});
            const auto extent = extent_of(polygon);
            if (!overlaps_open(extent, input.extent))
                continue;
            auto lower = context.plan({*row, footprint, footprint.lower, extent, true}, cell_workspace);
            const bool bounded = footprint.upper.kind != bound_kind::open_top;
            auto upper = bounded ? context.plan({*row, footprint, footprint.upper, extent, false}, cell_workspace)
                                 : bound_plan{};
            require_bound(lower);
            require_bound(upper);
            std::ranges::sort(lower.requests, {}, &membership_bound_request::cell);
            std::ranges::sort(upper.requests, {}, &membership_bound_request::cell);
            const auto floor = context.faces(lower, cell_workspace), ceiling = context.faces(upper, cell_workspace);
            const auto limit = static_cast<std::size_t>(std::max(limits_.faces, 0));
            const auto rows = std::min(limit, floor.size() * (bounded ? ceiling.size() : 1));
            workspace::charge kernel(bytes_);
            const auto kernel_vertices = 4 + 3 * (floor.size() + ceiling.size());
            kernel.kernel(kernel_vertices, rows);
            std::pmr::monotonic_buffer_resource temporary;
            arithmetic math(temporary);
            const auto top = bounded ? std::optional(std::span<const surface_triangle>(ceiling)) : std::nullopt;
            auto refined = refine(math, {polygon, floor, top}, limits_, temporary);
            if (!refined.complete_lower || !refined.complete_upper)
                throw membership_cold_failure{
                    membership_status::invalid,
                    footprint_missing(*row, footprint, !refined.complete_lower ? footprint.lower : footprint.upper)};
            const auto first = pieces_.size();
            for (auto& piece : refined.pieces) {
                const auto size = piece.points.size();
                append(owner, std::move(piece.points), piece.vertical, size, true);
            }
            if (cached)
                cached->remember(footprint, slot, {first, pieces_.size(), kernel_vertices, rows});
        }
    }
}

void partition::build_room(room_visit visit, std::span<const room_domain> rooms, pair_budget& work) {
    const auto [rank, depth] = visit;
    if (visits_[rank] == 2)
        return;
    const auto& room = rooms[rank];
    if (static_cast<std::int64_t>(depth) > view_.scope.limits.record_depth) {
        space_refusal error{refusal_reason::work_capacity_exceeded};
        error.detail.budget("MaxRecordDepth")
            .actual_count(static_cast<std::int64_t>(depth))
            .limit(view_.scope.limits.record_depth)
            .record_id(room.record->id);
        error.space_id = room.prism->space.id;
        throw membership_cold_failure{membership_status::capacity_exceeded, std::move(error)};
    }
    if (visits_[rank] == 1) {
        space_refusal error{refusal_reason::space_prism_parent_cycle};
        error.detail.record_id(room.record->id);
        error.space_id = room.prism->space.id;
        error.related_record_id = room.prism->parent.id;
        throw membership_cold_failure{membership_status::invalid, std::move(error)};
    }
    visits_[rank] = 1;
    for (const auto parent : rooms_by_owner_[room.parent])
        build_room({parent, depth + 1}, rooms, work);
    workspace::charge domain_charge(bytes_);
    domain_charge.reserve(domain_bytes(*room.prism));
    {
        workspace::charge compiler(bytes_);
        compiler.kernel(room.largest);
        const auto* witness = view_.record_witness(room.record->id);
        if (witness != nullptr && witness->pose)
            compiler.reserve(2 * domain_bytes(*room.prism));
    }
    const auto vertical = room_heights(fp_, view_, room);
    std::pmr::monotonic_buffer_resource room_memory;
    arithmetic room_math(room_memory);
    auto& parents = owners_[room.parent];
    if (!parents.bytes) {
        parents.bytes = std::make_unique<workspace::charge>(bytes_);
        parents.bytes->reserve(512 + 512 * parents.rows.size());
    }
    workspace::charge domains(bytes_);
    std::vector<std::vector<convex_piece>> parts;
    if (!parents.rows.empty()) {
        constexpr std::size_t vector_bytes = 32;
        static_assert(!membership_byte_sizes::release_container_layout ||
                      sizeof(std::vector<convex_piece>) <= vector_bytes);
        domains.reserve(room.rings.size(), vector_bytes);
        parts.reserve(room.rings.size());
        for (std::size_t piece = 0; piece < room.rings.size(); ++piece) {
            const auto& ring = room.rings[piece];
            workspace::charge triangulation(bytes_);
            triangulation.kernel(ring.size());
            parts.push_back(convex_parts(room_math, ring, work, domains, room, piece));
        }
    }
    workspace::charge candidates_index(bytes_);
    if (!parents.rows.empty())
        candidates_index.reserve(512 + 512 * room.rings.size());
    const bounds_index near(room_math, parents.rows.empty() ? std::span<const bounds>{} : room.extents);
    for (std::size_t i = 0; i < parents.rows.size(); ++i) {
        workspace::charge candidates(bytes_);
        const auto ranks = near.overlapping(room_math, parents.boxes[i], [&](std::size_t count, std::size_t stride) {
            candidates.reserve(count, stride);
        });
        counts_.peak_validation_candidates = std::max(counts_.peak_validation_candidates, ranks.size());
        for (const auto part : ranks)
            for (const auto& convex : parts[part]) {
                if (!paint::overlaps(room_math, parents.boxes[i], convex.extent))
                    continue;
                const auto& parent = pieces_[parents.rows[i]];
                const auto parent_vertical = parent.vertical;
                workspace::charge kernel(bytes_);
                kernel.kernel(parent.points.size() + convex.points().size() + 4);
                work.charge();
                const auto floor = convex.rectangle ? covered_floor(room_math, convex.extent, parent) : std::nullopt;
                if (floor) {
                    const auto low = std::get<exact_value>(vertical.lower);
                    const auto high = std::get<exact_value>(filled(vertical.upper));
                    if (low < high && *floor < high) {
                        share(room.owner, parent,
                              {*floor >= low ? parent_vertical.lower : vertical.lower, vertical.upper}, false);
                        ++counts_.validation_shared_floors;
                        continue;
                    }
                }
                std::pmr::monotonic_buffer_resource scratch;
                arithmetic math(scratch);
                const auto points = prism_coverage::intersect(math, {parent.points, convex.points()}, scratch, &clips_);
                if (paint::area_sign(math, points) != 0)
                    add_room({room, vertical, parent_vertical, points}, math, scratch);
            }
    }
    visits_[rank] = 2;
}

void partition::add_room(const clipped_room& input, arithmetic& math, std::pmr::memory_resource& scratch) {
    const auto& room_top = filled(input.limits.upper);
    for (const bool parent_low : {true, false}) {
        const auto& lower = parent_low ? input.parent.lower : input.limits.lower;
        const auto& other_lower = parent_low ? input.limits.lower : input.parent.lower;
        const auto bottom = clip_height(math, input.polygon, {lower, other_lower}, scratch);
        if (paint::area_sign(math, bottom) == 0 || (!parent_low && !strictly_above(math, bottom, {lower, other_lower})))
            continue;
        for (const bool parent_high : {true, false}) {
            if (parent_high && !input.parent.upper)
                continue;
            const auto& upper = parent_high ? filled(input.parent.upper) : room_top;
            const auto& other_upper = parent_high || !input.parent.upper ? room_top : filled(input.parent.upper);
            auto top = input.parent.upper ? clip_height(math, bottom, {other_upper, upper}, scratch)
                                          : polygon(bottom, &scratch);
            if (paint::area_sign(math, top) == 0 ||
                (input.parent.upper && !parent_high && !strictly_above(math, top, {other_upper, upper})))
                continue;
            const auto size = top.size();
            top = clip_height(math, top, {upper, lower}, scratch);
            if (paint::area_sign(math, top) != 0 && strictly_above(math, top, {upper, lower}))
                append(input.room.owner, std::move(top), {lower, upper}, size);
        }
    }
}

void partition::append(std::size_t owner, polygon points, vertical_bounds vertical, std::size_t initially_reserved,
                       bool canonical_floor) {
    workspace::charge candidate(bytes_);
    candidate.reserve(raw_bytes(std::max(initially_reserved, points.size())));
    std::pmr::monotonic_buffer_resource scratch;
    arithmetic math(scratch);
    paint::normalize(math, points);
    check_piece(owner, points);
    polygons_.push_back(copy_polygon(points, storage_));
    const auto& saved = polygons_.back();
    publish({owner, saved, paint::polygon_bounds(math, saved), vertical, canonical_floor});
    candidate.keep(0);
    retained_.reserve(raw_bytes(points.size()));
}

void partition::share(std::size_t owner, const occupied_piece& source, vertical_bounds vertical, bool canonical_floor) {
    workspace::charge candidate(bytes_);
    const auto size = source.points.size();
    candidate.reserve(raw_bytes(size));
    check_piece(owner, source.points);
    publish({owner, source.points, source.extent, vertical, canonical_floor});
    candidate.keep(0);
    retained_.reserve(raw_bytes(size));
}

void partition::check_piece(std::size_t owner, polygon_view points) const {
    const auto faces = static_cast<std::int64_t>(pieces_.size()) + 1;
    const auto vertices = counts_.validation_vertices + points.size();
    const bool faces_exceeded = faces > limits_.faces;
    if (faces_exceeded || static_cast<std::int64_t>(vertices) > limits_.vertices) {
        space_refusal error{refusal_reason::work_capacity_exceeded};
        error.detail.budget(faces_exceeded ? "MaxRefinementFaces" : "MaxRefinementVertices")
            .actual_count(faces_exceeded ? faces : static_cast<std::int64_t>(vertices))
            .limit(faces_exceeded ? limits_.faces : limits_.vertices);
        error.space_id = spaces_[owner].record->id;
        throw membership_cold_failure{membership_status::capacity_exceeded, std::move(error)};
    }
}

void partition::publish(occupied_piece piece) {
    auto& rows = owners_[piece.owner];
    rows.index.reset();
    rows.bytes.reset();
    rows.rows.push_back(pieces_.size());
    rows.boxes.push_back(piece.extent);
    counts_.validation_vertices += piece.points.size();
    ++counts_.validation_raw_pieces;
    pieces_.push_back(piece);
}

} // namespace khaoz::worlddata::map::prism_coverage
