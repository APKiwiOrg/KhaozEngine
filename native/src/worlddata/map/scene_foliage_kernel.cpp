#include "scene_foliage_kernel.hpp"

#include "answer_errors.hpp"
#include "effective_acquire.hpp"
#include "effective_annotation_geometry.hpp"
#include "map_write.hpp"
#include "member_name.hpp"
#include "membership_byte_request.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "scene_metadata_bytes.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename Write>
std::string canonical_hash(const fp::FpScope& scope, Write&& write, std::string_view prefix = {}) {
    sha256_stream hash;
    if (!prefix.empty())
        hash.append(std::as_bytes(std::span(prefix)));
    std::string scratch;
    form_writer out(scope, scratch, member_order::written, hash);
    write(out);
    out.flush();
    return hex_text(hash.digest());
}

std::string region_digest(const fp::FpScope& scope, const paint_region& region, std::string_view target) {
    return canonical_hash(scope, [&](form_writer& out) {
        out.array([&] {
            out.text("kemap/foliage-paint-region/1");
            out.text(target);
            out.text(target);
            with_signed_decimal(region.slot_x, [&](auto text) { out.text(text); });
            with_signed_decimal(region.slot_z, [&](auto text) { out.text(text); });
            out.integer(region.primitive);
            out.integer(region.parent);
            out.integer(region.child);
            out.integer(0);
            out.text(region.paint_id);
            out.integer(region.priority);
            out.integer(region.material.underlay);
            out.integer(region.material.overlay);
            out.boolean(region.material.overlay_covers);
            out.boolean(region.material.feather);
            for (const auto& point : region.polygon)
                for (const auto coordinate : {point.x, point.y, point.z}) {
                    out.integer(coordinate.numerator());
                    out.integer(coordinate.denominator());
                }
        });
    });
}

membership_rect extent(std::span<const exact_xz> polygon) noexcept {
    auto result = membership_rect{polygon.front(), polygon.front()};
    for (const auto& point : polygon.subspan(1)) {
        result.minimum.x = std::min(result.minimum.x, point.x);
        result.minimum.z = std::min(result.minimum.z, point.z);
        result.maximum.x = std::max(result.maximum.x, point.x);
        result.maximum.z = std::max(result.maximum.z, point.z);
    }
    return result;
}

struct folded_tag_less {
    bool operator()(std::string_view a, std::string_view b) const { return member_name_before(a, b); }
};
using placement_rule = std::pair<const foliage::layer*, const foliage::rule*>;
using placement_rules_by_tag = std::map<std::string_view, std::vector<placement_rule>, folded_tag_less>;

struct placement_mask {
    const foliage::layer* layer;
    const foliage::mask* mask;
};

class clearance_bounds {
  public:
    explicit clearance_bounds(const scene_foliage_result* foliage) {
        if (!foliage)
            return;
        for (const auto& captured : foliage->layers) {
            const auto& layer = *captured.description;
            for (const auto& rule : layer.rules)
                rules_[rule.asset_id][rule.placement_tag.value_or("")].emplace_back(&layer, &rule);
            for (const auto& mask : layer.masks)
                if (mask.owner.scope == foliage::reference_scope::world &&
                    mask.owner.kind == foliage::child_kind::placement)
                    masks_[mask.owner.id].push_back({&layer, &mask});
        }
    }

    [[nodiscard]] std::optional<foliage_bounds>
    find(const fp::FpScope& scope, const effective_resolved_placement& placed, const effective_transform& pose) const {
        std::optional<foliage_bounds> result;
        const auto add = [&](const foliage::layer& layer, foliage::clearance_kind kind, foliage::rect rect) {
            const auto door =
                kind == foliage::clearance_kind::door ? std::optional(layer.door_clearance) : std::nullopt;
            const auto bounds = foliage_proxy(scope, pose, rect, door);
            result = result ? result->united(bounds) : bounds;
        };
        if (placed.asset)
            if (const auto found = rules_.find(*placed.asset); found != rules_.end()) {
                std::set<std::string_view, folded_tag_less> tags(placed.tags.begin(), placed.tags.end());
                tags.insert("");
                for (const auto tag : tags)
                    if (const auto tag_rules = found->second.find(tag); tag_rules != found->second.end())
                        for (const auto& [layer, rule] : tag_rules->second)
                            add(*layer, rule->kind, rule->footprint);
            }
        if (const auto found = masks_.find(placed.id); found != masks_.end())
            for (const auto& owned : found->second)
                add(*owned.layer, owned.mask->kind, owned.mask->footprint);
        return result;
    }

  private:
    std::map<std::string_view, placement_rules_by_tag, ordinal_less> rules_;
    std::map<std::string_view, std::vector<placement_mask>, ordinal_less> masks_;
};

std::optional<space_refinement_limits> intersect(const std::optional<space_refinement_limits>& a,
                                                 const std::optional<space_refinement_limits>& b) noexcept {
    if (!a)
        return b;
    if (!b)
        return a;
    return space_refinement_limits{std::min(a->source_faces_per_bound, b->source_faces_per_bound),
                                   std::min(a->pair_checks, b->pair_checks),
                                   std::min(a->faces, b->faces),
                                   std::min(a->vertices, b->vertices),
                                   std::min(a->context_patches, b->context_patches),
                                   std::min(a->context_faces, b->context_faces)};
}

space_query_limits intersect(space_query_limits a, const space_query_limits& b) noexcept {
    a.candidate_patches = std::min(a.candidate_patches, b.candidate_patches);
    a.inspected_faces = std::min(a.inspected_faces, b.inspected_faces);
    a.support_intersections = std::min(a.support_intersections, b.support_intersections);
    a.page_reads = std::min(a.page_reads, b.page_reads);
    a.record_reads = std::min(a.record_reads, b.record_reads);
    a.record_depth = std::min(a.record_depth, b.record_depth);
    a.refinement = intersect(a.refinement, b.refinement);
    return a;
}

std::string authored_foliage(const fp::FpScope& scope, const scene_foliage_result* foliage) {
    constexpr char domain[] = "kemap/foliage-authored/1\0";
    return canonical_hash(
        scope,
        [&](form_writer& out) {
            if (!foliage) {
                out.null();
                return;
            }
            out.object({
                {"payloadVersion", [&] { out.integer(1); }},
                {"layers",
                 [&] {
                     out.array([&] {
                         for (const auto& layer : foliage->layers)
                             foliage::write_layer_projection(out, *layer.description, layer.advertised);
                     });
                 }},
            });
        },
        std::string_view(domain, sizeof(domain) - 1));
}

} // namespace

std::span<const effective_surface> scene_foliage_kernel::declared_surfaces() const noexcept {
    return product_->context().source().surfaces;
}

const scene_foliage_layer* scene_foliage_kernel::captured_layer(std::string_view layer) const noexcept {
    const auto found = density_.find(layer);
    return found == density_.end() ? nullptr : found->second;
}

std::span<const foliage::chunk* const> scene_foliage_kernel::density_digests(std::string_view layer) const noexcept {
    const auto* found = captured_layer(layer);
    return found ? std::span(found->advertised) : std::span<const foliage::chunk* const>{};
}

std::vector<foliage_floor> scene_foliage_kernel::support_floors_for(const fp::FpScope& scope,
                                                                    const foliage::layer& layer,
                                                                    foliage::coord chunk) const {
    return floors_.floors_for(scope, layer, chunk).floors;
}

std::size_t scene_foliage_kernel::build_floors(const fp::FpScope& scope, effective_source_input source) {
    std::map<std::string_view, const effective_surface*, ordinal_less> surfaces;
    for (const auto& row : source.surfaces)
        if (row.ground.role == static_cast<std::uint8_t>(surface_role::support_floor))
            surfaces.try_emplace(row.ground.id, &row);
    std::vector<foliage_bounds> boxes;
    for (const auto& patch : source.patches) {
        const auto& key = patch.patch->data().key;
        const auto found = surfaces.find(key.surface_id);
        if (found == surfaces.end())
            continue;
        const auto& floor = *found->second;
        const auto& frame = floor.ground.frame;
        const auto pose = floor.pose ? std::optional(effective_transform{floor.pose->x, floor.pose->y, floor.pose->z,
                                                                         floor.pose->yaw_radians, floor.pose->scale})
                                     : std::nullopt;
        surface_slot_rect cells{};
        require(patch_cells(patch.patch->data(), cells));
        const std::array addresses{
            lattice_address{cells.min_x, cells.min_z, 1}, lattice_address{cells.max_x, cells.min_z, 1},
            lattice_address{cells.max_x, cells.max_z, 1}, lattice_address{cells.min_x, cells.max_z, 1}};
        const auto transform = pose ? std::optional(resource_pose(*pose)) : std::nullopt;
        std::array<exact_xz, 4> points{};
        std::ranges::transform(addresses, points.begin(), [&](auto address) {
            return scene_value(surface_vertex(scope, frame, transform ? &*transform : nullptr, address));
        });
        boxes.push_back(foliage_envelope(scope, extent(points)));
        floors_.floors_.push_back({key.surface_id, frame});
        if (pose)
            floors_.poses_.try_emplace(key.surface_id, *pose);
    }
    floors_.floor_index_.build(boxes);
    return boxes.size();
}

std::vector<foliage_paint_target> scene_foliage_kernel::paint_for(const space_scope& scope) const {
    const fp::FpScope fp;
    if (auto failure = check_scope(scope))
        reject(std::move(*failure));
    membership_rect rectangle{};
    require(scope_rectangle(scope, rectangle));
    auto hits = paint_index_.query(foliage_envelope(fp, rectangle)).rows;
    std::ranges::sort(hits);
    std::vector<foliage_paint_target> targets;
    for (std::size_t first = 0; first < hits.size();) {
        const auto id = paint_[hits[first]].target;
        auto end = first;
        std::vector<plant_paint_region> regions;
        auto digest = canonical_hash(fp, [&](form_writer& out) {
            out.array([&] {
                out.text("kemap/foliage-scoped-paint/1");
                out.text(id);
                for (; end < hits.size() && paint_[hits[end]].target == id; ++end) {
                    const auto& entry = paint_[hits[end]];
                    if (entry.bounds.touches(rectangle)) {
                        out.text(entry.digest);
                        regions.push_back(entry.region);
                    }
                }
            });
        });
        if (!regions.empty())
            targets.push_back({id, std::move(regions), std::move(digest)});
        first = end;
    }
    return targets;
}

foliage_placements scene_foliage_kernel::placements_in(const foliage::layer& layer, foliage_bounds bounds) const {
    if (!std::isfinite(bounds.min_x) || !std::isfinite(bounds.min_z) || !std::isfinite(bounds.max_x) ||
        !std::isfinite(bounds.max_z) || bounds.min_x > bounds.max_x || bounds.min_z > bounds.max_z)
        reject(refusal(reason::bounds_invalid).operation("FoliagePlacements"));
    auto hits = owners_.query(bounds).rows;
    std::ranges::sort(hits);
    foliage_placements result;
    result.candidates = generation_->foliage_metadata().placement_candidates(bounds);
    result.blockers.reserve(hits.size());
    for (const auto row : hits) {
        auto blocker = owner_placements_[row];
        if (const auto owner = owner_for(layer, {"Placement", owner_ids_[row]}))
            blocker.owner = *owner;
        result.blockers.push_back(blocker);
    }
    return result;
}

plant_status scene_foliage_kernel::require_chunk(std::string_view layer, foliage::coord key) const noexcept {
    const auto found = chunks_.find(layer);
    return found != chunks_.end() && std::ranges::binary_search(found->second, key, foliage::before)
               ? plant_status::complete
               : plant_status::unavailable;
}

scoped_acquisition_result scene_foliage_kernel::acquire(space_scope scope) const noexcept {
    if (!retained_source_)
        return refusal(reason::prefab_state_unreadable);
    scope.limits = intersect(scope.limits, limits_);
    const std::array digests{product_->context().source().digest};
    return acquire_effective(std::get<effective_source>(*retained_source_), {scope, digests, 2, 2});
}

scene_foliage_kernel_result build_scene_foliage_kernel(const scene_foliage_window& window,
                                                       std::shared_ptr<const effective_product> product,
                                                       std::shared_ptr<const scene_foliage_result> foliage,
                                                       foliage_window_witness witness,
                                                       std::size_t prepared_bytes) noexcept {
    const auto failed = [&](scene_status status, std::optional<refusal> detail = {}) {
        return scene_foliage_window_failure{status, std::move(detail), window.chunk_descriptors};
    };
    try {
        if (!window.generation || !product || (foliage && foliage->generation != window.generation))
            return failed(scene_status::invalid, refusal(reason::prefab_state_unreadable));
        if (foliage && foliage->status != scene_status::ready)
            return failed(foliage->status, foliage->detail);
        const fp::FpScope scope;
        auto output = std::unique_ptr<scene_foliage_kernel>(new scene_foliage_kernel);
        output->generation_ = window.generation;
        output->product_ = std::move(product);
        output->foliage_ = std::move(foliage);
        output->witness_ = witness;
        output->limits_ = window.dependency_scope.surfaces.limits;
        const auto& captured = *output->product_;
        const auto source = captured.context().source();
        const auto paint_limit = window.limits.foliage.value_or(scene_foliage_limits{}).paint_targets;
        if (paint_limit < 0)
            return failed(scene_status::invalid, refusal(reason::value_outside_range).operation("FoliageWindow"));
        if (captured.paint_regions().size() > static_cast<std::size_t>(paint_limit))
            reject(refusal(reason::work_capacity_exceeded)
                       .budget("MaxPaintTargets")
                       .actual_count(static_cast<std::int64_t>(paint_limit) + 1)
                       .limit(paint_limit));
        output->retained_source_.emplace(scene_value(effective_source::build(source, output->product_)));

        std::size_t foliage_bytes = 0;
        if (output->foliage_)
            for (const auto& layer : output->foliage_->layers) {
                output->density_.emplace(layer.description->id, &layer);
                foliage_bytes += static_cast<std::size_t>(scene_value(scene_foliage_bytes(*layer.description))) -
                                 80U * layer.description->chunks.size() + 160U * layer.advertised.size() +
                                 foliage::density_bytes * layer.densities.size();
            }

        for (const auto& row : window.chunks)
            output->chunks_[row.layer_id].push_back(row.key);
        for (auto& [id, keys] : output->chunks_)
            std::ranges::sort(keys, foliage::before);

        const effective_annotation_frames frames(captured.transforms());
        const clearance_bounds proxies(output->foliage_.get());
        std::vector<foliage_bounds> owner_bounds;
        const auto placements = std::span(captured.seating().placements);
        for (std::size_t index = 0; index < placements.size(); ++index) {
            const auto& placement = placements[index];
            auto owner = captured.plant_blockers()[index];
            const auto& p = owner.owner.pose;
            const auto* exact_pose = frames.find("Placement", placement.id);
            const auto pose = exact_pose ? *exact_pose : effective_transform{p.x, p.y, p.z, p.yaw_radians, p.scale};
            if (auto bounds = proxies.find(scope, placement, pose)) {
                owner.owner.pose = {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale};
                output->owner_placements_.push_back(owner);
                output->owner_ids_.push_back(placement.id);
                owner_bounds.push_back(*bounds);
            }
        }
        output->owners_.build(owner_bounds);
        output->build_clearance_owners(scope, frames);

        std::vector<foliage_bounds> paint_bounds;
        const auto regions = captured.plant_paint_regions();
        std::size_t index = 0;
        for (const auto& target : captured.paint_regions())
            for (const auto& region : target.regions) {
                const auto& plant = regions[index++];
                if (plant.polygon.empty())
                    continue;
                const auto rectangle = extent(plant.polygon);
                paint_bounds.push_back(foliage_envelope(scope, rectangle));
                output->paint_.push_back(
                    {target.target, plant, rectangle, region_digest(scope, region, target.target)});
            }
        output->paint_index_.build(paint_bounds);
        const auto floor_count = output->build_floors(scope, source);

        constexpr auto maximum = std::numeric_limits<std::size_t>::max();
        auto remaining = maximum;
        const auto fits = reserve_membership_bytes(witness.product_bytes, 1, remaining) &&
                          reserve_membership_bytes(768U + foliage_bytes, 1, remaining) &&
                          reserve_membership_bytes(owner_bounds.size(), 256, remaining) &&
                          reserve_membership_bytes(paint_bounds.size(), 256, remaining) &&
                          reserve_membership_bytes(floor_count, 192, remaining) &&
                          reserve_membership_bytes(window.chunks.size(), 64, remaining) &&
                          reserve_membership_bytes(witness.required, 64, remaining) &&
                          reserve_membership_bytes(witness.present, 64, remaining) &&
                          reserve_membership_bytes(witness.known_empty, 64, remaining) &&
                          reserve_membership_bytes(witness.unavailable, 64, remaining);
        output->inventory_bytes_ = maximum - remaining;
        if (!fits || output->inventory_bytes_ > prepared_bytes) {
            constexpr auto largest = static_cast<std::size_t>(std::numeric_limits<std::int64_t>::max());
            auto failure = refusal(reason::work_capacity_exceeded)
                               .budget("MaxPreparedBytes")
                               .limit(static_cast<std::int64_t>(std::min(prepared_bytes, largest)));
            if (fits && output->inventory_bytes_ <= largest)
                failure.actual_count(static_cast<std::int64_t>(output->inventory_bytes_));
            reject(std::move(failure));
        }

        const auto closure = output->generation_->assets().graph().hash();
        const auto foliage_digest = authored_foliage(
            scope, output->generation_->lease().picture().root->foliage() ? output->foliage_.get() : nullptr);
        output->input_snapshot_ = canonical_hash(scope, [&](form_writer& out) {
            out.array([&] {
                out.text("kemap/foliage-context/1");
                out.text(source.digest);
                out.text(captured.annotation_digest());
                out.text(closure);
                out.text(foliage_digest);
                for (const auto& row : placements)
                    out.array([&] {
                        const auto& p = row.presentation;
                        out.text(row.id);
                        out.text(row.kind);
                        out.text(row.asset.value_or(""));
                        if (row.number)
                            out.integer(*row.number);
                        else
                            out.null();
                        for (const auto value : {p.position.x, p.position.y, p.position.z, p.yaw_radians, p.scale})
                            out.integer(std::bit_cast<std::int32_t>(value));
                        for (const auto tag : row.tags)
                            out.text(tag);
                    });
                for (const auto& row : output->paint_) {
                    out.text(row.target);
                    out.text(row.digest);
                }
            });
        });
        output->snapshot_ = canonical_hash(scope, [&](form_writer& out) {
            out.array([&] {
                out.text("kemap/window-foliage-context/1");
                out.text(output->generation_->digest());
                out.text(closure);
                out.text(window.scope_digest);
                out.text(output->input_snapshot_);
            });
        });
        return std::shared_ptr<const scene_foliage_kernel>(std::move(output));
    } catch (scene_refused& error) {
        return failed(error.status, std::move(error.detail));
    } catch (refusal_error& error) {
        return failed(scene_classify(error.detail), std::move(error.detail));
    } catch (const not_exact&) {
        return failed(scene_status::not_representable);
    } catch (const std::bad_alloc&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    }
}

} // namespace khaoz::worlddata::map
