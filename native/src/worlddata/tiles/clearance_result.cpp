#include "clearance_result.hpp"

#include "abi/tiles_product_io.hpp"
#include "clearance_query.hpp"

#include <cstddef>
#include <optional>
#include <string>
#include <utility>
#include <variant>

namespace khaoz::worlddata::tiles {
namespace {

std::uint32_t place(std::size_t value) noexcept { return static_cast<std::uint32_t>(value); }

void mark(khaoz_tiles_clearance_issue& row, khaoz_tiles_clearance_issue_presence part) noexcept {
    row.presence = static_cast<std::uint8_t>(row.presence | part);
}

/// Fills the failure of a mesh issue and what belongs to it.
class mesh_failure {
  public:
    explicit mesh_failure(khaoz_tiles_clearance_issue& row) noexcept : row_(row) {}

    void operator()(blank_reference) const noexcept { set(KHAOZ_TILES_CLEARANCE_MESH_BLANK_REFERENCE); }

    void operator()(acquisition_fault fault) const noexcept {
        switch (fault) {
        case acquisition_fault::missing:
            return set(KHAOZ_TILES_CLEARANCE_MESH_MISSING);
        case acquisition_fault::null_success:
            return set(KHAOZ_TILES_CLEARANCE_MESH_NULL_SUCCESS);
        case acquisition_fault::argument_failure:
            return set(KHAOZ_TILES_CLEARANCE_MESH_ARGUMENT_FAILURE);
        }
    }

    void operator()(const refused_geometry& refused) const noexcept {
        switch (refused.fault) {
        case mesh_fault::none:
            return;
        case mesh_fault::partial_triangle:
            return set(KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE);
        case mesh_fault::no_triangles:
            return set(KHAOZ_TILES_CLEARANCE_MESH_NO_TRIANGLES);
        case mesh_fault::position_not_finite:
            set(KHAOZ_TILES_CLEARANCE_MESH_POSITION_NOT_FINITE);
            break;
        case mesh_fault::index_out_of_range:
            set(KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE);
            break;
        }
        mark(row_, KHAOZ_TILES_CLEARANCE_HAS_ELEMENT);
        row_.element = place(refused.element);
    }

    void operator()(const oversized_solid& solid) const noexcept {
        set(KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS);
        mark(row_, KHAOZ_TILES_CLEARANCE_HAS_CELLS);
        row_.requested_cells = solid.requested_cells;
    }

  private:
    void set(khaoz_tiles_clearance_mesh_failure failure) const noexcept {
        row_.mesh_failure = static_cast<std::uint8_t>(failure);
    }

    khaoz_tiles_clearance_issue& row_;
};

class materializer {
  public:
    explicit materializer(const clearance_plan& plan) noexcept : plan_(plan) {}

    [[nodiscard]] owned_clearance_result run(const clearance_result& result) {
        for (const auto& issue : result.issues)
            std::visit(*this, issue);
        if (result.failure)
            std::visit(*this, *result.failure);
        return std::move(owned_);
    }

    void operator()(const rule_issue& issue) {
        const auto& rule = rule_at(issue.rule);
        const bool lacks_obstacle = issue.side == rule_side::obstacle;
        const auto& tags = required_row(lacks_obstacle ? rule.obstacle_tags : rule.subject_tags);
        auto& row = add_issue(KHAOZ_TILES_CLEARANCE_RULE_ISSUE);
        row.side =
            static_cast<std::uint8_t>(lacks_obstacle ? KHAOZ_TILES_CLEARANCE_OBSTACLE : KHAOZ_TILES_CLEARANCE_SUBJECT);
        row.rule = copy(rule.name);
        row.tag_offset = place(owned_.tags.size());
        row.tag_count = place(tags.size());
        for (const auto& tag : tags)
            owned_.tags.push_back(copy(tag));
    }

    void operator()(const mesh_issue& issue) {
        const auto& piece = plan_.pieces.at(issue.piece);
        auto& row = add_issue(KHAOZ_TILES_CLEARANCE_MESH_ISSUE);
        row.piece = copy(piece.archetype->id);
        row.mesh_ref = copy(piece.archetype->mesh_ref);
        if (piece.resource) {
            mark(row, KHAOZ_TILES_CLEARANCE_HAS_RESOURCE);
            row.resource = place(*piece.resource);
        }
        std::visit(mesh_failure(row), issue.fault);
    }

    void operator()(const overlap_issue& issue) {
        auto& row = add_issue(KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE);
        mark(row, KHAOZ_TILES_CLEARANCE_HAS_PLACE);
        row.rule = copy(rule_at(issue.rule).name);
        row.region = {issue.region.rx, issue.region.rz};
        row.subject = object_record(issue.subject);
        row.obstacle = object_record(issue.obstacle);
        row.depth = issue.depth;
    }

    void operator()(const unplaced_object& failure) {
        name_object(KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT, failure.object);
        owned_.failure.outcome = outcome_record(failure.outcome);
    }

    void operator()(const singular_object& failure) {
        name_object(KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE, failure.object);
    }

    void operator()(const tall_piece& failure) {
        owned_.failure.kind = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES);
        owned_.failure.resource = place(required_row(plan_.pieces.at(failure.piece).resource));
    }

  private:
    [[nodiscard]] const clearance_rule& rule_at(std::size_t index) const {
        return required_row(required_row(plan_.settings->rules).at(index));
    }

    khaoz_tiles_clearance_issue& add_issue(khaoz_tiles_clearance_issue_code code) {
        auto& row = owned_.issues.emplace_back();
        row.code = static_cast<std::uint8_t>(code);
        return row;
    }

    khaoz_tiles_text_range copy(const nullable_manifest_text& text) {
        if (!text)
            return {};
        const auto units = required_row(ordinal_key(*text));
        auto& bytes = owned_.text_utf16le;
        const khaoz_tiles_text_range range{place(bytes.size()), place(units.size() * 2), 1, {}};
        for (const char16_t unit : units) {
            bytes.push_back(static_cast<std::uint8_t>(unit & 0xffU));
            bytes.push_back(static_cast<std::uint8_t>(unit >> 8U));
        }
        return range;
    }

    khaoz_tiles_clearance_object object_record(std::size_t index) {
        const auto& object = *plan_.objects.at(index).object;
        return {object.id, {object.x, object.z, object.plane}, copy(object.archetype_id)};
    }

    void name_object(khaoz_tiles_clearance_fatal kind, std::size_t index) {
        const auto& [region, slot, object, piece] = plan_.objects.at(index);
        auto& failure = owned_.failure;
        failure.kind = static_cast<std::uint8_t>(kind);
        failure.region = {region.rx, region.rz};
        failure.slot = place(slot);
        failure.object_id = object->id;
        failure.plane = object->plane;
    }

    const clearance_plan& plan_;
    owned_clearance_result owned_;
};

} // namespace

owned_clearance_result materialize_clearance_result(const clearance_plan& plan, const clearance_result& result) {
    return materializer(plan).run(result);
}

} // namespace khaoz::worlddata::tiles
