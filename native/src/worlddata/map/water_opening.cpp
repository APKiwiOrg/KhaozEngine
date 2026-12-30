#include "water_opening.hpp"

#include "ground_vertices.hpp"
#include "membership_patch_geometry.hpp"
#include "space_links.hpp"
#include "water_diagnostics.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct vertex_less {
    bool operator()(lattice_address first, lattice_address second) const noexcept {
        return std::tie(first.z, first.x, first.denominator) < std::tie(second.z, second.x, second.denominator);
    }
};

space_refusal problem(refusal_reason reason, record_ref reference, patch_key_view patch) {
    space_refusal finding(reason);
    finding.detail.record_id(reference.id).surface_id(patch.surface_id).patch(patch);
    return finding;
}

water_relation_failure precision(record_ref reference, patch_key_view patch,
                                 std::optional<std::int32_t> slot = std::nullopt) {
    auto finding = problem(refusal_reason::geometry_not_representable, reference, patch);
    if (slot)
        finding.detail.slot_cell(*slot);
    const auto text =
        slot ? "opening plane normal is not representable" : "opening plane geometry is not representable";
    return {std::move(finding), text};
}

std::optional<water_relation_failure> check_cell(record_ref reference, const membership_patch_geometry& geometry,
                                                 std::int32_t slot, bool duplicate, patch_cell cell) {
    using reason = refusal_reason;
    if (slot >= 0 && slot < 4096 && patch_has_cell(geometry.patch(), cell) && !duplicate &&
        !patch_present(geometry.patch(), cell))
        return std::nullopt;
    const bool outside_slot = slot < 0 || slot >= 4096;
    const auto code = outside_slot                              ? reason::value_outside_range
                      : !patch_has_cell(geometry.patch(), cell) ? reason::surface_address_out_of_patch
                      : duplicate                               ? reason::identity_duplicate
                                                                : reason::space_opening_cells_invalid;
    auto finding = problem(code, reference, geometry.patch().key);
    finding.detail.slot_cell(slot).field_path("SlotCells").cell_x(cell.x).cell_z(cell.z).actual_integer(slot);
    if (outside_slot)
        finding.detail.minimum_integer(0).maximum_integer(4095);
    return water_relation_failure{std::move(finding), "opening must name distinct absent cells in its patch"};
}

} // namespace

water_opening_result water_opening_plane(const fp::FpScope& scope, const map_effective_view& view, record_ref reference,
                                         const horizontal_opening& opening,
                                         scene_acquisition_admission::workspace* work) {
    using reason = refusal_reason;
    const auto read = view.patch(opening.patch);
    if (read.payload == nullptr) {
        space_refusal finding{reason::patch_unavailable};
        finding.detail.record_id(reference.id).patch(opening.patch);
        finding.patch_status = read.status;
        return water_relation_failure{std::move(finding), "missing geometry: opening '" + std::string(reference.id) +
                                                              "' patch " + water_patch_name(opening.patch) + " (" +
                                                              std::string(water_patch_status(read.status)) + ")"};
    }

    const auto* surface = view.surface(opening.patch.surface_id);
    if (surface == nullptr)
        return water_relation_failure{problem(reason::reference_missing, reference, opening.patch),
                                      "missing geometry: surface"};
    auto valid = validate_ground(surface->ground, *read.payload);
    const auto* source = std::get_if<validated_ground>(&valid);
    if (source == nullptr) {
        space_refusal finding{reason::geometry_not_representable};
        if (const auto* refused = std::get_if<refusal>(&valid))
            finding.detail = *refused;
        return water_relation_failure{std::move(finding), "invalid opening source patch"};
    }

    const auto& patch = source->patch();
    if (opening.patch != patch.key || opening.slot_cells.empty()) {
        const auto matches = opening.patch == patch.key;
        auto finding = problem(matches ? reason::value_outside_range : reason::authored_ownership_mismatch, reference,
                               opening.patch);
        finding.detail.actual_anchor(patch.key).field_path(matches ? "SlotCells" : "Patch");
        if (matches)
            finding.detail.minimum_integer(1).actual_count(0);
        return water_relation_failure{std::move(finding), "opening must name absent cells in its patch"};
    }

    if (work) {
        constexpr std::uint64_t face_bytes = 512;
        const auto faces = 4U * opening.slot_cells.size();
        work->reserve_compilation(faces, face_bytes * faces);
    }
    const auto anchored = submission_anchor_of(*source);
    const auto* anchor = std::get_if<submission_anchor>(&anchored);
    if (anchor == nullptr)
        return precision(reference, patch.key);
    const membership_patch_geometry geometry(scope, *source, *anchor);
    std::vector<std::int32_t> slots(opening.slot_cells.begin(), opening.slot_cells.end());
    std::ranges::sort(slots);
    std::vector<surface_triangle> triangles;
    triangles.reserve(slots.size() * max_cell_triangles);
    std::map<lattice_address, exact_point, vertex_less> vertices;
    const auto flip = surface->ground.frame.lattice.rows == row_direction::positive_z;
    std::optional<std::int32_t> previous;
    for (const auto slot : slots) {
        const auto coordinates = patch_coordinates(patch, slot);
        if (auto failure = check_cell(reference, geometry, slot, previous == slot, coordinates))
            return std::move(*failure);
        previous = slot;

        std::array<membership_parent_vertices, max_cell_triangles> parents;
        std::size_t count = 0;
        if (!geometry.parents(coordinates, parents, count))
            return precision(reference, patch.key);
        for (const auto& parent : std::span(parents).first(count)) {
            const auto& a = parent.corners[0];
            const auto& b = parent.corners[flip ? 2 : 1];
            const auto& c = parent.corners[flip ? 1 : 2];
            if (!membership_normal(scope, a, b, c, true))
                return precision(reference, patch.key, slot);
            for (const auto* point : std::array{&a, &b, &c}) {
                const auto [entry, inserted] = vertices.try_emplace(point->address, point->exact);
                if (!inserted) {
                    if (const auto failed = check_shared_vertex(entry->second, *point, patch.key); failed) {
                        space_refusal unable{failed->reason};
                        unable.detail = *failed;
                        unable.detail.record_id(reference.id);
                        return water_relation_failure{std::move(unable),
                                                      "inconsistent exact height for shared opening vertex"};
                    }
                }
            }
            triangles.push_back({a.exact, b.exact, c.exact});
        }
    }
    return triangles;
}

} // namespace khaoz::worlddata::map
