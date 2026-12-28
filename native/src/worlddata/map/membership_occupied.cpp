#include "membership_occupied.hpp"

#include "map_text.hpp"
#include "patch_write.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <span>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using json::writer;
using patch_wire::value;

std::string digest_of(std::string_view domain, const std::string& text) {
    auto hash = digest_stream(domain);
    constexpr std::array marker{std::byte{0}};
    hash.append(marker);
    hash.append(std::as_bytes(std::span{text.data(), text.size()}));
    return hex_text(hash.digest());
}

void unit(writer& json, std::string_view key, lattice_unit unit) {
    json.name(key);
    json.begin_object();
    value(json, "numerator", unit.numerator);
    value(json, "denominator", unit.denominator);
    json.end_object();
}

void surface(writer& json, const effective_surface& surface) {
    constexpr std::array<std::string_view, 3> roles{"SupportFloor", "Ceiling", "PaintOverride"};
    constexpr std::array<std::string_view, 2> policies{"Native", "LegacyTileWorld"};
    const auto& ground = surface.ground;
    json.begin_object();
    value(json, "id", ground.id);
    json.name("frame");
    json.begin_object();
    unit(json, "cellUnitMetres", ground.frame.lattice.cell_unit_metres);
    unit(json, "heightUnitMetres", ground.frame.lattice.height_unit_metres);
    value(json, "rowDirection", ground.frame.lattice.rows == row_direction::negative_z ? "NegativeZ" : "PositiveZ");
    value(json, "datum", "WorldY0");
    json.end_object();
    value(json, "role", roles[ground.role]);
    value(json, "presencePolicy", policies[ground.policy]);
    if (surface.paint_target)
        value(json, "paintTargetSurfaceId", *surface.paint_target);
    else
        value(json, "paintTargetSurfaceId", nullptr);
    if (surface.indoor) {
        const auto& span = *surface.indoor;
        json.name("indoorSpan");
        json.begin_object();
        value(json, "id", span.id);
        json.name("parentSpace");
        json.begin_object();
        value(json, "id", span.parent_space.id);
        json.name("anchor");
        patch_wire::write_key(json, span.parent_space.anchor);
        json.end_object();
        value(json, "lowerOffsetUnits", span.lower_offset_units);
        value(json, "upperOffsetUnits", span.upper_offset_units);
        json.name("domainTags");
        json.begin_array();
        for (const auto tag : span.domain_tags)
            json.value(tag);
        json.end_array();
        json.end_object();
    } else {
        value(json, "indoorSpan", nullptr);
    }
    value(json, "semanticSha256", surface.semantic_digest);
    if (ground.paint_priority != 0)
        value(json, "paintPriority", ground.paint_priority);
    json.end_object();
}

void write_pose(writer& json, const std::optional<space_pose>& pose) {
    json.name("pose");
    if (!pose) {
        json.value(nullptr);
        return;
    }
    json.begin_object();
    value(json, "x", pose->x);
    value(json, "y", pose->y);
    value(json, "z", pose->z);
    value(json, "yawRadians", pose->yaw_radians);
    value(json, "scale", pose->scale);
    json.end_object();
}

void fragment_boundary(writer& json, std::string_view key, const membership_boundary_identity& boundary) {
    json.name(key);
    json.begin_array();
    json.value(boundary.owner);
    json.value(boundary.role);
    json.end_array();
}

} // namespace

std::variant<std::string, membership_cold_failure>
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
occupied_boundary(const map_effective_view& view, std::string_view owner, std::string_view role) try {
    const auto* declared = view.surface(owner);
    const topology_record* record = nullptr;
    const auto* witness = view.record_witness(owner);
    if (witness != nullptr)
        record = view.record(witness->reference).record;
    if (record != nullptr && std::holds_alternative<space_record>(record->value) && declared != nullptr &&
        (role == "canonical-floor" || role == "canonical-ceiling"))
        record = nullptr;
    if (record == nullptr && declared != nullptr &&
        (declared->ground.role > 2 || declared->ground.policy > 1 || declared->ground.frame.datum != 0))
        return membership_cold_failure{membership_status::invalid, {}};
    const auto text = writer::write({}, [&](writer& json) {
        json.begin_object();
        if (record != nullptr) {
            json.name("record");
            patch_wire::write_record(json, *record);
            write_pose(json, witness->pose);
        } else {
            json.name("surface");
            if (declared != nullptr)
                surface(json, *declared);
            else
                json.value(nullptr);
            write_pose(json, declared == nullptr ? std::optional<space_pose>{} : declared->pose);
            json.name("patches");
            json.begin_array();
            const auto first = std::ranges::lower_bound(
                view.reads, owner, [](std::string_view a, std::string_view b) { return ordinal_compare(a, b) < 0; },
                [](const auto& row) { return row.key.surface_id; });
            for (auto it = first; it != view.reads.end() && it->key.surface_id == owner; ++it)
                if (it->status == surface_patch_status::present)
                    json.value(it->digest);
            json.end_array();
        }
        json.end_object();
    });
    return digest_of("kemap/occupied-boundary/1", text);
} catch (const refusal_error& error) {
    space_refusal failure{error.detail.reason};
    failure.detail = error.detail;
    const auto status = project_membership_refusal(failure);
    return membership_cold_failure{status, std::move(failure)};
} catch (const std::bad_alloc&) {
    return membership_allocation_failure();
}

std::string occupied_fragment(const membership_occupied_part& part) {
    if (part.floor.digest.empty())
        return {};
    const auto text = writer::write({}, [&](writer& json) {
        json.begin_object();
        value(json, "space", part.space);
        fragment_boundary(json, "lower", part.floor);
        fragment_boundary(json, "upper", part.ceiling);
        json.name("path");
        json.begin_array();
        for (const auto item : part.path)
            json.value(item);
        json.end_array();
        json.end_object();
    });
    return digest_of("kemap/occupied-fragment/1", text);
}

std::string_view canonical_boundary_id(const bound_ref& bound) noexcept {
    if (bound.surface_id)
        return *bound.surface_id;
    return bound.opening ? bound.opening->id : "open-top";
}

} // namespace khaoz::worlddata::map
