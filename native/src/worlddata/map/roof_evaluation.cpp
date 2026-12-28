#include "roof_evaluation.hpp"
#include "common/fp_scope.hpp"

#include "map_text.hpp"
#include "membership_cold_query.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum roof_prepare_status;

class header_charge {
  public:
    bool add(std::uint64_t units, std::uint64_t stride) noexcept {
        if (units > (maximum - bytes) / stride)
            return false;
        bytes += units * stride;
        return true;
    }

    static constexpr auto maximum = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    std::uint64_t bytes = 0;
};

bool charge_intent(header_charge& charge, roof_intent_view intent) noexcept {
    if (!charge.add(intent.roofs.size(), 512) || !charge.add(intent.links.size(), 512) ||
        !charge.add(intent.groups.size(), 512))
        return false;
    for (const auto& group : intent.groups)
        if (!charge.add(group.rooms.size(), 64))
            return false;
    for (const auto& link : intent.links) {
        if (!charge.add(link.rooms.size(), 64))
            return false;
        for (const auto& attached : link.groups)
            for (const auto& group : intent.groups)
                if (group.id == attached.id && !charge.add(group.rooms.size(), 64))
                    return false;
    }
    return true;
}

std::optional<roof_scene_header> scene_header(const roof_scene& scene,
                                              const membership_preparation& preparation) noexcept {
    // The released scene allowance uses the managed borrowed-input header, including its 64-bit scratch layout.
    constexpr auto exact_storage = 24 * (129 + 2) * 4 + 64;
    constexpr auto part_stride = 2 * 136 + 4 + 1;
    const auto& inventory = preparation.inventory();
    const auto records = preparation.records();
    const auto count = records.size();
    header_charge charge;
    if (count > header_charge::maximum / 16 || !charge.add(1, 4096 + exact_storage + 256) ||
        !charge.add(scene.view.surfaces.size(), 512) || (count != 0 && !charge.add(count, count * 16)) ||
        !charge.add(inventory.parts, part_stride) || !charge.add(inventory.prisms, 1))
        return std::nullopt;
    for (const auto* record : records)
        if (record != nullptr && (!charge.add(1, 4096) || !charge.add(utf16_length(record->id), 16)))
            return std::nullopt;
    if (!charge_intent(charge, scene.intent))
        return std::nullopt;
    const bool cells = std::ranges::any_of(inventory.patches, [](const auto& patch) { return patch.has_value(); });
    return roof_scene_header{
        charge.bytes,   0, static_cast<std::size_t>(cells), count, inventory.footprints, inventory.prisms,
        inventory.parts};
}

roof_prepare_status project(membership_prepare_status status) noexcept {
    switch (status) {
    case membership_prepare_status::complete:
        return complete_for_scope;
    case membership_prepare_status::invalid:
        return invalid;
    case membership_prepare_status::capacity_exceeded:
        return capacity_exceeded;
    case membership_prepare_status::not_representable:
        return not_representable;
    case membership_prepare_status::pose_not_built:
        return pose_not_built;
    }
    return invalid;
}

membership_status project(roof_prepare_status status) noexcept {
    switch (status) {
    case capacity_exceeded:
        return membership_status::capacity_exceeded;
    case not_representable:
        return membership_status::not_representable;
    case pose_not_built:
        return membership_status::pose_not_built;
    default:
        return membership_status::invalid;
    }
}

roof_prepare_result refuse(roof_prepare_status status, std::optional<roof_preparation_counts> counts = {},
                           std::optional<space_refusal> reason = {}) noexcept {
    return {status, {}, counts, {}, std::move(reason), {}};
}

roof_prepare_result refuse_capacity(const roof_preparation_counts& counts, roof_capacity detail) noexcept {
    return {capacity_exceeded, {}, counts, detail, {}, {}};
}

roof_prepare_result face_refusal(const roof_preparation_counts& counts, membership_face_capacity faces) noexcept {
    return refuse_capacity(counts,
                           {roof_capacity_limit::prepared_faces, faces.used + faces.asked, faces.limit, faces.used});
}

roof_prepare_result refuse_compilation(const roof_preparation_counts& counts,
                                       const membership_prepare_failure& failure) noexcept {
    if (failure.faces)
        return face_refusal(counts, *failure.faces);
    const auto status = failure.reason && failure.reason->detail.reason == refusal_reason::out_of_memory
                            ? native_out_of_memory
                            : project(failure.status);
    return refuse(status, counts, failure.reason);
}

void count_geometry(const membership_prepared_view& geometry, roof_preparation_counts& counts) noexcept {
    counts.unique_cell_products = geometry.cells().rows().size();
    counts.polygons = counts.unique_cell_products;
    counts.polygon_corners = 4 * counts.unique_cell_products;
    for (const auto& footprint : geometry.footprints()) {
        counts.unique_footprint_polygons += footprint.rectangles.size();
        for (const auto& bound : footprint.bounds)
            counts.failed_bound_associations += static_cast<std::size_t>(std::ranges::count_if(
                bound.by_cell, [](const auto& row) { return row.status != membership_status::resolved; }));
    }
    counts.polygons += counts.unique_footprint_polygons;
    counts.polygon_corners += 4 * counts.unique_footprint_polygons;
    for (const auto& prism : geometry.prisms()) {
        counts.polygons += prism.pieces.size();
        for (const auto& ring : prism.pieces)
            counts.polygon_corners += ring.vertices.size();
    }
    for (const auto& cell : geometry.cells().rows()) {
        counts.face_key_rows += cell.physical_faces;
        for (const auto& span : cell.spans)
            counts.span_triangles += span.faces.size();
    }
    for (const auto& opening : geometry.openings())
        counts.opening_faces += opening.triangles.faces.size();
    counts.opening_triangles = counts.opening_faces;
    counts.face_key_rows += counts.opening_faces;
    for (const auto& portal : geometry.portals())
        counts.portal_triangles += portal.bottom.size() + portal.top.size();
    counts.legacy_triangles = counts.plan.chart_faces;
    counts.triangles = counts.face_key_rows + counts.span_triangles + counts.legacy_triangles + counts.portal_triangles;
}

bool reference_less(const prefab_reference& a, const prefab_reference& b) noexcept {
    if (const auto scope = ordinal_compare(a.scope, b.scope); scope != 0)
        return scope < 0;
    if (const auto kind = ordinal_compare(a.kind, b.kind); kind != 0)
        return kind < 0;
    return ordinal_compare(a.id, b.id) < 0;
}

} // namespace

roof_evaluation_buffer::roof_evaluation_buffer(membership_prepared_view geometry, roof_intent intent)
    : geometry_(std::move(geometry)), intent_(std::move(intent)) {}

roof_prepare_result roof_evaluation_buffer::prepare(const roof_scene& scene, bool require_complete_policy) try {
    const fp::FpScope fp;
    // C++ storage limits are separate from the released logical scene allowance.
    constexpr auto unbounded = std::numeric_limits<std::size_t>::max();
    auto measured = membership_preparation::measure(scene.view, {unbounded, unbounded}, scene.complete_for_scope);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&measured))
        return refuse(project(failure->status), {}, failure->reason);
    auto& preparation = std::get<membership_preparation>(measured);
    const auto header = scene_header(scene, preparation);
    if (!header)
        return refuse(capacity_exceeded);
    roof_preparation_counts counts{};
    counts.header = *header;
    if (header->bytes > scene.limits.prepared_bytes)
        return refuse_capacity(counts,
                               {roof_capacity_limit::prepared_bytes, header->bytes, scene.limits.prepared_bytes});
    if (header->faces > scene.limits.prepared_faces)
        return refuse_capacity(counts,
                               {roof_capacity_limit::prepared_faces, header->faces, scene.limits.prepared_faces});
    if (const auto status = roof_intent::preflight(scene.intent); status != membership_prepare_status::complete)
        return refuse(project(status));
    if (const auto failure = preparation.preflight_geometry(fp))
        return refuse(project(failure->status), {}, failure->reason);
    if (require_complete_policy && header->prisms != 0)
        return {not_built, {}, counts, {}, {}, roof_unbuilt_stage::complete_prism_coverage};
    if (const auto failure = preparation.plan(&counts.plan))
        return refuse(project(failure->status), counts, failure->reason);
    membership_face_allowance face_allowance(scene.limits.prepared_faces);
    if (const auto failure = face_allowance.reserve(counts.plan.span_faces + counts.plan.chart_faces))
        return refuse_compilation(counts, *failure);
    auto built = std::move(preparation).finish(fp, &face_allowance);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
        return refuse_compilation(counts, *failure);
    auto& geometry = std::get<membership_prepared_view>(built);
    count_geometry(geometry, counts);
    return {scene.whole_world_complete ? whole_world_complete : complete_for_scope,
            roof_evaluation_buffer(std::move(geometry), roof_intent(scene.intent)),
            counts,
            {},
            {},
            {}};
} catch (const std::bad_alloc&) {
    return refuse(native_out_of_memory);
} catch (const std::length_error&) {
    return refuse(native_out_of_memory);
}

roof_evaluation_scratch::roof_evaluation_scratch(const roof_evaluation_buffer& buffer)
    : buffer_(buffer), observer_(buffer.geometry_), rows_(buffer.intent_.make_rows()) {}

roof_observation roof_evaluation_buffer::evaluate(membership_frame_point point, roof_mode mode,
                                                  roof_evaluation_scratch& scratch) const {
    require_roof_mode(mode);
    if (&scratch.buffer_ != this)
        throw std::invalid_argument("roof scratch has a different buffer");
    const auto observed = scratch.observer_.query(geometry_.source(), point);
    intent_.evaluate(observed, mode, scratch.rows_);
    return {observed.status, observed.space, observed.witness, scratch.rows_};
}

roof_policy_result evaluate_roof_policy(const roof_resources& resources, const roof_acquisition& acquired,
                                        membership_frame_point point, roof_mode mode) {
    require_roof_mode(mode);
    if (!acquired.view.has_effective_context || acquired.effective_digest != resources.digest)
        throw std::invalid_argument("roof policy has a different effective view");
    const membership_cold_view view(acquired.view);
    const auto query = query_cold_membership(view, point);
    const auto& observed = query.observation;
    std::vector<prefab_reference> roofs(resources.intent.roofs.begin(), resources.intent.roofs.end());
    std::vector<prefab_roof_link> links(resources.intent.links.begin(), resources.intent.links.end());
    std::ranges::sort(roofs, reference_less);
    std::ranges::stable_sort(links, ordinal_less{}, &prefab_roof_link::id);
    const roof_intent intent({roofs, resources.intent.groups, links});
    auto rows = intent.make_rows();
    intent.evaluate({observed.status, observed.space, observed.point, observed.witness}, mode, rows);
    return {observed.status, observed.space, observed.witness, std::move(rows), {}};
}

roof_policy_result evaluate_roof_policy(const roof_scene& scene, membership_frame_point point, roof_mode mode) {
    require_roof_mode(mode);
    const auto prepared = roof_evaluation_buffer::prepare(scene);
    if (!prepared.buffer)
        return {project(prepared.status), {}, scene.view.witness, {}, prepared.status};
    roof_evaluation_scratch scratch(*prepared.buffer);
    const auto result = prepared.buffer->evaluate(point, mode, scratch);
    return {result.status,
            result.space,
            result.witness,
            std::vector<roof_intent_row>(result.rows.begin(), result.rows.end()),
            {}};
}

} // namespace khaoz::worlddata::map
