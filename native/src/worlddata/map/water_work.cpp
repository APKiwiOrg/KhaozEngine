#include "water_work.hpp"

#include "membership_bound_context.hpp"

#include "surface_records.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto max_count = std::numeric_limits<std::int32_t>::max();
constexpr auto max_finding_count = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
constexpr uint128 beyond_decimal{std::uint64_t{1} << 32U, 0};

std::int32_t reported_count(uint128 total) noexcept {
    auto clamped = std::min(total, uint128::from(static_cast<std::uint64_t>(max_count)));
    return static_cast<std::int32_t>(clamped.low);
}

std::int32_t reported_count(std::uint64_t total) noexcept { return reported_count(uint128::from(total)); }

// Values above decimal.MaxValue keep saturated counters and omit the exact scene capacity.
uint128 bounded_demand_sum(uint128 current, uint128 added) noexcept {
    return std::min(std::min(current, beyond_decimal) + std::min(added, beyond_decimal), beyond_decimal);
}

[[noreturn]] void capacity(std::string_view limit_name, uint128 requested, std::int64_t allowance,
                           water_budget_mode mode = water_budget_mode::compile) {
    auto finding = refusal(refusal_reason::work_capacity_exceeded).budget(limit_name).limit(allowance);
    if (requested <= uint128::from(max_finding_count))
        finding.actual_count(static_cast<std::int64_t>(requested.low));
    if (finding.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    const auto exact =
        mode == water_budget_mode::compile && requested < beyond_decimal ? std::optional(requested) : std::nullopt;
    throw water_work_refusal{std::move(finding), exact};
}

std::int32_t added_count(std::int32_t current, std::int32_t added) {
    if (added > max_count - current)
        throw std::overflow_error("water work count overflow");
    return current + added;
}

std::int32_t charged_count(std::int64_t requested, std::int32_t limit, std::string_view limit_name) {
    if (requested > limit)
        capacity(limit_name, uint128::from(static_cast<std::uint64_t>(requested)), limit);
    return static_cast<std::int32_t>(requested);
}

} // namespace

std::string_view invalid_water_work_limit(const water_work_limits& limits) noexcept {
    using allowance = std::pair<std::string_view, std::int32_t>;
    const std::array allowances{
        allowance{"MaxPieces", limits.pieces},
        allowance{"MaxPieceVertices", limits.piece_vertices},
        allowance{"MaxFootprintCells", limits.footprint_cells},
        allowance{"MaxBoundFaces", limits.bound_faces},
        allowance{"MaxPairChecks", limits.pair_checks},
        allowance{"MaxTriangles", limits.triangles},
        allowance{"MaxBoundCells", limits.bound_cells},
        allowance{"Reads.MaxSourceFacesPerBound", limits.reads.source_faces_per_bound},
        allowance{"Reads.MaxPairChecks", limits.reads.pair_checks},
        allowance{"Reads.MaxRefinementFaces", limits.reads.faces},
        allowance{"Reads.MaxRefinementVertices", limits.reads.vertices},
        allowance{"Reads.MaxContextPatches", limits.reads.context_patches},
        allowance{"Reads.MaxContextFaces", limits.reads.context_faces},
    };
    for (const auto& [name, value] : allowances)
        if (value < 0)
            return name;
    return {};
}

membership_context_preparation scene_bound_preparation(scene_acquisition_admission::workspace* scene) noexcept {
    if (!scene)
        return {};
    return membership_context_preparation{
        scene, [](void* workspace, membership_compilation_cost cost) {
            static_cast<scene_acquisition_admission::workspace*>(workspace)->reserve_compilation(cost.faces,
                                                                                                 cost.bytes);
        }};
}

water_pair_budget::water_pair_budget(std::int64_t limit, water_budget_mode mode, water_pair_budget* parent)
    : limit_(static_cast<std::uint64_t>(limit)), mode_(mode), parent_(parent) {
    if (limit < 0)
        throw std::invalid_argument("limit");
}

void water_pair_budget::charge(std::uint64_t checks) {
    const auto requested = uint128::from(charged_) + uint128::from(checks);
    charged_ = std::min(requested, uint128::from(std::numeric_limits<std::uint64_t>::max())).low;
    if (parent_ != nullptr)
        parent_->charge(checks);
    if (requested > uint128::from(limit_)) {
        const auto name = mode_ == water_budget_mode::compile ? "MaxPairChecks" : "WaterDomainPairChecks";
        capacity(name, requested, static_cast<std::int64_t>(limit_), mode_);
    }
}

water_work_meter::water_work_meter(const water_work_limits& limits, scene_acquisition_admission::workspace* scene)
    : limits_(limits), scene_(scene), pairs_(limits.pair_checks, water_budget_mode::compile) {}

void water_work_meter::charge_domain(const water_domain& domain) {
    const auto pieces = static_cast<std::uint64_t>(domain.rects.size()) + domain.rings.size();
    counts_.pieces = reported_count(pieces);
    if (pieces > static_cast<std::uint64_t>(limits_.pieces))
        capacity("MaxPieces", uint128::from(pieces), limits_.pieces);

    auto vertices = 4 * static_cast<std::uint64_t>(domain.rects.size());
    for (const auto ring : domain.rings)
        vertices += ring.size();
    counts_.piece_vertices = reported_count(vertices);
    if (vertices > static_cast<std::uint64_t>(limits_.piece_vertices))
        capacity("MaxPieceVertices", uint128::from(vertices), limits_.piece_vertices);
    if (scene_)
        scene_->reserve(256U * pieces + 256U * vertices);
}

void water_work_meter::charge_footprint_cells(std::int32_t cells) {
    counts_.footprint_cells = charged_count(static_cast<std::int64_t>(counts_.footprint_cells) + cells,
                                            limits_.footprint_cells, "MaxFootprintCells");
    if (scene_)
        scene_->reserve(256U * static_cast<std::uint64_t>(cells));
}

void water_work_meter::count_footprint_rects(std::int32_t rects) {
    counts_.footprint_rects = added_count(counts_.footprint_rects, rects);
}

void water_work_meter::charge_bound_traversal(water_bound_traversal traversal) {
    traversal_.slots = bounded_demand_sum(traversal_.slots, traversal.slots);
    traversal_.cells = bounded_demand_sum(traversal_.cells, traversal.cells);
    const auto requested = bounded_demand_sum(traversal_.slots, traversal_.cells);
    if (requested > uint128::from(static_cast<std::uint64_t>(limits_.bound_cells)))
        capacity("MaxBoundCells", requested, limits_.bound_cells);
    if (scene_)
        scene_->reserve(8U * (traversal.slots + traversal.cells).low);
}

void water_work_meter::charge_read(std::int64_t faces, scene_acquisition_admission::workspace* chunk) {
    if (faces > std::numeric_limits<std::int64_t>::max() - bound_faces_)
        throw std::overflow_error("water bound face count overflow");
    bound_faces_ += faces;
    if (bound_faces_ > limits_.bound_faces)
        capacity("MaxBoundFaces", uint128::from(static_cast<std::uint64_t>(bound_faces_)), limits_.bound_faces);
    if (chunk)
        chunk->reserve(256U + 512U * static_cast<std::uint64_t>(faces));
    counts_.bound_reads = added_count(counts_.bound_reads, 1);
}

void water_work_meter::count_upper_faces(std::int32_t faces) {
    counts_.upper_faces = added_count(counts_.upper_faces, faces);
}

void water_work_meter::count_lower_faces(std::int32_t faces) {
    counts_.lower_faces = added_count(counts_.lower_faces, faces);
}

void water_work_meter::charge_triangles(std::int32_t triangles) {
    counts_.triangles =
        charged_count(static_cast<std::int64_t>(counts_.triangles) + triangles, limits_.triangles, "MaxTriangles");
    if (scene_)
        scene_->reserve_compilation(static_cast<std::uint64_t>(triangles),
                                    144U * static_cast<std::uint64_t>(triangles));
}

water_work water_work_meter::work() const noexcept {
    auto result = counts_;
    result.pair_checks = reported_count(pairs_.charged());
    result.bound_slots = reported_count(traversal_.slots);
    result.bound_cells = reported_count(traversal_.cells);
    return result;
}

} // namespace khaoz::worlddata::map
