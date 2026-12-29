#include "water_aperture.hpp"

#include "ground_vertices.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"
#include "water_diagnostics.hpp"
#include "water_opening.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <optional>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct address_less {
    bool operator()(const lattice_address& a, const lattice_address& b) const noexcept {
        return std::tie(a.x, a.z, a.denominator) < std::tie(b.x, b.z, b.denominator);
    }
};

water_relation_failure invalid(reason code, std::string_view record, std::string message) {
    space_refusal finding{code};
    finding.detail.record_id(record);
    return {std::move(finding), std::move(message)};
}

water_relation_failure missing_record(record_ref reference, space_lookup_record read, std::string_view expected) {
    return {record_refusal(reference, read, expected), "missing geometry: record '" + std::string(reference.id) + "' " +
                                                           water_patch_name(reference.anchor) + " (" +
                                                           std::string(water_patch_status(read.status)) + ")"};
}

water_relation_failure overflow(record_ref reference) {
    auto failed = invalid(reason::geometry_not_representable, reference.id, "aperture is not representable");
    failed.finding.arithmetic_cause = true;
    failed.finding.detail.patch(reference.anchor);
    failed.narrow_aperture = true;
    return failed;
}

struct chain_source {
    const effective_surface* surface;
    std::map<lattice_address, exact_point, address_less> vertices;
};

using chain_source_result = std::variant<chain_source, water_relation_failure>;
using chain_result = std::variant<std::vector<exact_point>, water_relation_failure>;

water_relation_failure chain_invalid(record_ref reference, std::string_view detail, bool missing = false) {
    auto message = std::string(missing ? "missing geometry: chain '" : "invalid: chain '") + std::string(reference.id) +
                   "' " + water_patch_name(reference.anchor) + " (" + std::string(detail) + ")";
    auto result = invalid(reason::space_chain_unresolved, reference.id, std::move(message));
    result.finding.detail.patch(reference.anchor).resolution_status(missing ? 1 : 2);
    return result;
}

water_relation_failure chain_precision(record_ref reference) {
    auto result = chain_invalid(reference, "chain geometry is not representable");
    result.finding.detail = refusal(reason::geometry_not_representable)
                                .record_id(reference.id)
                                .operation("ResolveChain")
                                .resolution_status(2);
    result.finding.arithmetic_cause = true;
    return result;
}

chain_source_result read_source(const fp::FpScope& scope, const map_effective_view& view, record_ref reference,
                                patch_key_view key) {
    const auto* surface = view.surface(key.surface_id);
    const auto found = view.patch(key);
    if (found.status != surface_patch_status::present || found.payload == nullptr || surface == nullptr)
        return chain_invalid(reference,
                             "unresolved surface patch '" + water_patch_name(key) + "' (" +
                                 std::string(water_patch_status(found.status)) + ")",
                             true);
    const auto validated = validate_ground(surface->ground, *found.payload);
    const auto* ground = std::get_if<validated_ground>(&validated);
    if (ground == nullptr) {
        auto result = chain_invalid(reference, "invalid source patch");
        if (const auto* failure = std::get_if<refusal>(&validated))
            result.finding.detail = *failure;
        return result;
    }
    const auto anchored = submission_anchor_of(*ground);
    const auto* anchor = std::get_if<submission_anchor>(&anchored);
    if (anchor == nullptr)
        return chain_precision(reference);
    const membership_patch_geometry geometry(scope, *ground, *anchor);
    const auto& patch = geometry.patch();
    chain_source source{surface, {}};
    const auto add = [&](const ground_vertex& vertex) -> std::optional<water_relation_failure> {
        const auto [place, inserted] = source.vertices.try_emplace(vertex.address, vertex.exact);
        if (!inserted)
            if (const auto failure = check_shared_vertex(place->second, vertex, patch.key); failure) {
                auto error = chain_invalid(reference, "inconsistent exact height for shared surface vertex");
                error.finding.detail = *failure;
                return error;
            }
        return std::nullopt;
    };
    static constexpr std::array offsets{patch_cell{0, 0}, patch_cell{1, 0}, patch_cell{0, 1}, patch_cell{1, 1}};
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    for (std::int32_t z = 0; z < patch.rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < patch.rectangle.width; ++x) {
            const patch_cell cell{x, z};
            for (const auto offset : offsets) {
                ground_vertex corner;
                if (!geometry.corner({cell.x + offset.x, cell.z + offset.z}, corner))
                    return chain_precision(reference);
                if (auto error = add(corner))
                    return std::move(*error);
            }
            if (!patch_present(patch, cell))
                continue;
            std::size_t count = 0;
            if (!geometry.parents(cell, parents, count))
                return chain_precision(reference);
            for (const auto& parent : std::span(parents).first(count)) {
                std::size_t corners = 0;
                if (!geometry.boundary(cell, parent, boundary, corners))
                    return chain_precision(reference);
                for (const auto& vertex : std::span(boundary).first(corners))
                    if (auto error = add(vertex))
                        return std::move(*error);
            }
        }
    }
    return source;
}

chain_result resolve_chain(const fp::FpScope& scope, const map_effective_view& view, record_ref reference) {
    const auto read = view.record(reference);
    const auto* chain = read.record == nullptr ? nullptr : std::get_if<boundary_chain>(&read.record->value);
    if (chain == nullptr)
        return missing_record(reference, read, "MapBoundaryChain");
    const auto authored = chain->kind == chain_kind::authored;
    if ((!authored && chain->kind != chain_kind::surface_edge) || chain->vertices.size() < 2 ||
        chain->vertices.size() > 4097 || authored == chain->source_patch.has_value())
        return chain_invalid(reference, "invalid chain kind, source patch or vertex sequence");

    std::optional<chain_source> source;
    if (const auto& key = chain->source_patch; key) {
        auto attempt = read_source(scope, view, reference, *key);
        if (auto* failure = std::get_if<water_relation_failure>(&attempt))
            return std::move(*failure);
        source.emplace(std::move(std::get<chain_source>(attempt)));
    }
    std::vector<exact_point> points;
    points.reserve(chain->vertices.size());
    for (const auto& row : chain->vertices) {
        if (authored != row.height_units.has_value())
            return chain_invalid(reference, "chain height kind mismatch");
        const effective_surface* surface;
        exact_point point{};
        if (const auto& indexed = source; indexed) {
            const auto vertex = indexed->vertices.find(row.vertex.address);
            if (indexed->surface->ground.id != row.vertex.surface_id || vertex == indexed->vertices.end())
                return chain_invalid(reference, "chain source vertex is not a surface edge vertex");
            surface = indexed->surface;
            point = vertex->second;
        } else {
            surface = view.surface(row.vertex.surface_id);
            if (surface == nullptr)
                return chain_invalid(reference, "unresolved chain surface", true);
            exact_xz local;
            exact_value units, height;
            if (!row.height_units ||
                frame_world(surface->ground.frame, row.vertex.address, local) != exact_status::ok ||
                exact_value::make(*row.height_units, 1, units) != exact_status::ok ||
                frame_metres(surface->ground.frame, units, height) != exact_status::ok)
                return chain_precision(reference);
            point = {local.x, height, local.z};
        }
        const auto world = placed_point(scope, *surface, point);
        if (const auto* position = std::get_if<exact_point>(&world)) {
            points.push_back(*position);
        } else {
            auto error = chain_precision(reference);
            if (const auto* causal = std::get_if<refusal>(&world))
                error.finding.detail = *causal;
            return error;
        }
    }
    return points;
}

water_aperture_result wall_aperture(const fp::FpScope& scope, const map_effective_view& view,
                                    const water_aperture& fact, const cave_portal& portal,
                                    std::vector<record_ref> provenance) {
    auto bottom_read = resolve_chain(scope, view, portal.band_bottom);
    if (auto* error = std::get_if<water_relation_failure>(&bottom_read))
        return std::move(*error);
    provenance.push_back(portal.band_bottom);
    const auto& bottom = std::get<std::vector<exact_point>>(bottom_read);

    std::vector<exact_point> top;
    if (const auto& bound = portal.band_top; bound) {
        auto top_read = resolve_chain(scope, view, *bound);
        if (auto* error = std::get_if<water_relation_failure>(&top_read))
            return std::move(*error);
        provenance.push_back(*bound);
        top = std::move(std::get<std::vector<exact_point>>(top_read));
    }

    const auto portal_name = ": portal '" + std::string(fact.record.id) + "'";
    const auto invalid_interval = [&] {
        auto error =
            invalid(reason::geometry_vertex_sequence_invalid, fact.record.id, "invalid vertex sequence" + portal_name);
        error.finding.detail.field_path("Interval").actual_count(static_cast<std::int64_t>(portal.interval.size()));
        if (portal.interval.size() < 2)
            error.finding.detail.minimum_integer(2);
        return error;
    };
    std::vector<exact_xz> interval;
    interval.reserve(portal.interval.size());
    for (const auto& vertex : portal.interval) {
        const auto* surface = view.surface(vertex.surface_id);
        if (surface == nullptr) {
            auto error = invalid(reason::reference_missing, fact.record.id, "missing geometry: surface");
            error.finding.detail.surface_id(vertex.surface_id);
            return error;
        }
        exact_xz local;
        if (frame_world(surface->ground.frame, vertex.address, local) != exact_status::ok)
            return overflow(fact.record);
        if (const auto pose = pose_for(surface->pose); pose) {
            const auto world = pose->xz(scope, local);
            if (const auto* point = std::get_if<exact_xz>(&world))
                local = *point;
            else if (const auto* finding = std::get_if<refusal>(&world)) {
                auto error = invalid(finding->reason, fact.record.id, "interval vertex cannot be placed");
                error.finding.detail = *finding;
                return error;
            } else {
                return overflow(fact.record);
            }
        }
        interval.push_back(local);
    }
    const auto same = [](exact_xz location, const exact_point& vertex) {
        return location == exact_xz{vertex.x, vertex.z};
    };
    if (interval.size() < 2 || !std::ranges::equal(interval, bottom, same) ||
        (!top.empty() && !std::ranges::equal(interval, top, same)))
        return invalid_interval();
    if (top.empty()) {
        for (const auto owner : {fact.from, fact.to}) {
            const auto row = view.record(owner);
            const auto* space = row.record == nullptr ? nullptr : std::get_if<space_record>(&row.record->value);
            if (space == nullptr)
                return missing_record(owner, row, "MapSpaceDoc");
            if (space->kind != space_kind::exterior) {
                auto error =
                    invalid(reason::space_portal_open_top_invalid, fact.record.id, "invalid open top" + portal_name);
                error.finding.detail.field_path("BandTop");
                return error;
            }
        }
    }

    auto least = bottom.front().y;
    for (std::size_t i = 0; i < bottom.size(); ++i) {
        least = std::min(least, bottom[i].y);
        if (!top.empty()) {
            exact_value height;
            if (top[i].y.subtract(bottom[i].y, height) != exact_status::ok)
                return overflow(fact.record);
            if (height.sign() <= 0) {
                auto error = invalid(reason::space_portal_height_invalid, fact.record.id,
                                     "invalid aperture height" + portal_name);
                error.finding.detail.index(static_cast<std::int32_t>(i)).actual_number(height.to_double(scope));
                return error;
            }
        }
        if (i != 0) {
            exact_value dx, dz;
            if (bottom[i].x.subtract(bottom[i - 1].x, dx) != exact_status::ok ||
                bottom[i].z.subtract(bottom[i - 1].z, dz) != exact_status::ok)
                return overflow(fact.record);
            if (dx.sign() == 0 && dz.sign() == 0) {
                auto error = invalid(reason::geometry_vertex_sequence_invalid, fact.record.id,
                                     "invalid repeated aperture vertex" + portal_name);
                error.finding.detail.index(static_cast<std::int32_t>(i)).field_path("Interval");
                return error;
            }
        }
    }
    return water_aperture_bottom{least, std::move(provenance)};
}

} // namespace

water_aperture_result compile_water_aperture(const fp::FpScope& scope, const map_effective_view& view,
                                             const water_aperture& aperture,
                                             scene_acquisition_admission::workspace* work) {
    const auto source = view.record(aperture.record);
    if (source.record == nullptr)
        return missing_record(aperture.record, source, "MapTopologyRecord");
    std::vector provenance{aperture.record};
    if (const auto& link = aperture.link; link) {
        const auto relation = view.record(*link);
        if (relation.record == nullptr || !std::holds_alternative<vertical_link>(relation.record->value))
            return missing_record(*link, relation, "MapVerticalLink");
        provenance.push_back(*link);
    }

    if (const auto* portal = std::get_if<cave_portal>(&source.record->value))
        return wall_aperture(scope, view, aperture, *portal, std::move(provenance));
    if (const auto* opening = std::get_if<horizontal_opening>(&source.record->value)) {
        if (!aperture.link) {
            auto error = invalid(reason::reference_missing, aperture.record.id, "missing geometry: vertical link");
            error.finding.detail.patch(aperture.record.anchor).subject_kind("vertical link");
            return error;
        }
        std::optional<scene_acquisition_admission::workspace> preparation;
        if (work)
            preparation.emplace(work->subscope());
        auto plane = water_opening_plane(scope, view, aperture.record, *opening, preparation ? &*preparation : nullptr);
        if (auto* error = std::get_if<water_relation_failure>(&plane)) {
            const auto code = error->finding.detail.reason;
            if (code != reason::patch_unavailable && code != reason::reference_missing) {
                error->detail =
                    "invalid aperture: opening '" + std::string(aperture.record.id) + "' (" + error->detail + ")";
                error->finding.detail.resolution_status(2);
            }
            return std::move(*error);
        }
        const auto& triangles = std::get<std::vector<surface_triangle>>(plane);
        if (triangles.empty()) {
            auto error = invalid(reason::patch_unavailable, aperture.record.id, "missing geometry: aperture");
            error.finding.detail.patch(aperture.record.anchor);
            return error;
        }
        auto first = triangles.front().front();
        auto last = first;
        for (const auto& triangle : triangles)
            for (const auto& point : triangle) {
                first = {std::min(first.x, point.x), std::min(first.y, point.y), std::min(first.z, point.z)};
                last = {std::max(last.x, point.x), std::max(last.y, point.y), std::max(last.z, point.z)};
            }
        exact_value width, depth;
        if (last.x.subtract(first.x, width) != exact_status::ok || last.z.subtract(first.z, depth) != exact_status::ok)
            return overflow(aperture.record);
        return water_aperture_bottom{first.y, std::move(provenance)};
    }
    auto error = invalid(reason::reference_kind_mismatch, aperture.record.id, "invalid aperture record");
    error.finding.detail.patch(aperture.record.anchor)
        .record_type(record_type_name(source.record->value))
        .subject_kind("aperture");
    return error;
}

} // namespace khaoz::worlddata::map
