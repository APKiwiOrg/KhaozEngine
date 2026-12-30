#include "water_containment.hpp"

#include "map_text.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "surface_records.hpp"
#include "water_diagnostics.hpp"
#include "water_footprint_overlap.hpp"

#include <array>
#include <memory_resource>
#include <set>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

space_refusal cover_failure(reason code, std::string_view body, record_ref cover) {
    space_refusal finding(code);
    finding.detail.entity_id(body).record_id(cover.id).patch(cover.anchor);
    return finding;
}

space_refusal coverage_failure(reason code, std::string_view body, const std::vector<std::string_view>& covered) {
    space_refusal finding(code);
    finding.detail.entity_id(body).source_ids(
        std::make_shared<const std::vector<std::string>>(covered.begin(), covered.end()));
    return finding;
}

bool meets_occupied(const fp::FpScope& scope, std::span<const water_occupied_outline> footprints,
                    water_domain_shape& shape, water_pair_budget& pairs, std::pmr::memory_resource& memory) {
    for (const auto& footprint : footprints) {
        for (auto& piece : shape.pieces) {
            for (const auto& part : piece.convex_parts(scope, pairs)) {
                pairs.charge(1);
                water_exact_storage storage(memory);
                if (!water_geometry::clip_to_convex(storage, {part.ring, footprint.ring}).empty())
                    return true;
            }
        }
    }
    return false;
}

bool meets_rectangle(const fp::FpScope& scope, const water_footprint_rect& rectangle, water_footprint_overlap& overlap,
                     water_pair_budget& pairs, std::pmr::memory_resource& memory) {
    const auto& bounds = rectangle.cells;
    const std::array rects{water_rect{bounds.min_x, bounds.min_z, bounds.max_x, bounds.max_z}};
    water_pair_budget valid;
    auto result = compile_water_domain(scope, {rectangle.frame.lattice, rects, {}}, nullptr, valid, memory);
    if (auto* footprint = std::get_if<water_domain_shape>(&result))
        return overlap.meets(scope, *footprint, pairs, memory);
    const auto& refusal = std::get<water_domain_failure>(result).findings.front();
    throw refusal_error(refusal);
}

} // namespace

void check_water_containment(const fp::FpScope& scope, const map_effective_view& view,
                             const water_containment_request& request, water_domain_shape& shape,
                             water_footprints& declaration, const water_containment_geometry& geometry,
                             std::optional<water_connectivity>& graph, water_pair_budget& pairs,
                             water_containment_report& result, scene_acquisition_admission::workspace* work) {
    const auto body = request.body;
    const std::string label = "water body '" + std::string(body) + "'";
    const bool effective = static_cast<bool>(geometry.occupied);
    std::optional<water_relation_failure> unavailable;
    std::set<std::string_view, ordinal_less> seen;
    std::vector<std::string_view> covered;
    const auto fail = [&](water_relation_failure failure) {
        result.complete = false;
        result.findings.push_back(std::move(failure));
    };
    const auto unverified = [&](water_relation_failure failure) {
        failure.detail = label + ": unverified (" + failure.detail + ")";
        if (!failure.finding.detail.has(refusal_field::owner_id))
            failure.finding.detail.owner_id(body);
        fail(std::move(failure));
    };
    for (const auto cover : request.covers) {
        const auto match = view.record(cover);
        if (match.record == nullptr) {
            bool missing =
                match.status == surface_patch_status::missing || match.status == surface_patch_status::known_empty;
            if (!effective && !missing && match.status == surface_patch_status::unloaded) {
                const auto proven = declaration.proves_absent(cover.anchor);
                const auto* absent = std::get_if<bool>(&proven);
                if (absent == nullptr)
                    throw paint::precision_error{};
                missing = *absent;
            }
            if (!effective && missing) {
                auto finding = cover_failure(reason::reference_missing, body, cover);
                finding.patch_status = match.status;
                finding.expected_record_type = "MapSpaceDoc";
                result.findings.push_back(
                    {std::move(finding), label + ": cover '" + std::string(cover.id) + "' is not a space"});
            } else if (!unavailable) {
                auto finding = cover_failure(reason::patch_unavailable, body, cover);
                finding.patch_status = match.status;
                auto detail = "cover '" + std::string(cover.id) + "'";
                if (effective)
                    detail += " " + water_patch_name(cover.anchor);
                detail += " is ";
                detail += water_patch_status(match.status);
                unavailable.emplace(water_relation_failure{std::move(finding), std::move(detail)});
            }
            continue;
        }
        const auto* space = std::get_if<space_record>(&match.record->value);
        if (space == nullptr) {
            auto finding = cover_failure(reason::reference_kind_mismatch, body, cover);
            finding.expected_record_type = "MapSpaceDoc";
            finding.detail.record_type(record_type_name(match.record->value));
            result.findings.push_back(
                {std::move(finding), label + ": cover '" + std::string(cover.id) + "' is not a space"});
        } else if (const auto& alias = space->alias_of; alias) {
            auto finding = cover_failure(reason::water_covers_alias, body, cover);
            finding.detail.space_id(alias->id);
            result.findings.push_back(
                {std::move(finding), label + ": cover '" + std::string(cover.id) + "' is an alias"});
        } else if (seen.insert(match.record->id).second) {
            covered.push_back(match.record->id);
        }
    }
    if (unavailable) {
        unverified(std::move(*unavailable));
        return;
    }
    if (covered.empty())
        return;

    const auto joined = [&] {
        if (!graph)
            graph.emplace(view);
        auto connected = graph->join(body, request.level, covered, [&](const water_aperture& aperture) {
            return compile_water_aperture(scope, view, aperture, work);
        });
        for (auto& finding : connected.invalid)
            result.findings.push_back(std::move(finding));
        if (result.read)
            result.read->insert(result.read->end(), connected.patches.begin(), connected.patches.end());
        if (effective && result.relations)
            *result.relations = std::move(connected.relations);
        if ((!connected.connected || effective) && connected.unknown) {
            unverified(std::move(*connected.unknown));
            return false;
        }
        if (!connected.connected && !view.lists_every_surface) {
            auto finding = coverage_failure(reason::acquisition_incomplete, body, covered);
            finding.detail.field_path("Covers");
            unverified({std::move(finding), "covered spaces not proven connected in this view"});
            return false;
        }
        if (!connected.connected)
            result.findings.push_back({coverage_failure(reason::water_spaces_disconnected, body, covered),
                                       label + ": covered spaces are not connected below its surface"});
        return true;
    };

    if (effective && covered.size() > 1 && !joined())
        return;
    auto& memory = *std::pmr::new_delete_resource();
    water_footprint_overlap overlap(shape, work);
    bool meets = false;
    bool complete_footprints = true;
    for (const auto space : covered) {
        if (effective) {
            if (meets_occupied(scope, geometry.occupied(space), shape, pairs, memory)) {
                meets = true;
                break;
            }
            continue;
        }
        const auto& footprint = geometry.footprints(space);
        complete_footprints &= footprint.complete;
        for (const auto& rectangle : footprint.rectangles) {
            meets = meets_rectangle(scope, rectangle, overlap, pairs, memory);
            if (meets)
                break;
        }
        if (meets)
            break;
    }
    if (!meets && !complete_footprints) {
        auto finding = coverage_failure(reason::acquisition_incomplete, body, covered);
        finding.detail.field_path("Footprints");
        unverified({std::move(finding), "covered footprints are unavailable"});
        return;
    }
    if (!meets)
        result.findings.push_back(
            {coverage_failure(reason::water_no_space_footprint, body, covered), label + " covers no space footprint"});
    if (!effective && covered.size() > 1)
        static_cast<void>(joined());
}

} // namespace khaoz::worlddata::map
