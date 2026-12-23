#pragma once

#include "clearance_plan.hpp"
#include "clearance_probe.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Why a source gave no geometry: it had none, it reported success without a mesh, or it refused an argument.
enum class acquisition_fault : std::uint8_t { missing, null_success, argument_failure };

/// What the source gave for one resource. The check borrows the geometry.
using clearance_mesh_input = std::variant<mesh_view, acquisition_fault>;

enum class rule_side : std::uint8_t { subject, obstacle };

/// No archetype of the catalog has a tag of this side.
struct rule_issue {
    std::size_t rule;
    rule_side side;
};

struct blank_reference {};
struct refused_geometry {
    mesh_fault fault;
    /// As in mesh_result.
    std::size_t element;
};
struct oversized_solid {
    std::int64_t requested_cells;
};
using piece_fault = std::variant<blank_reference, acquisition_fault, refused_geometry, oversized_solid>;

/// The objects of the piece take no part in any rule.
struct mesh_issue {
    std::size_t piece;
    piece_fault fault;
};

/// The two objects by their places in the plan.
struct overlap_issue {
    std::size_t rule, subject, obstacle;
    /// The region of the anchor tile of the subject, which another region can list.
    region_coord region;
    float depth;
};

using clearance_issue = std::variant<rule_issue, mesh_issue, overlap_issue>;

/// The first object, by its place in the plan, whose ground cannot be read.
struct unplaced_object {
    std::size_t object;
    product_outcome outcome;
};
/// The first probed obstacle, by its place in the plan, whose matrix has no inverse.
struct singular_object {
    std::size_t object;
};
/// The first piece whose mesh has more samples than a product holds. The managed check has no such limit, so only it
/// can answer for this plan.
struct tall_piece {
    std::size_t piece;
};
using clearance_failure = std::variant<unplaced_object, singular_object, tall_piece>;

struct clearance_result {
    /// Rule issues in authored order with the subject side first, mesh issues in the order of the pieces, then overlaps
    /// by rule, subject id and obstacle id. A failure leaves none.
    std::vector<clearance_issue> issues;
    std::optional<clearance_failure> failure;
};

/// Whether solids can have the cell size of the settings. The managed settings hold no other size.
[[nodiscard]] bool has_solid_cells(const clearance_plan& plan) noexcept;

/// Checks every rule of a plan against one input for each of its resources, in their order. Another number of inputs,
/// or settings whose cell size no solid accepts, is a std::logic_error. The geometry is read during the call only, and
/// the plan has to outlive every read of the result, which names its rules, pieces and objects by their places in it.
[[nodiscard]] clearance_result check_clearance(const fp::FpScope& scope, const clearance_plan& plan,
                                               std::span<const clearance_mesh_input> meshes, runtime_math math);

/// One object of a side in the world. A subject needs its samples and an obstacle its solid. Both are borrowed.
struct placed_piece {
    std::int64_t id;
    mat4 to_world;
    planar_bounds bounds;
    const clearance_samples* samples;
    const clearance_solid* solid;
};

struct placed_sides {
    std::vector<placed_piece> subjects, obstacles;
};

/// The places of both pieces on their sides.
struct overlapping_pair {
    std::size_t subject, obstacle;
    float depth;
};

/// Ordered by subject and then by obstacle, or nothing but the obstacle that ended the search.
struct overlap_search {
    std::vector<overlapping_pair> pairs;
    std::optional<std::size_t> singular_obstacle;
};

/// Probes each pair with different ids whose bounds touch.
[[nodiscard]] overlap_search find_overlaps(const fp::FpScope& scope, const placed_sides& sides, float tolerance,
                                           runtime_math math);

} // namespace khaoz::worlddata::tiles
