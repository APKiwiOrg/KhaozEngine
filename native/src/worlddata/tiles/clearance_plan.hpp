#pragma once

#include "product_read.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace khaoz::worlddata::tiles {

/// An object on a side of a rule, in the slot that lists it. The object belongs to the version of the plan.
struct planned_object {
    region_coord region;
    std::size_t slot;
    const region_object* object;
    /// Its place in the pieces.
    std::size_t piece;
};

/// All planned objects whose archetypes share one id. The first of them, waived ones aside, supplies the archetype.
struct clearance_piece {
    const catalog_archetype* archetype;
    /// Bits of samples_product and solid_product, and never none.
    std::uint8_t products;
    /// The place of its mesh in the resources. A blank reference has none and is an issue at the place of the piece.
    std::optional<std::size_t> resource;
};

/// One authored rule. A side is missing when no archetype of the catalog has its tags. Each missing side is an issue,
/// the subject before the obstacle, and either one leaves both lists empty.
struct planned_rule {
    bool subject_missing = false, obstacle_missing = false;
    /// Places in the objects, in the order of the scan.
    std::vector<std::size_t> subjects, obstacles;
};

/// One mesh to acquire, with the products of every piece that names it.
struct clearance_resource {
    std::u16string reference;
    std::uint8_t products;
};

/// Everything a clearance check reads before its first mesh, fixed on one version that the plan keeps alive.
struct clearance_plan {
    std::shared_ptr<const version> owner;
    /// Null when nothing declares a rule, and then every list is empty.
    const manifest_clearance* settings = nullptr;
    /// In resident order, then by slot.
    std::vector<planned_object> objects;
    /// Ascending by id in ordinal UTF-16 order.
    std::vector<clearance_piece> pieces;
    /// One for each authored rule, in that order.
    std::vector<planned_rule> rules;
    /// In the order in which the pieces first name them.
    std::vector<clearance_resource> resources;
};

/// Reads no height and places nothing. Without a plan, either the outcome holds a failure, or the scan reached an
/// archetype with a null id, for which the managed check throws an exception that no outcome can name.
[[nodiscard]] std::optional<clearance_plan>
plan_clearance(const fp::FpScope& scope, std::shared_ptr<const version> owner, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
