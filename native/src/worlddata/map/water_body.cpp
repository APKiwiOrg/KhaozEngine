#include "water_body.hpp"

#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "water_occupied_rooms.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <exception>
#include <limits>
#include <map>
#include <memory_resource>
#include <new>
#include <set>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::string_view capacity_detail(std::string_view budget) {
    if (budget == "MaxPieces")
        return "water pieces";
    if (budget == "MaxPieceVertices")
        return "water piece vertices";
    if (budget == "MaxFootprintCells")
        return "water footprint cells";
    if (budget == "MaxBoundFaces")
        return "water bound faces";
    if (budget == "MaxBoundCells")
        return "water bound cells";
    if (budget == "MaxTriangles")
        return "water triangles";
    return "water pair checks";
}

std::string domain_detail(const refusal& problem) {
    const auto kind = problem.subject_kind().view();
    const auto piece = std::string(kind) + " " + std::to_string(problem.index());
    switch (problem.reason) {
    case reason::water_domain_empty:
        return "domain is empty";
    case reason::water_domain_zero_area:
        return piece + " has zero area";
    case reason::water_domain_self_intersects:
        return piece + " self-intersects";
    case reason::bounds_invalid:
        return piece + " is empty";
    case reason::geometry_not_representable:
        return "a domain corner is not representable";
    case reason::value_outside_range:
        return problem.minimum_integer() == 3 ? "ring " + std::to_string(problem.index()) + " needs at least 3 vertices"
                                              : "placement must be finite with a positive scale";
    case reason::work_capacity_exceeded:
        return "domain exceeds " + std::to_string(problem.limit()) +
               (problem.budget().view() == "WaterDomainPieces" ? " pieces" : " vertices");
    case reason::space_parent_cycle:
        return "invalid space parent cycle";
    case reason::space_alias_cycle:
        return "invalid space alias cycle";
    default:
        return "domain is invalid";
    }
}

scene_box box_union(const scene_box& a, const scene_box& b) {
    return {std::min(a.min_x, b.min_x), std::min(a.min_y, b.min_y), std::min(a.min_z, b.min_z),
            std::max(a.max_x, b.max_x), std::max(a.max_y, b.max_y), std::max(a.max_z, b.max_z)};
}

std::optional<scene_box> extent(const fp::FpScope& scope, const water_body_geometry& body) {
    const auto& fragments = body.regions.fragment_bounds;
    if (!fragments.empty()) {
        auto combined = fragments.front().bounds;
        for (const auto& piece : std::span(fragments).subspan(1))
            combined = box_union(combined, piece.bounds);
        return combined;
    }
    if (!body.deepest)
        return std::nullopt;
    const auto low = std::min(*body.deepest, body.body->surface_y);
    const auto high = std::max(*body.deepest, body.body->surface_y);
    std::optional<scene_box> result;
    for (const auto& region : body.regions.regions)
        for (const auto& triangle : region.triangles)
            for (const auto& point : triangle) {
                const auto x = point.x.to_double(scope);
                const auto z = point.z.to_double(scope);
                const scene_box value{x, low, z, x, high, z};
                result = result ? box_union(*result, value) : value;
            }
    return result;
}

space_refusal body_finding(reason code, std::string_view id) {
    space_refusal finding(code);
    finding.detail.entity_id(id).owner_id(id);
    return finding;
}

bool uses_occupied(const fp::FpScope& scope, const map_effective_view& view, const water_body_input& input,
                   water_domain_shape& shape) {
    if (!view.has_effective_context)
        return false;
    if (input.pose != nullptr)
        return true;

    std::set<std::string_view, ordinal_less> covers;
    for (const auto& cover : input.authored.covers)
        covers.insert(cover.id);
    std::vector<const topology_record*> prisms;
    for (const auto& entry : view.records) {
        const auto read = view.record(entry.reference);
        if (read.record == nullptr)
            continue;
        if (const auto* footprint = std::get_if<space_footprint>(&read.record->value);
            footprint != nullptr && covers.contains(footprint->space.id)) {
            const std::array surfaces{std::optional(footprint->lattice.surface_id), footprint->lower.surface_id,
                                      footprint->upper.surface_id};
            for (const auto& id : surfaces)
                if (id)
                    if (const auto* surface = view.surface(*id); surface != nullptr && surface->pose)
                        return true;
        }
        if (std::holds_alternative<prism_domain>(read.record->value))
            prisms.push_back(read.record);
    }

    auto& memory = *std::pmr::new_delete_resource();
    for (const auto* record : prisms) {
        const auto& prism = std::get<prism_domain>(record->value);
        if (covers.contains(prism.space.id))
            return true;
        const auto relevant =
            covers.contains(prism.parent.id) || std::ranges::any_of(covers, [&](std::string_view cover) {
                return water_space_ancestor(view, {cover, prism.space.id});
            });
        if (!relevant)
            continue;
        auto candidate = prepare_water_prism_domain(scope, view, *record);
        water_pair_budget pairs;
        if (water_domains_overlap(scope, {shape, candidate}, pairs, memory))
            return true;
    }
    return false;
}

struct occupied_failure final : std::exception {
    explicit occupied_failure(water_bound_gap result) : gap(std::move(result)) {}
    water_bound_gap gap;
};

water_body_status status_of(space_refinement_status status) noexcept {
    switch (status) {
    case space_refinement_status::complete:
        return water_body_status::complete;
    case space_refinement_status::capacity_exceeded:
        return water_body_status::capacity_exceeded;
    case space_refinement_status::not_representable:
        return water_body_status::not_representable;
    case space_refinement_status::invalid:
        return water_body_status::invalid;
    case space_refinement_status::missing_geometry:
        return water_body_status::incomplete;
    }
    return water_body_status::invalid;
}

class body_compile {
  public:
    body_compile(const fp::FpScope& scope, const map_effective_view& view, const water_body_input& input,
                 const water_work_limits& limits, const water_body* published)
        : scope_(scope), view_(view), input_(input), limits_(limits), meter_(limits, input.scene), result_{} {
        result_.body = published ? published : &input.authored;
        result_.level = result_.body->surface_y;
    }

    water_body_geometry run(std::optional<water_effective_domain> cell) {
        try {
            if (build_domain(std::move(cell)))
                if (auto& domain = result_.domain; domain)
                    build_regions(*domain);
        } catch (const occupied_failure& failed) {
            const auto& detail = failed.gap.finding.detail;
            if (detail.budget().view() == prism_coverage::occupied_clip_budget) {
                result_.requested_capacity = uint128::from(static_cast<std::uint64_t>(detail.actual_count()));
                fail(water_body_status::capacity_exceeded, failed.gap.detail, failed.gap.finding);
            } else {
                fail(status_of(failed.gap.status), label() + ": " + failed.gap.detail, failed.gap.finding);
            }
        } catch (const water_work_refusal& failed) {
            space_refusal finding(failed.finding.reason);
            finding.detail = failed.finding;
            result_.requested_capacity = failed.capacity_requested;
            const auto budget = failed.finding.budget().view();
            if (budget == "WaterDomainPairChecks")
                fail(result_.uses_occupied ? water_body_status::capacity_exceeded : water_body_status::invalid,
                     label() + ": domain work exceeds " + std::to_string(failed.finding.limit()) + " pair checks",
                     std::move(finding));
            else
                fail(water_body_status::capacity_exceeded, std::string(capacity_detail(budget)), std::move(finding));
        } catch (const refusal_error& failed) {
            if (input_.scene && failed.detail.reason == reason::work_capacity_exceeded &&
                (failed.detail.budget().view() == "MaxPreparedFaces" ||
                 failed.detail.budget().view() == "MaxPreparedBytes"))
                throw;
            space_refusal finding(failed.detail.reason);
            finding.detail = failed.detail;
            auto detail = domain_detail(failed.detail);
            if (result_.domain && (failed.detail.reason == reason::water_domain_empty ||
                                   failed.detail.reason == reason::water_domain_zero_area ||
                                   failed.detail.reason == reason::water_domain_self_intersects))
                detail = "water domain: " + detail + ".";
            project(std::move(finding), std::move(detail));
        } catch (const paint::precision_error&) {
            generic_precision();
        } catch (const std::overflow_error&) {
            generic_precision();
        }
        if (result_.status != water_body_status::complete && result_.status != water_body_status::incomplete) {
            result_.regions.regions.clear();
            result_.regions.closed_contours.clear();
            result_.regions.fragment_bounds.clear();
            result_.regions.deepest.reset();
        }
        if (const auto& deepest = result_.regions.deepest; deepest) {
            if (result_.uses_occupied) {
                result_.deepest = static_cast<float>(deepest->to_double(scope_));
            } else {
                exact_value exact;
                if (deepest->try_narrow(exact) == exact_status::ok)
                    result_.deepest = exact.to_single();
                else {
                    auto finding = body_finding(reason::geometry_not_representable, input_.authored.id);
                    finding.detail.operation("deepest bed");
                    fail(water_body_status::not_representable, label() + ": deepest bed is not representable",
                         std::move(finding));
                    result_.regions.regions.clear();
                }
            }
        }
        result_.bounds = extent(scope_, result_);
        result_.work = meter_.work();
        canonicalize_reads();
        if (result_.status == water_body_status::complete)
            result_.finding.reset();
        result_.digest = water_compilation_digest(scope_, view_, result_, transform_, level_);
        return std::move(result_);
    }

  private:
    std::string label() const { return "water body '" + std::string(input_.authored.id) + "'"; }

    void fail(water_body_status status, std::string detail, space_refusal finding) {
        if (finding.detail.reason == reason::out_of_memory)
            throw std::bad_alloc{};
        if (!finding.detail.has(refusal_field::owner_id))
            finding.detail.owner_id(input_.authored.id);
        result_.status = status;
        result_.detail = std::move(detail);
        result_.finding = std::move(finding);
    }

    void generic_precision() {
        auto finding = body_finding(reason::geometry_not_representable, input_.authored.id);
        finding.detail.operation("water compile");
        fail(water_body_status::not_representable, label() + ": not representable", std::move(finding));
    }

    void project(space_refusal finding, std::string detail) {
        auto status = water_body_status::invalid;
        const auto cause = project_membership_refusal(finding);
        if (cause == membership_status::not_representable)
            status = water_body_status::not_representable;
        else if (result_.uses_occupied && cause == membership_status::missing_geometry)
            status = water_body_status::incomplete;
        else if (result_.uses_occupied && cause == membership_status::capacity_exceeded)
            status = water_body_status::capacity_exceeded;
        fail(status, label() + ": " + std::move(detail), std::move(finding));
    }

    bool build_domain(std::optional<water_effective_domain> cell) {
        const auto& body = input_.authored;
        const auto medium = std::ranges::find(input_.media, body.medium, &water_medium::key);
        if (medium != input_.media.end())
            result_.medium = &*medium;
        meter_.charge_domain(body.domain);
        if (result_.medium == nullptr) {
            auto finding = body_finding(reason::reference_missing, body.id);
            finding.detail.field_path("Medium").actual_text(body.medium);
            fail(water_body_status::invalid, label() + ": unknown medium '" + std::string(body.medium) + "'",
                 std::move(finding));
            return false;
        }
        if (exact_value::from_single(body.surface_y, level_) != exact_status::ok) {
            const auto code =
                std::isfinite(body.surface_y) ? reason::geometry_not_representable : reason::value_nonfinite;
            auto finding = body_finding(code, body.id);
            finding.detail.field_path("SurfaceY").actual_number(body.surface_y);
            fail(water_body_status::not_representable, label() + ": surfaceY is not representable", std::move(finding));
            return false;
        }

        if (cell) {
            level_ = cell->level;
            result_.domain.emplace(std::move(cell->shape));
            result_.level = level_.to_single();
            transform_ = std::move(cell->transform_digest);
        } else {
            if (input_.pose != nullptr) {
                level_ = paint::take(input_.pose->height(scope_, level_));
                transform_ = water_effective_manifest(scope_, body, input_.pose->transform());
            }
            auto shape = compile_water_domain(scope_, body.domain, input_.pose, meter_.pairs(),
                                              *std::pmr::new_delete_resource());
            if (auto* compiled = std::get_if<water_domain_shape>(&shape)) {
                result_.domain.emplace(std::move(*compiled));
                if (view_.has_effective_context || input_.pose != nullptr)
                    result_.level = level_.to_single();
            } else {
                auto& first = std::get<water_domain_failure>(shape).findings.front();
                space_refusal finding(first.reason);
                finding.detail = first;
                if (input_.pose != nullptr && !finding.detail.has(refusal_field::entity_id))
                    finding.detail.entity_id(body.id);
                project(std::move(finding), domain_detail(first));
                return false;
            }
        }
        result_.uses_occupied = uses_occupied(scope_, view_, input_, *result_.domain);
        return true;
    }

    void build_regions(water_domain_shape& shape);

    void canonicalize_reads() {
        const auto patch_order = [](patch_key_view first, patch_key_view second) {
            return key_compare(first, second) < 0;
        };
        auto& keys = result_.regions.patches;
        std::ranges::sort(keys, patch_order);
        const auto tail = std::ranges::unique(keys);
        keys.erase(tail.begin(), tail.end());
        std::ranges::sort(result_.relation_reads, [](record_ref a, record_ref b) {
            const auto ids = ordinal_compare(a.id, b.id);
            return ids == 0 ? key_compare(a.anchor, b.anchor) < 0 : ids < 0;
        });
        const auto relations_tail = std::ranges::unique(
            result_.relation_reads, [](record_ref a, record_ref b) { return a.id == b.id && a.anchor == b.anchor; });
        result_.relation_reads.erase(relations_tail.begin(), relations_tail.end());
    }

    const fp::FpScope& scope_;
    const map_effective_view& view_;
    const water_body_input& input_;
    const water_work_limits& limits_;
    water_work_meter meter_;
    water_body_geometry result_;
    exact_value level_{};
    std::string transform_;
};

void body_compile::build_regions(water_domain_shape& shape) {
    std::set<std::string_view, ordinal_less> covers;
    for (const auto& cover : input_.authored.covers)
        covers.insert(cover.id);

    water_footprints footprints(view_);
    std::map<std::string_view, water_footprint_result, ordinal_less> gathered;
    const auto gather = [&](std::string_view space) -> const water_footprint_result& {
        if (const auto ready = gathered.find(space); ready != gathered.end())
            return ready->second;
        auto attempt = footprints.of(space, shape.extent, meter_);
        if (const auto* error = std::get_if<refusal>(&attempt))
            reject(*error);
        if (std::holds_alternative<exact_status>(attempt))
            throw paint::precision_error{};
        auto& result = std::get<water_footprint_result>(attempt);
        meter_.count_footprint_rects(static_cast<std::int32_t>(result.rectangles.size()));
        result_.regions.patches.insert(result_.regions.patches.end(), result.patches.begin(), result.patches.end());
        return gathered.emplace(space, std::move(result)).first->second;
    };

    std::map<std::string_view, std::vector<const water_occupied_part*>, ordinal_less> parts;
    std::map<std::string_view, std::vector<water_occupied_outline>, ordinal_less> outlines;
    const auto exact_storage = [&]() -> water_exact_storage& {
        if (!result_.limb_storage)
            result_.limb_storage = std::make_unique<water_exact_storage>(*input_.limbs, input_.limb_work);
        return *result_.limb_storage;
    };
    const auto fetch_occupied = [&] {
        if (result_.occupied)
            return;
        auto attempt = prepare_water_occupied(scope_, view_, {shape.extent, input_.declared, &exact_storage()},
                                              limits_.reads, meter_);
        if (auto* failure = std::get_if<water_bound_gap>(&attempt))
            throw occupied_failure(std::move(*failure));
        result_.occupied = std::move(std::get<std::unique_ptr<const water_occupied_storage>>(attempt));
        for (const auto& part : result_.occupied->parts) {
            parts[part.space].push_back(&part);
            outlines[part.space].push_back({part.polygon});
        }
    };
    const auto occupied = [&](std::string_view space) -> std::span<const water_occupied_outline> {
        fetch_occupied();
        if (const auto ready = outlines.find(space); ready != outlines.end())
            return ready->second;
        return {};
    };

    if (!result_.uses_occupied)
        for (const auto space : covers)
            static_cast<void>(gather(space));
    for (const auto& cover : input_.authored.covers)
        result_.regions.patches.push_back(cover.anchor);

    std::optional<water_connectivity> graph;
    water_containment_geometry sources{gather, {}};
    if (result_.uses_occupied)
        sources.occupied = occupied;
    water_containment_report checked;
    checked.read = &result_.regions.patches;
    checked.relations = &result_.relation_reads;
    const auto unverified = [&](space_refusal finding, std::string_view detail) {
        checked.complete = false;
        checked.findings.push_back({std::move(finding), label() + ": unverified (" + std::string(detail) + ")"});
    };
    try {
        check_water_containment(scope_, view_, {input_.authored.id, input_.authored.covers, level_}, shape, footprints,
                                sources, graph, meter_.pairs(), checked, meter_.scene());
    } catch (const occupied_failure& error) {
        if (error.gap.finding.detail.budget().view() == prism_coverage::occupied_clip_budget)
            throw;
        unverified(error.gap.finding, error.gap.detail);
    } catch (const water_work_refusal& error) {
        if (error.finding.budget().view() != "WaterDomainPairChecks")
            throw;
        auto finding = space_refusal(error.finding.reason);
        finding.detail = error.finding;
        unverified(std::move(finding), "domain work exceeds " + std::to_string(error.finding.limit()) + " pair checks");
    } catch (const paint::precision_error&) {
        unverified(space_refusal(reason::geometry_not_representable), "not representable");
    } catch (const std::overflow_error&) {
        unverified(space_refusal(reason::geometry_not_representable), "not representable");
    }
    if (!checked.findings.empty()) {
        auto& first = checked.findings.front();
        if (checked.complete) {
            fail(water_body_status::invalid, std::move(first.detail), std::move(first.finding));
            return;
        }
        fail(water_body_status::incomplete, std::move(first.detail), std::move(first.finding));
    }
    if (!result_.uses_occupied)
        for (const auto space : covers) {
            if (!gathered.at(space).complete) {
                if (result_.status == water_body_status::complete) {
                    auto finding = body_finding(reason::acquisition_incomplete, input_.authored.id);
                    finding.detail.space_id(space).field_path("Footprints");
                    fail(water_body_status::incomplete,
                         label() + ": footprints of space '" + std::string(space) +
                             "' are not proven complete in this view",
                         std::move(finding));
                }
                break;
            }
        }

    water_region_builder builder(scope_, view_, shape, level_, limits_.reads, meter_, exact_storage());
    const auto record = [&](water_region_geometry geometry) {
        geometry.patches.insert(geometry.patches.end(), result_.regions.patches.begin(), result_.regions.patches.end());
        geometry.surfaces.insert(geometry.surfaces.end(), result_.regions.surfaces.begin(),
                                 result_.regions.surfaces.end());
        result_.regions = std::move(geometry);
    };
    if (result_.uses_occupied) {
        try {
            for (const auto space : covers) {
                fetch_occupied();
                if (const auto ready = parts.find(space); ready != parts.end())
                    for (const auto* part : ready->second)
                        builder.add(*part);
            }
        } catch (const occupied_failure& error) {
            if (error.gap.status != space_refinement_status::missing_geometry)
                throw;
            auto detail = result_.detail.empty() ? label() + ": " + error.gap.detail : std::move(result_.detail);
            fail(water_body_status::incomplete, std::move(detail), error.gap.finding);
            return;
        }
    } else {
        for (const auto space : covers) {
            for (const auto& rect : gathered.at(space).rectangles) {
                if (auto failed = builder.add(space, rect); failed) {
                    record(builder.take_evidence());
                    fail(status_of(failed->status), label() + ": " + failed->detail, std::move(failed->finding));
                    return;
                }
            }
        }
    }
    const auto reads = builder.patch_reads();
    result_.regions.patches.insert(result_.regions.patches.end(), reads.begin(), reads.end());
    const auto surfaces = builder.surface_reads();
    result_.regions.surfaces.insert(result_.regions.surfaces.end(), surfaces.begin(), surfaces.end());
    record(builder.emit());
    if (const auto& unresolved = result_.regions.unresolved_detail; unresolved) {
        if (result_.status == water_body_status::complete) {
            auto finding = result_.regions.unresolved
                               ? result_.regions.unresolved->finding
                               : body_finding(reason::space_coverage_missing_bound, input_.authored.id);
            fail(water_body_status::incomplete, label() + ": " + *unresolved, std::move(finding));
        }
    }
}

} // namespace

bool water_uses_occupied(const fp::FpScope& scope, const map_effective_view& view, const water_body_input& input,
                         water_domain_shape& shape) {
    return uses_occupied(scope, view, input, shape);
}

std::string water_domain_issue_text(const refusal& problem) { return domain_detail(problem); }

std::string_view water_body_status_name(water_body_status status) noexcept {
    switch (status) {
    case water_body_status::complete:
        return "Complete";
    case water_body_status::incomplete:
        return "Incomplete";
    case water_body_status::capacity_exceeded:
        return "CapacityExceeded";
    case water_body_status::not_representable:
        return "NotRepresentable";
    case water_body_status::invalid:
        return "Invalid";
    }
    return "Invalid";
}

std::string_view water_region_kind_name(water_region_kind kind) noexcept {
    switch (kind) {
    case water_region_kind::free_surface:
        return "FreeSurface";
    case water_region_kind::closed:
        return "Closed";
    case water_region_kind::unresolved:
        return "Unresolved";
    }
    return "Unresolved";
}

water_body_result compile_water_body(const fp::FpScope& scope, const map_effective_view& view,
                                     const water_body_input& input, const water_work_limits& limits,
                                     std::optional<water_effective_domain> cell) {
    return compile_water_body(scope, view, input, limits, std::move(cell), nullptr);
}

water_body_result compile_water_body(const fp::FpScope& scope, const map_effective_view& view,
                                     const water_body_input& input, const water_work_limits& limits,
                                     std::optional<water_effective_domain> cell, const water_body* published) try {
    if (const auto invalid = invalid_water_work_limit(limits); !invalid.empty())
        return refusal(reason::value_outside_range).field_path(invalid).minimum_integer(0);
    return body_compile(scope, view, input, limits, published).run(std::move(cell));
} catch (const std::bad_alloc&) {
    return refusal(reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
