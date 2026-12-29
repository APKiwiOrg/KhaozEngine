#include "membership_portal.hpp"

#include "membership_byte_sizes.hpp"

#include "filled.hpp"
#include "membership_chain.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <bit>

namespace khaoz::worlddata::map {

static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_portal_line) <= membership_byte_sizes::portal_line);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_portal_segment) <= membership_byte_sizes::band_segment);
static_assert(sizeof(exact_point) <= membership_byte_sizes::exact_point);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_band_segments) <= membership_byte_sizes::band);
static_assert(sizeof(membership_portal_bands::value_type) <= membership_byte_sizes::band_entry);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

std::optional<membership_prepare_failure> prepare_line(membership_portal_line& line, exact_xz a, exact_xz b,
                                                       std::size_t& bytes, membership_byte_refusal* byte_refusal) {
    line.start = a;
    line.end = b;
    auto status = exact_affine::edge(a, b, {}, line.equation);
    if (status == exact_status::capacity) {
        std::array<std::byte, exact_affine::storage_bytes> scratch;
        status = exact_affine::edge(a, b, scratch, line.equation);
        if (status != exact_status::ok)
            return precision;
        const auto stored = line.equation.stored_bytes();
        if (!reserve_membership_bytes(stored, 1, bytes, byte_refusal))
            return capacity;
        line.coefficients.resize(stored);
        status = exact_affine::edge(a, b, line.coefficients, line.equation);
    }
    return status == exact_status::ok ? std::nullopt : std::optional{precision};
}

using portal_point = std::variant<exact_point, membership_prepare_failure>;

membership_prepare_failure unresolved_chain(record_ref reference) noexcept {
    space_refusal reason{refusal_reason::space_chain_unresolved};
    reason.detail.record_id(reference.id).patch(reference.anchor);
    return {invalid, reason};
}

portal_point authored_point(const fp::FpScope& scope, const map_effective_view& view, const lattice_vertex& vertex,
                            std::int32_t units) {
    const auto* surface = view.surface(vertex.surface_id);
    if (surface == nullptr)
        return bad;
    exact_value authored_y, world_y;
    exact_xz xz;
    exact_value::make(units, 1, authored_y);
    if (frame_world(surface->ground.frame, vertex.address, xz) != exact_status::ok ||
        frame_metres(surface->ground.frame, authored_y, world_y) != exact_status::ok)
        return precision;
    const auto world = placed_point(scope, *surface, {xz.x, world_y, xz.z});
    const auto* point = prepared_geometry_value(world);
    return point == nullptr ? portal_point{precision} : portal_point{*point};
}

portal_point source_point(const map_effective_view& view, record_ref reference, const boundary_chain& chain,
                          const chain_vertex& vertex, const membership_patch_geometry& geometry) {
    if (vertex.vertex.surface_id != filled(chain.source_patch).surface_id)
        return unresolved_chain(reference);
    const auto demands = membership_chain_cells(view, chain, {&vertex, 1});
    if (const auto* failure = std::get_if<membership_prepare_failure>(&demands))
        return *failure;
    const auto& mask = std::get<membership_chain_demand>(demands).cells;
    std::optional<exact_point> result;
    const auto inspect = [&](const ground_vertex& candidate) {
        if (candidate.address == vertex.vertex.address) {
            if (result && *result != candidate.exact)
                return false;
            result = candidate.exact;
        }
        return true;
    };
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    for (std::size_t row = 0; row < 64; ++row) {
        auto bits = mask.rows[row];
        while (bits != 0) {
            const auto column = static_cast<std::size_t>(std::countr_zero(bits));
            const auto cell = patch_coordinates(geometry.patch(), static_cast<std::int32_t>(row * 64 + column));
            bits &= bits - 1;
            for (const auto offset : {patch_cell{0, 0}, patch_cell{1, 0}, patch_cell{0, 1}, patch_cell{1, 1}}) {
                ground_vertex corner;
                if (!geometry.corner({cell.x + offset.x, cell.z + offset.z}, corner) || !inspect(corner))
                    return precision;
            }
            if (!patch_present(geometry.patch(), cell))
                continue;
            std::size_t count = 0;
            if (!geometry.parents(cell, parents, count))
                return precision;
            for (const auto& parent : std::span{parents}.first(count)) {
                std::size_t boundary_size = 0;
                if (!geometry.boundary(cell, parent, boundary, boundary_size))
                    return precision;
                if (!std::ranges::all_of(std::span{boundary}.first(boundary_size), inspect))
                    return bad;
            }
        }
    }
    return result ? portal_point{*result} : portal_point{unresolved_chain(reference)};
}

std::optional<membership_prepare_failure> chain_segments(const fp::FpScope& scope, const map_effective_view& view,
                                                         record_ref reference, const membership_inventory& inventory,
                                                         const membership_cells& cells, std::size_t& bytes,
                                                         std::vector<membership_portal_segment>& segments,
                                                         membership_byte_refusal* byte_refusal,
                                                         membership_geometry_counts* counts) {
    const auto read = view.record(reference);
    const auto* chain = read.record == nullptr ? nullptr : std::get_if<boundary_chain>(&read.record->value);
    if (chain == nullptr)
        return membership_prepare_failure{invalid, record_refusal(reference, read, "MapBoundaryChain")};
    const auto length = chain->vertices.size() - 1;
    if (!reserve_membership_bytes(length, membership_byte_sizes::band_segment, bytes, byte_refusal))
        return capacity;
    segments.resize(length);
    std::optional<membership_patch_geometry> source;
    if (chain->source_patch) {
        const auto* patch = view.read(*chain->source_patch);
        if (patch == nullptr)
            return bad;
        const auto owner = static_cast<std::size_t>(patch - view.reads.data());
        if (!inventory.patches[owner])
            return bad;
        const auto& ground = *inventory.patches[owner];
        const auto selected = submission_anchor_of(ground);
        const auto* anchor = prepared_geometry_value(selected);
        if (anchor == nullptr)
            return precision;
        source.emplace(scope, ground, *anchor);
    }
    const auto point = [&](std::size_t vertex) -> portal_point {
        const auto& row = chain->vertices[vertex];
        if (!source)
            return authored_point(scope, view, row.vertex, row.height_units.value_or(0));
        const auto local = source_point(view, reference, *chain, row, *source);
        if (const auto* failure = std::get_if<membership_prepare_failure>(&local))
            return *failure;
        const auto world = placed_point(scope, *view.surface(row.vertex.surface_id), std::get<exact_point>(local));
        const auto* placed = prepared_geometry_value(world);
        return placed == nullptr ? portal_point{precision} : portal_point{*placed};
    };
    // The whole chain resolves before any segment is built, so a later vertex wins over an earlier segment.
    if (byte_refusal != nullptr &&
        !reserve_membership_bytes(chain->vertices.size(), membership_byte_sizes::exact_point, bytes, byte_refusal))
        return capacity;
    std::vector<exact_point> points;
    points.reserve(chain->vertices.size());
    for (std::size_t i = 0; i < chain->vertices.size(); ++i) {
        const auto found = point(i);
        if (const auto* failure = std::get_if<membership_prepare_failure>(&found))
            return *failure;
        points.push_back(std::get<exact_point>(found));
    }
    for (std::size_t i = 0; i < length; ++i) {
        const auto a = points[i], b = points[i + 1];
        auto& segment = segments[i];
        if (const auto failure = prepare_line(segment.line, horizontal(a), horizontal(b), bytes, byte_refusal))
            return failure;
        const auto requested = membership_chain_cells(view, *chain, chain->vertices.subspan(i, 2));
        if (const auto* failure = std::get_if<membership_prepare_failure>(&requested))
            return *failure;
        const auto& demand = std::get<membership_chain_demand>(requested);
        if (demand.read) {
            for (std::size_t z = 0; z < 64; ++z) {
                auto bits = demand.cells.rows[z];
                while (bits != 0) {
                    const auto x = static_cast<std::size_t>(std::countr_zero(bits));
                    const auto rank = cells.find({*demand.read, static_cast<std::int32_t>(z * 64 + x)});
                    if (rank == no_membership_cell || segment.cell_count == segment.cells.size())
                        return bad;
                    segment.cells[segment.cell_count++] = rank;
                    bits &= bits - 1;
                }
            }
        }
        // The released height plane of a segment with no horizontal run has no divisor.
        if (horizontal(a) == horizontal(b)) {
            space_refusal reason{refusal_reason::geometry_not_representable};
            reason.detail.field_path("D").actual_integer(0).operation("Membership.PreparePlane");
            return membership_prepare_failure{not_representable, reason};
        }
        exact_value one;
        exact_value::make(1, 1, one);
        const auto third = a.x != b.x ? exact_point{a.x, a.y, a.z == exact_value{} ? one : exact_value{}}
                                      : exact_point{a.x == exact_value{} ? one : exact_value{}, a.y, a.z};
        const auto triangle = std::array{a, b, third};
        const auto status =
            prepare_faces(scope, {&triangle, 1}, {&segment.height, 1}, segment.coefficients, bytes, byte_refusal);
        if (status != complete)
            return membership_prepare_failure{status, {}};
        if (counts != nullptr) {
            ++counts->portal_triangles;
            ++counts->triangles;
        }
    }
    if (byte_refusal != nullptr)
        bytes += points.size() * membership_byte_sizes::exact_point;
    return std::nullopt;
}

} // namespace

bool membership_portal_line::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    return start != end && between(point.x, start.x, end.x) && between(point.z, start.z, end.z) &&
           equation.side(scope, point) == 0;
}

bool membership_prepared_portal::incident(const fp::FpScope& scope, exact_xz point) const noexcept {
    return std::ranges::any_of(interval, [&](const auto& segment) { return segment.contains(scope, point); });
}

const membership_portal_segment* membership_prepared_portal::select(const fp::FpScope& scope,
                                                                    std::span<const membership_portal_segment> segments,
                                                                    exact_xz point) noexcept {
    for (std::size_t i = 0; i < segments.size(); ++i)
        if (segments[i].line.contains(scope, point) && (segments[i].line.end != point || i + 1 == segments.size()))
            return &segments[i];
    return nullptr;
}

membership_portal_result prepare_portal(const fp::FpScope& scope, const map_effective_view& view,
                                        const topology_record& record, const portal_prism_spaces& prisms,
                                        membership_portal_bands& bands, const membership_inventory& inventory,
                                        const membership_cells& cells, std::size_t& bytes,
                                        membership_byte_refusal* byte_refusal, membership_geometry_counts* counts) {
    const auto& portal = std::get<cave_portal>(record.value);
    membership_prepared_portal result{&record, prisms.contains_endpoint(portal), {}, {}, {}, {}, {}};
    const auto segment_count = portal.interval.size() - 1;
    if (!reserve_membership_bytes(segment_count, membership_byte_sizes::portal_line, bytes, byte_refusal))
        return capacity;
    result.interval.resize(segment_count);
    const auto endpoint = [&](const lattice_vertex& vertex) -> lattice_result<exact_xz> {
        const auto* surface = view.surface(vertex.surface_id);
        if (surface == nullptr)
            return refusal(refusal_reason::reference_missing).surface_id(vertex.surface_id);
        const auto pose = pose_for(surface->pose);
        return surface_vertex(scope, surface->ground.frame, pose_ptr(pose), vertex.address);
    };
    auto first = endpoint(portal.interval.front());
    for (std::size_t i = 0; i < result.interval.size(); ++i) {
        auto last = endpoint(portal.interval[i + 1]);
        const auto* a = prepared_geometry_value(first);
        const auto* b = prepared_geometry_value(last);
        if (a == nullptr || b == nullptr)
            return precision;
        if (const auto failure = prepare_line(result.interval[i], *a, *b, bytes, byte_refusal))
            return *failure;
        first = std::move(last);
    }
    if (!result.ignored) {
        const auto bind = [&](record_ref reference, std::shared_ptr<const membership_band_segments>& destination)
            -> std::optional<membership_prepare_failure> {
            const auto held = bands.find(reference);
            if (held != bands.end()) {
                destination = held->second;
                if (counts != nullptr) {
                    counts->portal_triangles += destination->size();
                    counts->triangles += destination->size();
                }
                return std::nullopt;
            }
            constexpr auto storage = membership_byte_sizes::band + membership_byte_sizes::band_entry +
                                     membership_byte_sizes::tree_links + membership_byte_sizes::shared_control;
            if (!reserve_membership_bytes(1, storage, bytes, byte_refusal))
                return capacity;
            membership_band_segments made;
            if (const auto failure =
                    chain_segments(scope, view, reference, inventory, cells, bytes, made, byte_refusal, counts))
                return failure;
            destination = std::make_shared<const membership_band_segments>(std::move(made));
            bands.emplace(reference, destination);
            return std::nullopt;
        };
        if (const auto failure = bind(portal.band_bottom, result.lower_band))
            return *failure;
        result.bottom = *result.lower_band;
        if (portal.band_top) {
            if (const auto failure = bind(*portal.band_top, result.upper_band))
                return *failure;
            result.top = *result.upper_band;
        }
    }
    return result;
}

} // namespace khaoz::worlddata::map
