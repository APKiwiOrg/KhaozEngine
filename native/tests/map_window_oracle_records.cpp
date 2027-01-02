#include "map_window_oracle_records.hpp"
#include "map_window_oracle_footprints.hpp"

#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/surface_patch.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <optional>
#include <ostream>
#include <string_view>
#include <variant>

namespace map_window_oracle {
namespace {

using status = scoped_scene_status;

bool complete(const scene_acquisition_result& result) {
    return result.scene &&
           (result.status == status::complete_for_scope || result.status == status::whole_world_complete);
}

void append_patch(std::ostream& text, patch_key_view key) {
    text << key.surface_id << '/' << key.slot_x << '/' << key.slot_z;
}

class closure {
  public:
    closure(const map_effective_view& view, std::ostream& errors, const effective_source_input* atlas,
            const map_effective_view* all = nullptr)
        : view_(view), errors_(errors), atlas_(atlas), all_(all) {}

    void check(record_ref reference) {
        id_ = reference.id;
        const auto owner = view_.record(reference);
        patch(reference.anchor);
        if (!owner.record) {
            errors_ << label() << id_ << " does not resolve;";
            return;
        }
        std::visit([this](const auto& row) { dependencies(row); }, owner.record->value);
    }

  private:
    std::string_view label() const { return all_ ? " roles " : " closed "; }

    void surface(std::string_view id) {
        if (!view_.surface(id) && (!all_ || all_->surface(id)))
            errors_ << label() << id_ << " lacks surface " << id << ';';
    }

    void patch(patch_key_view key) {
        const auto found = view_.patch(key);
        if ((found.status != surface_patch_status::present || !found.payload) && (!all_ || all_->patch(key).payload)) {
            errors_ << label() << id_ << " lacks patch ";
            append_patch(errors_, key);
            errors_ << ';';
        }
    }

    void reference(record_ref ref) {
        if (!view_.record(ref).record && (!all_ || all_->record(ref).record)) {
            errors_ << label() << id_ << " lacks record " << ref.id << '@';
            append_patch(errors_, ref.anchor);
            errors_ << ';';
        }
    }

    void optional_reference(const std::optional<record_ref>& ref) {
        if (ref)
            reference(*ref);
    }

    void dependencies(const surface_seam& row) {
        patch(row.first.patch);
        patch(row.second.patch);
        for (const auto& pair : row.pairs) {
            surface(pair.first.surface_id);
            surface(pair.second.surface_id);
        }
    }

    void dependencies(const boundary_chain& row) {
        if (row.source_patch)
            patch(*row.source_patch);
        for (const auto& vertex : row.vertices)
            surface(vertex.vertex.surface_id);
    }

    void dependencies(const wall_strip& row) {
        reference(row.lower_chain);
        reference(row.upper_chain);
    }

    void dependencies(const cave_portal& row) {
        reference(row.from_space);
        reference(row.to_space);
        reference(row.band_bottom);
        optional_reference(row.band_top);
        for (const auto& vertex : row.interval)
            surface(vertex.surface_id);
    }

    void dependencies(const horizontal_opening& row) { patch(row.patch); }

    void dependencies(const vertical_link& row) {
        reference(row.upper_space);
        reference(row.lower_space);
        for (const auto& list : {row.openings, row.portals, row.geometry_owners})
            for (const auto& ref : list)
                reference(ref);
    }

    void dependencies(const space_record& row) {
        optional_reference(row.parent);
        optional_reference(row.alias_of);
    }

    void dependencies(const prism_domain& row) {
        reference(row.space);
        reference(row.parent);
    }

    void dependencies(const space_footprint& row) {
        reference(row.space);
        surface(row.lattice.surface_id);
        optional_reference(row.lower.opening);
        optional_reference(row.upper.opening);
        check_footprint_bounds(errors_, view_, atlas_, id_, row, all_);
    }

    const map_effective_view& view_;
    std::ostream& errors_;
    const effective_source_input* atlas_;
    const map_effective_view* all_;
    std::string_view id_;
};

bool same_pose(const std::optional<space_pose>& left, const std::optional<space_pose>& right) {
    if (left.has_value() != right.has_value())
        return false;
    if (!left)
        return true;
    const auto bits = [](const space_pose& pose) {
        return std::array{std::bit_cast<std::uint64_t>(pose.x), std::bit_cast<std::uint64_t>(pose.y),
                          std::bit_cast<std::uint64_t>(pose.z), std::bit_cast<std::uint64_t>(pose.yaw_radians),
                          std::bit_cast<std::uint64_t>(pose.scale)};
    };
    return bits(*left) == bits(*right);
}

bool same_payload(record_ref key, const topology_record* left, const topology_record* right) {
    if (!left || !right)
        return false;
    if (left == right)
        return true;
    const auto first = surface_record_digest(key.anchor, *left);
    const auto second = surface_record_digest(key.anchor, *right);
    const auto* hash = std::get_if<khaoz::worlddata::digest256>(&first);
    const auto* other = std::get_if<khaoz::worlddata::digest256>(&second);
    return hash && other && *hash == *other;
}

} // namespace

void check_closed(std::ostream& errors, const scene_acquisition_result& answer, const effective_source_input* atlas) {
    if (!complete(answer))
        return;
    const auto view = answer.scene->surface_view();
    closure validation(view, errors, atlas);
    for (const auto& row : view.records)
        validation.check(row.reference);
}

void check_roles(std::ostream& errors, const scene_acquisition_result& all, const scene_acquisition_result& filtered,
                 surface_role role, const effective_source_input* atlas) {
    if (!complete(filtered) || !complete(all))
        return;
    const auto selected = filtered.scene->surface_view();
    const auto full = all.scene->surface_view();
    closure dependency_form(selected, errors, atlas, &full);
    for (const auto& row : selected.records) {
        const auto ref = row.reference;
        const auto* other = full.record_witness(ref.id);
        if (!other || compare_record_ref(ref, other->reference) != 0 || !same_pose(row.pose, other->pose) ||
            !same_payload(ref, selected.record(ref).record, full.record(ref).record)) {
            errors << " roles " << static_cast<unsigned>(role) << " changed " << ref.id << '@';
            append_patch(errors, ref.anchor);
            errors << ';';
        }
        dependency_form.check(ref);
    }
}

} // namespace map_window_oracle
