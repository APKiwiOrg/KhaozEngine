#include "prism_coverage.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_bound_context.hpp"
#include "prism_coverage_partition.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <string>

namespace khaoz::worlddata::map {
namespace prism_coverage {
namespace {

constexpr auto absent = std::numeric_limits<std::size_t>::max();

struct room_records {
    std::vector<room_domain> rooms;
    std::vector<const topology_record*> footprints;
    std::vector<std::size_t> room_counts;
    std::vector<bool> has_footprint;
};

room_records gather(const membership_preparation& prepared, const map_effective_view& view) {
    const auto& spaces = prepared.spaces();
    const auto size = spaces.spaces().size();
    room_records result{{}, {}, std::vector<std::size_t>(size), std::vector<bool>(size)};
    for (const auto* row : prepared.records()) {
        if (row == nullptr)
            continue;
        if (const auto* prism = std::get_if<prism_domain>(&row->value)) {
            const auto space = spaces.anchored(view, prism->space);
            const auto parent = spaces.anchored(view, prism->parent);
            ++result.room_counts[space];
            result.rooms.push_back(
                {row, prism, spaces[space].owner, spaces[parent].owner, result.rooms.size(), {}, {}});
        }
        if (const auto* footprint = std::get_if<space_footprint>(&row->value)) {
            result.has_footprint[spaces.anchored(view, footprint->space)] = true;
            result.footprints.push_back(row);
        }
    }
    std::ranges::sort(result.rooms,
                      [](const auto& a, const auto& b) { return ordinal_less{}(a.record->id, b.record->id); });
    return result;
}

space_refusal refusal_of(const refusal& detail) {
    space_refusal result{detail.reason};
    result.detail = detail;
    if (result.detail.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    return result;
}

std::size_t largest_piece(const prism_domain& prism) {
    auto largest = prism.footprint.rects.empty() ? std::size_t{0} : std::size_t{4};
    for (const auto ring : prism.footprint.rings)
        largest = std::max(largest, ring.size());
    return largest;
}

std::optional<space_refusal> check_room(const room_records& records, const membership_space_index& spaces,
                                        const room_domain& room) {
    const auto space = spaces.find(room.prism->space.id);
    if (!records.has_footprint[space] && records.room_counts[space] == 1)
        return std::nullopt;
    const bool footprint = records.has_footprint[space];
    auto result = space_refusal{refusal_reason::space_room_occupancy_invalid};
    result.detail.record_id(room.record->id).field_path(footprint ? "Footprints" : "Prisms");
    result.space_id = room.prism->space.id;
    if (!footprint)
        result.detail.actual_count(static_cast<std::int64_t>(records.room_counts[space])).expected_count(1);
    if (result.detail.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    return result;
}

void include(membership_rect& extent, const membership_rect& piece) {
    extent.minimum = {std::min(extent.minimum.x, piece.minimum.x), std::min(extent.minimum.z, piece.minimum.z)};
    extent.maximum = {std::max(extent.maximum.x, piece.maximum.x), std::max(extent.maximum.z, piece.maximum.z)};
}

std::optional<space_refusal> build_domains(const fp::FpScope& fp, const map_effective_view& view,
                                           const membership_space_index& spaces, room_records& records,
                                           workspace& bytes, workspace::charge& retained,
                                           std::pmr::memory_resource& storage, membership_rect& extent) {
    std::optional<space_refusal> finding;
    bool first = true;
    for (auto& room : records.rooms) {
        try {
            if (auto error = check_room(records, spaces, room)) {
                if (!finding)
                    finding = std::move(error);
                continue;
            }
            const auto domain = domain_bytes(*room.prism);
            retained.reserve(domain);
            workspace::charge compiler(bytes);
            compiler.kernel(largest_piece(*room.prism));
            const auto* record = view.record_witness(room.record->id);
            if (record != nullptr && record->pose)
                compiler.reserve(2 * domain);
            std::pmr::monotonic_buffer_resource scratch;
            arithmetic math(scratch);
            compile_domain(fp, view, room, math, storage);
            if (first) {
                extent = room.extent;
                first = false;
            } else {
                include(extent, room.extent);
            }
        } catch (const refusal_error& error) {
            if (!finding) {
                finding = refusal_of(error.detail);
                finding->detail.record_id(room.record->id);
                finding->space_id = room.prism->space.id;
            }
        } catch (const paint::precision_error&) {
            if (!finding) {
                finding.emplace(refusal_reason::geometry_not_representable);
                finding->detail.record_id(room.record->id);
                finding->space_id = room.prism->space.id;
            }
        }
    }
    return finding;
}

class findings {
  public:
    void add(std::string key, space_refusal reason) {
        if (reason.detail.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc{};
        if (!first_ || ordinal_less{}(key, key_)) {
            key_ = std::move(key);
            first_ = std::move(reason);
        }
    }

    [[nodiscard]] std::optional<space_refusal> take() && { return std::move(first_); }

  private:
    std::string key_;
    std::optional<space_refusal> first_;
};

void room_finding(findings& errors, const room_domain& room, refusal_reason reason, std::string_view kind) {
    auto key = std::string("prism '").append(room.record->id).append("': ").append(kind);
    space_refusal detail{reason};
    detail.space_id = room.prism->space.id;
    detail.related_record_id = room.prism->parent.id;
    detail.detail.record_id(room.record->id).related_record_id(room.prism->parent.id);
    errors.add(std::move(key), std::move(detail));
}

struct fragment_buffer {
    std::pmr::monotonic_buffer_resource memory;
    std::pmr::vector<polygon> pieces{&memory};
};

class uncovered {
  public:
    uncovered(polygon_view source, workspace& bytes, roof_preparation_counts& counts)
        : charged_(bytes), counts_(counts) {
        charged_.reserve(128);
        buffer_ = std::make_unique<fragment_buffer>();
        buffer_->pieces.emplace_back(source.begin(), source.end());
        observed();
    }

    void subtract(polygon_view parent) {
        std::size_t reserve = 128;
        for (const auto& remaining : buffer_->pieces)
            reserve += 128 + 256 * parent.size() * (remaining.size() + parent.size());
        charged_.reserve(reserve);
        auto next = std::make_unique<fragment_buffer>();
        for (const auto& remaining : buffer_->pieces) {
            std::pmr::monotonic_buffer_resource scratch;
            arithmetic math(scratch);
            std::pmr::vector<polygon> outputs(&scratch);
            prism_coverage::subtract(math, {remaining, parent}, outputs, scratch);
            ++counts_.validation_fragment_steps;
            for (const auto& output : outputs)
                next->pieces.push_back(copy_polygon(output, next->memory));
        }
        std::size_t retained = 128;
        for (const auto& piece : next->pieces)
            retained += 128 + 256 * piece.size();
        if (retained > reserve)
            throw paint::precision_error{};
        charged_.keep(retained);
        buffer_ = std::move(next);
        observed();
    }

    [[nodiscard]] bool any() const noexcept { return !buffer_->pieces.empty(); }

  private:
    void observed() const noexcept {
        counts_.peak_validation_uncovered = std::max(counts_.peak_validation_uncovered, buffer_->pieces.size());
    }

    workspace::charge charged_;
    roof_preparation_counts& counts_;
    std::unique_ptr<fragment_buffer> buffer_;
};

std::vector<std::size_t> query(const bounds_index& index, const bounds& extent, arithmetic& math,
                               workspace::charge& charge, roof_preparation_counts& counts) {
    auto rows = index.overlapping(math, extent, [&] { charge.reserve(16); });
    charge.keep(rows.empty() ? 0 : 4 * std::bit_ceil(std::max(std::size_t{4}, rows.size())));
    counts.peak_validation_candidates = std::max(counts.peak_validation_candidates, rows.size());
    return rows;
}

class coverage_checks {
  public:
    coverage_checks(workspace& bytes, roof_preparation_counts& counts, const space_refinement_limits& limits,
                    partition& geometry, findings& errors, workspace::charge& retained)
        : bytes_(bytes), counts_(counts), work_(limits.pair_checks), geometry_(geometry), errors_(errors),
          retained_(retained) {}

    void parents(const fp::FpScope& fp, const map_effective_view& view, std::span<const room_domain> rooms);
    void peers(const membership_space_index& spaces);

  private:
    void check_part(const room_domain& room, const vertical_bounds& heights, const convex_piece& part);

    workspace& bytes_;
    roof_preparation_counts& counts_;
    pair_budget work_;
    partition& geometry_;
    findings& errors_;
    workspace::charge& retained_;
};

void coverage_checks::parents(const fp::FpScope& fp, const map_effective_view& view,
                              std::span<const room_domain> rooms) {
    for (const auto& room : rooms) {
        const auto heights = room_heights(fp, view, room);
        std::pmr::monotonic_buffer_resource memory;
        arithmetic math(memory);
        {
            workspace::charge plan(bytes_);
            plan.kernel(room.largest);
            retained_.reserve(convex_bytes(math, room));
        }
        for (const auto& ring : room.rings) {
            std::pmr::monotonic_buffer_resource pieces;
            std::vector<convex_piece> parts;
            {
                workspace::charge triangulation(bytes_);
                triangulation.kernel(room.largest);
                arithmetic split(pieces);
                parts = convex_parts(split, ring, work_, pieces);
            }
            for (const auto& part : parts)
                check_part(room, heights, part);
        }
    }
}

void coverage_checks::check_part(const room_domain& room, const vertical_bounds& heights, const convex_piece& part) {
    const auto& top = filled(heights.upper);
    std::pmr::monotonic_buffer_resource memory;
    arithmetic math(memory);
    workspace::charge kernel(bytes_);
    kernel.kernel(part.points.size());
    uncovered fragments(part.points, bytes_, counts_);
    auto& parents = geometry_.owner(room.parent);
    prepare_index(math, parents, bytes_);
    workspace::charge candidates(bytes_);
    candidates.candidates(parents.rows.size());
    for (const auto local : query(filled(parents.index), part.extent, math, candidates, counts_)) {
        work_.charge();
        const auto& parent = geometry_.pieces()[parents.rows[local]];
        std::pmr::monotonic_buffer_resource scratch;
        arithmetic clip(scratch);
        const auto common = paint::intersect(clip, {part.points, parent.points}, scratch);
        if (paint::area_sign(clip, common) == 0)
            continue;
        const bool separated = std::ranges::all_of(common, [&](const auto& point) {
            const auto parent_low = at(clip, parent.vertical.lower, point);
            const auto room_low = at(clip, heights.lower, point);
            const auto room_high = at(clip, top, point);
            const auto parent_high = parent.vertical.upper ? at(clip, *parent.vertical.upper, point) : room_high;
            const auto low = clip.compare(parent_low, room_low) < 0 ? room_low : parent_low;
            const auto high = clip.compare(parent_high, room_high) < 0 ? parent_high : room_high;
            return clip.compare(high, low) > 0;
        });
        if (!separated) {
            retained_.reserve(128 + 2 * (utf16_length(room.record->id) + 64));
            room_finding(errors_, room, refusal_reason::space_prism_parent_separation_invalid,
                         "effective separation over parent refinement");
        }
        fragments.subtract(parent.points);
    }
    if (fragments.any()) {
        retained_.reserve(128 + 2 * (utf16_length(room.record->id) + 48));
        room_finding(errors_, room, refusal_reason::space_prism_outside_parent, "outside parent footprint");
    }
}

struct owner_relationship {
    std::size_t ancestor;
    std::size_t child;
};

bool ancestor(const membership_space_index& spaces, owner_relationship owners) {
    for (auto next = spaces[owners.child].parent; next != absent; next = spaces[next].parent)
        if (spaces[next].owner == owners.ancestor)
            return true;
    return false;
}

bool overlaps_height(const occupied_piece& a, const occupied_piece& b) {
    std::pmr::monotonic_buffer_resource scratch;
    arithmetic math(scratch);
    auto overlap = paint::intersect(math, {a.points, b.points}, scratch);
    if (paint::area_sign(math, overlap) == 0)
        return false;
    if (a.vertical.upper)
        overlap = clip_height(math, overlap, {*a.vertical.upper, b.vertical.lower}, scratch);
    if (b.vertical.upper)
        overlap = clip_height(math, overlap, {*b.vertical.upper, a.vertical.lower}, scratch);
    return paint::area_sign(math, overlap) != 0 &&
           (!a.vertical.upper || strictly_above(math, overlap, {*a.vertical.upper, b.vertical.lower})) &&
           (!b.vertical.upper || strictly_above(math, overlap, {*b.vertical.upper, a.vertical.lower}));
}

void coverage_checks::peers(const membership_space_index& spaces) {
    const auto pieces = geometry_.pieces();
    workspace::charge index_bytes(bytes_);
    index_bytes.reserve(512 + 512 * pieces.size());
    std::vector<bounds> extents;
    extents.reserve(pieces.size());
    for (const auto& piece : pieces)
        extents.push_back(piece.extent);
    std::pmr::monotonic_buffer_resource memory;
    arithmetic math(memory);
    const bounds_index index(math, extents);
    for (std::size_t i = 0; i < pieces.size(); ++i) {
        workspace::charge row(bytes_);
        row.candidates(pieces.size());
        for (const auto j : query(index, pieces[i].extent, math, row, counts_)) {
            if (j <= i)
                continue;
            const auto& a = pieces[i];
            const auto& b = pieces[j];
            if (a.owner == b.owner || ancestor(spaces, {a.owner, b.owner}) || ancestor(spaces, {b.owner, a.owner}))
                continue;
            work_.charge();
            workspace::charge clipping(bytes_);
            clipping.kernel(a.points.size() + b.points.size());
            if (!overlaps_height(a, b))
                continue;
            const auto left = spaces[a.owner].record->id, right = spaces[b.owner].record->id;
            retained_.reserve(128 + 2 * (utf16_length(left) + utf16_length(right) + 32));
            space_refusal detail{refusal_reason::space_occupied_overlap};
            detail.space_id = left;
            detail.related_record_id = right;
            detail.detail.related_record_id(right);
            errors_.add(
                std::string("peer occupied overlap: '").append(left).append("' with '").append(right).append("'"),
                std::move(detail));
        }
    }
}

space_refusal partition_finding(space_refusal error) {
    if (error.detail.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    const auto status = project_membership_refusal(error);
    if (status == membership_status::capacity_exceeded || error.detail.reason == refusal_reason::work_capacity_exceeded)
        error.refinement_status = space_refinement_status::capacity_exceeded;
    else if (status == membership_status::not_representable)
        error.refinement_status = space_refinement_status::not_representable;
    else
        error.refinement_status = space_refinement_status::missing_geometry;
    return error;
}

std::optional<space_refusal> build_partition(partition& geometry, const source_rooms& input) try {
    geometry.build(input);
    return std::nullopt;
} catch (const membership_cold_failure& failure) {
    require_memory(failure);
    return partition_finding(failure.reason().value_or(space_refusal{refusal_reason::geometry_not_representable}));
} catch (const refusal_error& failure) {
    return partition_finding(refusal_of(failure.detail));
} catch (const paint::precision_error&) {
    auto error = space_refusal{refusal_reason::geometry_not_representable};
    error.detail.operation("BuildWide");
    return partition_finding(std::move(error));
}

} // namespace
} // namespace prism_coverage

std::optional<space_refusal> validate_prism_coverage(const fp::FpScope& fp, const membership_preparation& preparation,
                                                     roof_preparation_counts& counts, std::size_t available,
                                                     membership_byte_refusal& bytes, membership_face_allowance& faces) {
    using namespace prism_coverage;
    workspace admitted(available, bytes);
    struct observe {
        roof_preparation_counts& counts;
        const workspace& admitted;
        ~observe() {
            if (admitted.peak() != 0)
                counts.validation_peak_bytes = static_cast<std::size_t>(counts.header.bytes) + admitted.peak();
        }
    } peak{counts, admitted};
    workspace::charge retained(admitted);
    try {
        retained.reserve(32768 + 256 * counts.header.records);
        const auto view = preparation.indexed_view();
        std::pmr::monotonic_buffer_resource storage;
        auto input = gather(preparation, view);
        membership_rect extent;
        if (auto failure = build_domains(fp, view, preparation.spaces(), input, admitted, retained, storage, extent))
            return failure;
        partition geometry(fp, view, preparation.spaces(), admitted, counts, faces);
        if (auto failure = build_partition(geometry, {input.footprints, input.rooms, extent}))
            return failure;
        retained.reserve(512 + 256 * geometry.pieces().size());
        findings checked;
        const auto limits = view.scope.limits.refinement.value_or(space_refinement_limits{});
        coverage_checks checks(admitted, counts, limits, geometry, checked, retained);
        try {
            checks.parents(fp, view, input.rooms);
            for (const auto& room : input.rooms) {
                auto& owner = geometry.owner(room.parent);
                owner.index.reset();
                owner.bytes.reset();
            }
            checks.peers(preparation.spaces());
        } catch (const refusal_error& error) {
            checked.add("prism coverage", refusal_of(error.detail));
        } catch (const paint::precision_error&) {
            checked.add("prism coverage", space_refusal{refusal_reason::geometry_not_representable});
        }
        return std::move(checked).take();
    } catch (const exhausted_workspace&) {
        return std::nullopt;
    } catch (const membership_cold_failure& failure) {
        require_memory(failure);
        return failure.reason().value_or(space_refusal{refusal_reason::geometry_not_representable});
    } catch (const refusal_error& error) {
        return refusal_of(error.detail);
    } catch (const paint::precision_error&) {
        return space_refusal{refusal_reason::geometry_not_representable};
    }
}

} // namespace khaoz::worlddata::map
