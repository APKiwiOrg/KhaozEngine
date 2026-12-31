#include "plant_clearance.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "member_name.hpp"
#include "plant_dependencies.hpp"
#include "plant_raster.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_kernel.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>
#include <new>
#include <span>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using foliage::clearance_kind;

constexpr std::int64_t quantum = 1'048'576;
constexpr double max_coordinate_metres = 1'000'000;
constexpr std::uint32_t clear_outcome = 1, blocked_outcome = 2, refused_outcome = 3;

using bounds = plant_door_bounds;

std::pair<double, double> sin_cos(double radians) noexcept {
    return radians == 0 ? std::pair{radians, 1.0} : std::pair{math::sin(radians), math::cos(radians)};
}

float outward(double value, bool lower) noexcept {
    const auto rounded = static_cast<float>(value);
    constexpr auto infinity = std::numeric_limits<float>::infinity();
    if (lower)
        return static_cast<double>(rounded) > value ? std::nextafter(rounded, -infinity) : rounded;
    return static_cast<double>(rounded) < value ? std::nextafter(rounded, infinity) : rounded;
}

/// MapFoliageGenerationContext.Proxy, the double envelope a footprint is found by.
std::optional<bounds> proxy(const space_pose& pose, const foliage::rect& footprint,
                            std::optional<float> door) noexcept {
    double min_x = footprint.min_x, min_z = footprint.min_z, max_x = footprint.max_x, max_z = footprint.max_z;
    if (door) {
        const double reach = *door;
        min_x = std::min(min_x, 0.0) - reach;
        min_z = std::min(min_z, 0.0) - reach;
        max_x = std::max(max_x, 0.0) + reach;
        max_z = std::max(max_z, 0.0) + reach;
    }
    const auto [s, c] = sin_cos(pose.yaw_radians);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    bounds result{infinity, infinity, -infinity, -infinity};
    const std::array<std::pair<double, double>, 4> corners{
        {{min_x, min_z}, {max_x, min_z}, {max_x, max_z}, {min_x, max_z}}};
    for (const auto& [x, z] : corners) {
        const double wx = pose.x + (c * x + s * z) * pose.scale, wz = pose.z + (-s * x + c * z) * pose.scale;
        if (!std::isfinite(wx) || !std::isfinite(wz))
            return std::nullopt;
        result = {std::min(result.min_x, wx), std::min(result.min_z, wz), std::max(result.max_x, wx),
                  std::max(result.max_z, wz)};
    }
    const double pad = 1e-3 + 1e-9 * std::max(std::max(std::abs(result.min_x), std::abs(result.max_x)),
                                              std::max(std::abs(result.min_z), std::abs(result.max_z)));
    return bounds{result.min_x - pad, result.min_z - pad, result.max_x + pad, result.max_z + pad};
}

/// MapResourceTransform.Xz of a binary32 local point: binary64 composition, then one freeze to the quantum.
plant_status transform(const space_pose& pose, float local_x, float local_z, exact_xz& out) noexcept {
    if (!std::isfinite(local_x) || !std::isfinite(local_z))
        return plant_status::unavailable;
    // The managed point takes its local coordinates exactly before anything else, which a tiny one overflows.
    exact_value taken;
    if (exact_value::from_single(local_x, taken) != exact_status::ok ||
        exact_value::from_single(local_z, taken) != exact_status::ok)
        return plant_status::not_representable;
    if (!std::isfinite(pose.x) || !std::isfinite(pose.y) || !std::isfinite(pose.z) ||
        !std::isfinite(pose.yaw_radians) || !std::isfinite(pose.scale) || pose.scale <= 0)
        return plant_status::unavailable;
    const auto [s, c] = sin_cos(pose.yaw_radians);
    const double x = static_cast<double>(local_x) * pose.scale, z = static_cast<double>(local_z) * pose.scale;
    const auto freeze = [](double value, exact_value& frozen) {
        if (!std::isfinite(value) || std::abs(value) > max_coordinate_metres)
            return false;
        return exact_value::make(static_cast<std::int64_t>(std::nearbyint(value * quantum)), quantum, frozen) ==
               exact_status::ok;
    };
    exact_value height;
    if (!freeze(pose.x + c * x + s * z, out.x) || !freeze(pose.z - s * x + c * z, out.z) || !freeze(pose.y, height))
        return plant_status::unavailable;
    return plant_status::complete;
}

std::int32_t index_level(const bounds& of) noexcept {
    double size = 32;
    std::int32_t level = 0;
    for (;; ++level, size *= 8) {
        const double across = std::floor(of.max_x / size) - std::floor(of.min_x / size) + 1;
        const double down = std::floor(of.max_z / size) - std::floor(of.min_z / size) + 1;
        if (across * down <= 64)
            return level;
    }
}

bool enabled(const foliage::layer& layer, clearance_kind kind) noexcept {
    switch (kind) {
    case clearance_kind::solid:
        return layer.exclude_solid_objects;
    case clearance_kind::roof_above:
        return layer.exclude_indoors;
    case clearance_kind::door:
        return layer.door_clearance > 0;
    }
    return false;
}

std::optional<std::int32_t> ordinal_of(std::span<const foliage::compatibility_ordinal* const> ordered,
                                       std::string_view surface) noexcept {
    const auto found =
        std::ranges::lower_bound(ordered, surface, ordinal_less{}, [](const auto* row) { return row->surface_id; });
    return found == ordered.end() || (*found)->surface_id != surface ? std::nullopt : std::optional{(*found)->ordinal};
}

bool in_bounds(float x, float z, double min_x, double min_z, double max_x, double max_z) noexcept {
    return min_x <= x && max_x >= x && min_z <= z && max_z >= z;
}

} // namespace

struct plant_clearance::builder {
    plant_clearance& into;
    const fp::FpScope& scope;
    plant_work& work;
    std::map<scene_dependency_key, plant_owner, scene_key_less> seats{};

    [[nodiscard]] plant_owner seat(scene_dependency_key key, const plant_owner& fallback) {
        const auto& chunk = *into.chunk_;
        if (chunk.kernel == nullptr)
            return fallback;
        const auto found = seats.find(key);
        if (found != seats.end())
            return found->second;
        const auto selected =
            chunk.kernel->owner_for(scope, *chunk.layer, key, chunk.limits, work, chunk.dependencies, chunk.ledger);
        if (!selected)
            return {fallback.pose, {}, plant_status::missing_support};
        if (selected->refused == plant_status::complete)
            seats.emplace(key, *selected);
        return *selected;
    }

    [[nodiscard]] plant_status add(const plant_owner& owner, clearance_kind kind, const foliage::rect& footprint,
                                   const foliage::binding* target) {
        if (owner.refused != plant_status::complete)
            return owner.refused;
        const float door = into.chunk_->layer->door_clearance;
        auto& entries = kind == clearance_kind::door ? into.doors_ : into.entries_;
        entry made{owner.seat, kind, target, {}, 0, 0, 0, 0, 0, 0, 0, 0, entries.size()};
        const std::array<std::pair<float, float>, 4> corners{{{footprint.min_x, footprint.min_z},
                                                              {footprint.max_x, footprint.min_z},
                                                              {footprint.max_x, footprint.max_z},
                                                              {footprint.min_x, footprint.max_z}}};
        for (std::size_t i = 0; i < corners.size(); ++i)
            if (const auto status = transform(owner.pose, corners[i].first, corners[i].second, made.corners[i]);
                status != plant_status::complete)
                return status;
        exact_xz centre;
        if (const auto status = transform(owner.pose, (footprint.min_x + footprint.max_x) * 0.5F,
                                          (footprint.min_z + footprint.max_z) * 0.5F, centre);
            status != plant_status::complete)
            return status;
        made.centre_x = centre.x.to_single();
        made.centre_z = centre.z.to_single();
        made.door_radius = static_cast<float>(static_cast<double>(door) * owner.pose.scale);
        const auto found =
            proxy(owner.pose, footprint, kind == clearance_kind::door ? std::optional{door} : std::nullopt);
        if (!found)
            return plant_status::not_representable;
        made.min_x = found->min_x;
        made.min_z = found->min_z;
        made.max_x = found->max_x;
        made.max_z = found->max_z;
        made.level = index_level(*found);
        entries.push_back(made);
        return plant_status::complete;
    }

    [[nodiscard]] plant_status rules(const bounds& read) {
        const auto& chunk = *into.chunk_;
        const auto& layer = *chunk.layer;
        foliage_placements rows;
        if (chunk.kernel != nullptr)
            rows = chunk.kernel->placements_in({read.min_x, read.min_z, read.max_x, read.max_z});
        const auto inspected =
            chunk.kernel != nullptr ? static_cast<std::int64_t>(rows.candidates) : chunk.blocker_candidates;
        if (inspected > chunk.limits.rule_candidates) {
            work.rule_candidates = inspected;
            return plant_status::capacity_exceeded;
        }
        const auto blockers = chunk.kernel != nullptr ? std::span<const plant_blocker>(rows.blockers) : chunk.blockers;
        std::map<std::string_view, std::vector<const foliage::rule*>, ordinal_less> rules_by_asset;
        const auto ordered = stable_row_order(std::span(layer.rules),
                                              [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
        for (const auto* rule : ordered)
            rules_by_asset[rule->asset_id].push_back(rule);
        for (const auto& blocker : blockers) {
            const auto rules = rules_by_asset.find(blocker.asset_id);
            if (rules == rules_by_asset.end())
                continue;
            for (const auto* rule : rules->second) {
                if (++work.rule_candidates > chunk.limits.rule_candidates)
                    return plant_status::capacity_exceeded;
                if (!enabled(layer, rule->kind))
                    continue;
                if (rule->placement_tag && std::ranges::none_of(blocker.tags, [&](std::string_view tag) {
                        return same_member_name(tag, *rule->placement_tag);
                    }))
                    continue;
                const auto owner = seat({"Placement", blocker.id}, blocker.owner);
                if (const auto status = add(owner, rule->kind, rule->footprint, nullptr);
                    status != plant_status::complete)
                    return status;
                if (auto* parts = chunk.dependencies) {
                    parts->add("rule", utf16_length(blocker.id), blocker.id, rule->id, rule->asset_id,
                               rule->placement_tag.value_or(""),
                               foliage::clearance_names[static_cast<std::size_t>(rule->kind)],
                               plant_footprint_part(rule->footprint));
                    describe_plant_pose(*parts, "clearance-owner", "Placement", blocker.id, owner.pose);
                }
            }
        }
        return plant_status::complete;
    }

    void describe(std::span<const foliage::compatibility_ordinal* const> ordinals) const {
        auto* parts = into.chunk_->dependencies;
        if (parts == nullptr)
            return;
        const auto& layer = *into.chunk_->layer;
        if (!into.entries_.empty() || !into.doors_.empty()) {
            std::set<std::string_view, ordinal_less> consulted;
            for (const auto& row : into.entries_)
                consulted.insert(row.seated);
            for (const auto& door : into.doors_)
                consulted.insert(door.seated);
            for (const auto& grid : into.ground_->grids_)
                if (!grid.rows.empty() && grid.meets_binding_band(scope, layer.support))
                    consulted.insert(grid.surface->ground.id);
            for (const auto id : consulted) {
                const auto ordinal = ordinal_of(ordinals, id);
                parts->add("ordinal", id, ordinal ? std::to_string(*ordinal) : "absent");
            }
        }
        parts->add("clearance", layer.exclude_indoors ? "True" : "False",
                   layer.exclude_solid_objects ? "True" : "False", std::bit_cast<std::int32_t>(layer.door_clearance),
                   std::bit_cast<std::int32_t>(layer.edge_fade));
    }

    /// The layer's masks whose proxy meets the read rectangle, by id.
    [[nodiscard]] plant_status masks(const bounds& read) {
        const auto& chunk = *into.chunk_;
        const auto& layer = *chunk.layer;
        if (chunk.kernel != nullptr) {
            auto nearby = chunk.kernel->masks_in(layer, {read.min_x, read.min_z, read.max_x, read.max_z});
            work.mask_candidates = static_cast<std::int64_t>(nearby.candidates);
            if (work.mask_candidates > chunk.limits.mask_candidates)
                return plant_status::capacity_exceeded;
            for (const auto& [mask, raw] : nearby.rows) {
                if (!enabled(layer, mask->kind))
                    continue;
                const auto kind = foliage::child_names[static_cast<std::size_t>(mask->owner.kind)];
                const auto owner = seat({kind, mask->owner.id}, raw);
                if (const auto status = add(owner, mask->kind, mask->footprint, &mask->support);
                    status != plant_status::complete)
                    return status;
                if (auto* parts = chunk.dependencies) {
                    parts->add("mask", mask->id, kind, mask->owner.id,
                               foliage::clearance_names[static_cast<std::size_t>(mask->kind)],
                               plant_footprint_part(mask->footprint), plant_binding_digest(scope, mask->support));
                    describe_plant_pose(*parts, "clearance-owner", kind, mask->owner.id, owner.pose);
                }
            }
            return plant_status::complete;
        }
        work.mask_candidates = chunk.masks_inspected;
        if (work.mask_candidates > chunk.limits.mask_candidates)
            return plant_status::capacity_exceeded;
        struct owned_mask {
            const foliage::mask* mask;
            const plant_owner* owner;
        };
        std::vector<owned_mask> near;
        for (std::size_t i = 0; i < layer.masks.size(); ++i) {
            const auto& owner = chunk.mask_owners[i];
            if (!owner)
                continue;
            const auto& mask = layer.masks[i];
            const auto found =
                proxy(owner->pose, mask.footprint,
                      mask.kind == clearance_kind::door ? std::optional{layer.door_clearance} : std::nullopt);
            if (!found)
                return plant_status::not_representable;
            if (found->min_x <= read.max_x && found->max_x >= read.min_x && found->min_z <= read.max_z &&
                found->max_z >= read.min_z)
                near.push_back({&mask, &*owner});
        }
        std::ranges::sort(near, [](const owned_mask& a, const owned_mask& b) {
            const auto order = ordinal_compare(a.mask->id, b.mask->id);
            return order == 0 ? a.mask < b.mask : order < 0;
        });
        for (const auto& [mask, owner] : near) {
            if (!enabled(layer, mask->kind))
                continue;
            if (const auto status = add(*owner, mask->kind, mask->footprint, &mask->support);
                status != plant_status::complete)
                return status;
        }
        return plant_status::complete;
    }
};

std::variant<plant_clearance, plant_failure> plant_clearance::prepare(const fp::FpScope& scope,
                                                                      const plant_ground& ground,
                                                                      plant_clearance_options options,
                                                                      plant_work* work) noexcept try {
    const auto& chunk = *ground.chunk_;
    const auto& layer = *chunk.layer;
    if (chunk.kernel == nullptr &&
        (chunk.mask_owners.size() != layer.masks.size() ||
         std::cmp_greater(chunk.blockers.size(), chunk.blocker_candidates) || chunk.masks_inspected < 0))
        return plant_status::invalid;
    plant_read_reach padding;
    for (const auto& grid : ground.grids_)
        if (!padding.include(scope, *grid.surface))
            return plant_status::not_representable;
    const auto reach = padding.distance(layer.edge_fade);
    const auto rectangle = plant_chunk_rectangle(scope, chunk);
    if (!rectangle)
        return plant_status::not_representable;
    // The managed support keeps its bounds in binary32 and widens those.
    const bounds read{outward(static_cast<double>(static_cast<float>(rectangle->min_x)) - reach, true),
                      outward(static_cast<double>(static_cast<float>(rectangle->min_z)) - reach, true),
                      outward(static_cast<double>(static_cast<float>(rectangle->max_x)) + reach, false),
                      outward(static_cast<double>(static_cast<float>(rectangle->max_z)) + reach, false)};

    plant_clearance made(ground, options);
    plant_work unused;
    builder build{made, scope, work != nullptr ? *work : unused};
    if (const auto status = build.rules(read); status != plant_status::complete)
        return status;
    if (const auto status = build.masks(read); status != plant_status::complete)
        return status;
    if ((!made.entries_.empty() || !made.doors_.empty()) && layer.support.kind == foliage::support_kind::space) {
        exact_value reference, below, above, low, high;
        if (exact_value::from_single(layer.support.reference_y, reference) != exact_status::ok ||
            exact_value::from_single(layer.support.search_below, below) != exact_status::ok ||
            reference.subtract(below, low) != exact_status::ok ||
            exact_value::from_single(layer.support.search_above, above) != exact_status::ok ||
            reference.add(above, high) != exact_status::ok)
            return plant_status::not_representable;
    }
    if (!made.entries_.empty() || !made.doors_.empty()) {
        const auto ordinals = stable_row_order(std::span(layer.ordinals), [](const auto& a, const auto& b) {
            return ordinal_compare(a.surface_id, b.surface_id);
        });
        for (auto& row : made.entries_)
            row.ordinal = ordinal_of(ordinals, row.seated);
        for (auto& row : made.doors_)
            row.ordinal = ordinal_of(ordinals, row.seated);
        made.grids_.reserve(ground.grids_.size());
        for (const auto& grid : ground.grids_)
            made.grids_.push_back({ordinal_of(ordinals, grid.surface->ground.id)});
        build.describe(ordinals);
    } else {
        build.describe({});
    }
    const auto visit_order = [](const entry& row) { return std::tie(row.level, row.rank); };
    std::ranges::sort(made.entries_, {}, visit_order);
    std::ranges::sort(made.doors_, {}, visit_order);
    if (std::ranges::any_of(made.doors_, [](const entry& row) { return row.target != nullptr; }))
        made.target_door_search_cost_ = plant_clearance_work::search_cost(made.doors_.size());
    made.prepare_doors();
    if (layer.edge_fade > 0 && options.cache_answers) {
        made.cardinals_.reserve(ground.grids_.size());
        for (const auto& grid : ground.grids_)
            made.cardinals_.push_back(
                grid.rows.empty() ? nullptr : std::make_unique<std::atomic<std::uint32_t>[]>(grid.rows.size()));
    }
    made.prepare_cell_answers();
    return made;
} catch (const limit_reached&) {
    return plant_status::capacity_exceeded;
} catch (const not_exact&) {
    return plant_status::not_representable;
} catch (const scene_refused& error) {
    if (error.status == scene_status::out_of_memory)
        return plant_allocation_failure();
    if (error.status == scene_status::capacity_exceeded)
        return plant_status::capacity_exceeded;
    return error.status == scene_status::not_representable ? plant_status::not_representable
                                                           : plant_status::unavailable;
} catch (const refusal_error& error) {
    switch (scene_classify(error.detail)) {
    case scene_status::out_of_memory:
        return plant_allocation_failure();
    case scene_status::capacity_exceeded:
        return plant_status::capacity_exceeded;
    case scene_status::not_representable:
        return plant_status::not_representable;
    default:
        return plant_status::unavailable;
    }
} catch (const std::bad_alloc&) {
    return plant_allocation_failure();
} catch (const std::length_error&) {
    return plant_status::capacity_exceeded;
}

std::optional<plant_clearance::tile>
plant_clearance::cell_answer::read(std::optional<std::string_view> space) noexcept {
    if (busy_.test_and_set(std::memory_order_acquire))
        return {};
    const auto result = present_ && space_ == space ? std::optional{value_} : std::nullopt;
    busy_.clear(std::memory_order_release);
    return result;
}

void plant_clearance::cell_answer::publish(std::optional<std::string_view> space, tile value) noexcept {
    if (busy_.test_and_set(std::memory_order_acquire))
        return;
    space_ = space;
    value_ = value;
    present_ = true;
    busy_.clear(std::memory_order_release);
}

void plant_clearance::prepare_cell_answers() {
    if (!options_.cache_answers || entries_.empty())
        return;

    std::size_t bytes = 0;
    for (std::size_t i = 0; i < grids_.size(); ++i) {
        grids_[i].first_cell = bytes / sizeof(cell_answer);
        const auto cells = ground_->grids_[i].rows.size();
        if (cells > (std::numeric_limits<std::size_t>::max() - bytes) / sizeof(cell_answer))
            return;
        bytes += cells * sizeof(cell_answer);
    }
    if (bytes != 0) {
        try {
            own_answers_ = std::make_unique<cell_answer[]>(bytes / sizeof(cell_answer));
        } catch (const std::bad_alloc&) {
            own_answers_.reset();
        }
    }
}

plant_clearance::tile plant_clearance::own_tile_reason(const fp::FpScope& scope, const plant_surface_point& point,
                                                       float x, float z, std::optional<std::int32_t>& ordinal,
                                                       plant_clearance_work& work) const {
    const auto exact = [&] { return tile_reason(scope, point, x, z, work, &ordinal); };
    if (!own_answers_ || !point.face)
        return exact();
    const auto grid = std::ranges::find_if(
        ground_->grids_, [&](const auto& row) { return row.surface->ground.id == point.face->patch.surface_id; });
    if (grid == ground_->grids_.end() || point.owner != grid->surface->ground.id)
        return exact();

    const auto at = grid->coordinates.locate({x, z});
    const auto cell = grid->find(at.column, at.row);
    if (!cell)
        return exact();
    const auto& info = grids_[static_cast<std::size_t>(grid - ground_->grids_.begin())];
    auto& answer = own_answers_[info.first_cell + *cell];
    if (const auto seen = answer.read(point.space)) {
        ordinal = info.ordinal;
        return *seen;
    }
    const auto found = exact();
    const auto* status = std::get_if<plant_status>(&found);
    if (status == nullptr || *status != plant_status::capacity_exceeded)
        answer.publish(point.space, found);
    return found;
}

struct plant_clearance::door_target {
    const foliage::binding* binding = nullptr;
    plant_target answer;
};

std::variant<bool, plant_status> plant_clearance::applies(const fp::FpScope& scope, const entry& of,
                                                          const plant_surface_point& point,
                                                          std::optional<std::int32_t> sample, float x, float z,
                                                          plant_clearance_work& work, door_target* kept) const {
    if (!point.owner)
        return false;
    // MapFoliageApplicability, the compatibility of an owner's surface with the sample's.
    const auto owner = of.ordinal;
    const bool roof = of.kind == clearance_kind::roof_above;
    const bool compatible = !owner    ? !roof && of.seated == *point.owner
                            : !sample ? false
                                      : (roof ? *owner > *sample : *owner == *sample);
    if (!compatible)
        return false;
    if (of.target == nullptr)
        return true;
    work.take(plant_clearance_work::target_cost);
    const auto binding_key = [](const foliage::binding& binding) {
        return std::tie(binding.kind, binding.id, binding.reference_y, binding.search_below, binding.search_above);
    };
    if (kept != nullptr && kept->binding != nullptr && binding_key(*kept->binding) == binding_key(*of.target))
        return kept->answer.surface == point.owner;
    exact_xz at;
    if (exact_value::from_single(x, at.x) != exact_status::ok || exact_value::from_single(z, at.z) != exact_status::ok)
        return plant_status::not_representable;
    if (options_.target_questions != nullptr)
        options_.target_questions->fetch_add(1, std::memory_order_relaxed);
    const auto target = ground_->space_.target(scope, *of.target, at);
    if (target.status != plant_status::complete)
        return target.status;
    if (kept != nullptr)
        *kept = {of.target, target};
    return target.surface == point.owner;
}

plant_clearance::tile plant_clearance::tile_reason(const fp::FpScope& scope, const plant_surface_point& point, float x,
                                                   float z, plant_clearance_work& work,
                                                   std::optional<std::int32_t>* accepted_ordinal) const {
    if (point.status != plant_status::complete)
        return point.status;
    if (point.reason != plant_reason::accepted)
        return point.reason;
    if (chunk_->layer->exclude_indoors && point.space) {
        const auto room = ground_->indoor(*point.space);
        if (const auto* status = std::get_if<plant_status>(&room))
            return *status;
        if (*std::get_if<bool>(&room))
            return plant_reason::indoor;
    }
    const auto grid = point.face
                          ? std::ranges::find_if(
                                ground_->grids_,
                                [&](const auto& row) { return row.surface->ground.id == point.face->patch.surface_id; })
                          : ground_->grids_.end();
    if (grid == ground_->grids_.end())
        return plant_reason::outside_domain;
    const auto at = grid->coordinates.locate({x, z});
    const auto centre = grid->coordinates.centre(scope, {at.column, at.row});
    if (const auto* error = std::get_if<plant_status>(&centre))
        return *error;
    const auto [centre_x, centre_z] = *std::get_if<float_xz>(&centre);
    const auto ordinal =
        grids_.empty() ? std::nullopt : grids_[static_cast<std::size_t>(grid - ground_->grids_.begin())].ordinal;
    if (accepted_ordinal != nullptr)
        *accepted_ordinal = ordinal;
    auto reason = plant_reason::accepted;
    if (!entries_.empty())
        work.take(plant_clearance_work::search_cost(entries_.size()));
    for (const auto& of : entries_) {
        if (options_.mask_candidates != nullptr)
            options_.mask_candidates->fetch_add(1, std::memory_order_relaxed);
        if (!in_bounds(centre_x, centre_z, of.min_x, of.min_z, of.max_x, of.max_z))
            continue;
        work.take(1);
        const auto applied = applies(scope, of, point, ordinal, centre_x, centre_z, work);
        if (const auto* status = std::get_if<plant_status>(&applied))
            return *status;
        if (!*std::get_if<bool>(&applied))
            continue;
        exact_xz p;
        if (exact_value::from_single(centre_x, p.x) != exact_status::ok ||
            exact_value::from_single(centre_z, p.z) != exact_status::ok)
            return plant_status::not_representable;
        bool inside = true;
        for (std::size_t i = 0; inside && i < of.corners.size(); ++i) {
            const auto& a = of.corners[i];
            const auto& b = of.corners[(i + 1) % of.corners.size()];
            exact_value across, down, to_x, to_z, left, right, cross;
            if (b.x.subtract(a.x, across) != exact_status::ok || p.z.subtract(a.z, to_z) != exact_status::ok ||
                across.multiply(to_z, left) != exact_status::ok || b.z.subtract(a.z, down) != exact_status::ok ||
                p.x.subtract(a.x, to_x) != exact_status::ok || down.multiply(to_x, right) != exact_status::ok ||
                left.subtract(right, cross) != exact_status::ok)
                return plant_status::not_representable;
            inside = !(cross < exact_value{});
        }
        if (!inside)
            continue;
        if (of.kind == clearance_kind::solid)
            return plant_reason::solid;
        reason = plant_reason::roof_above;
    }
    return reason;
}

std::variant<float, plant_status> plant_clearance::edge(const fp::FpScope& scope, const plant_surface_point& point,
                                                        float x, float z, plant_worker& worker,
                                                        plant_clearance_work& work) const {
    const float fade = chunk_->layer->edge_fade;
    if (fade <= 0 || !point.face)
        return 1.0F;
    const auto grid = std::ranges::find_if(
        ground_->grids_, [&](const auto& row) { return row.surface->ground.id == point.face->patch.surface_id; });
    if (grid == ground_->grids_.end())
        return 1.0F;
    auto* words =
        cardinals_.empty() ? nullptr : cardinals_[static_cast<std::size_t>(grid - ground_->grids_.begin())].get();
    const auto at = grid->coordinates.locate({x, z});
    const float cell = grid->coordinates.world_cell_size();
    const float fx = at.tx - static_cast<float>(at.column), fz = at.tz - static_cast<float>(at.row);
    const std::array<std::tuple<std::int64_t, std::int64_t, float>, 4> around{
        {{at.column - 1, at.row, fx * cell},
         {at.column + 1, at.row, (1.0F - fx) * cell},
         {at.column, at.row - 1, fz * cell},
         {at.column, at.row + 1, (1.0F - fz) * cell}}};
    float factor = 1.0F;
    for (const auto& [column, row, distance] : around) {
        // The cell itself, or for a hole or a rim a fixed neighbour that holds the outcome for it.
        const std::array<std::pair<std::int64_t, std::int64_t>, 5> owners{
            {{column, row}, {column + 1, row}, {column - 1, row}, {column, row + 1}, {column, row - 1}}};
        std::atomic<std::uint32_t>* word = nullptr;
        std::uint32_t shift = 0;
        if (words != nullptr)
            for (std::uint32_t i = 0; i < owners.size(); ++i)
                if (const auto index = grid->find(owners[i].first, owners[i].second)) {
                    word = &words[*index];
                    shift = 4 * i;
                    break;
                }
        auto outcome = word == nullptr ? 0U : (word->load(std::memory_order_relaxed) >> shift) & 15U;
        if (outcome == 0) {
            const auto centre = grid->coordinates.centre(scope, {column, row});
            tile found;
            if (const auto* error = std::get_if<plant_status>(&centre))
                found = *error;
            else {
                const auto [centre_x, centre_z] = *std::get_if<float_xz>(&centre);
                const auto neighbour = ground_->decide(scope, {centre_x, centre_z}, 1.0F, worker);
                found = tile_reason(scope, neighbour, centre_x, centre_z, work);
            }
            if (const auto* status = std::get_if<plant_status>(&found)) {
                // A missing allocation also reports capacity exceeded. The next sample may succeed.
                if (*status == plant_status::capacity_exceeded)
                    return *status;
                outcome = refused_outcome + static_cast<std::uint32_t>(*status);
            } else
                outcome =
                    *std::get_if<plant_reason>(&found) == plant_reason::accepted ? clear_outcome : blocked_outcome;
            if (word != nullptr)
                word->fetch_or(outcome << shift, std::memory_order_relaxed);
        }
        if (outcome >= refused_outcome)
            return static_cast<plant_status>(outcome - refused_outcome);
        if (outcome != clear_outcome)
            factor = std::min(factor, distance / fade);
    }
    return std::clamp(factor, 0.0F, 1.0F);
}

plant_door_bounds plant_clearance::door_bounds(const entry& door) noexcept {
    const bounds original{door.min_x, door.min_z, door.max_x, door.max_z};
    if (door.target != nullptr)
        return original;

    // Include float subtraction and distance rounding before clipping to the original proxy.
    const double radius = door.door_radius;
    const auto reach = radius + std::max(1e-3, radius * 1e-6);
    const auto clipped = original.intersected(
        {door.centre_x - reach, door.centre_z - reach, door.centre_x + reach, door.centre_z + reach});
    return clipped.min_x <= clipped.max_x && clipped.min_z <= clipped.max_z ? clipped : original;
}

void plant_clearance::prepare_doors() {
    if (!options_.cache_answers || doors_.empty())
        return;
    try {
        door_index_.emplace(doors_.size(), [&](std::size_t i) { return door_bounds(doors_[i]); });
    } catch (const std::bad_alloc&) {
        door_index_.reset();
    } catch (const std::length_error&) {
        door_index_.reset();
    }
}

plant_clearance::tile plant_clearance::door_reason(const fp::FpScope& scope, const plant_surface_point& point, float x,
                                                   float z, std::optional<std::int32_t> ordinal, plant_worker& worker,
                                                   plant_clearance_work& work) const {
    const bool targeted = target_door_search_cost_ != 0;
    work.take(target_door_search_cost_);
    door_target kept{};
    auto* target = options_.cache_answers && chunk_->admission == nullptr ? &kept : nullptr;
    const auto visit = [&](const entry& door) -> tile {
        if (options_.door_candidates != nullptr)
            options_.door_candidates->fetch_add(1, std::memory_order_relaxed);
        if (targeted) {
            if (!door_bounds(door).contains(x, z))
                return plant_reason::accepted;
            work.take(1);
        } else if (!in_bounds(x, z, door.min_x, door.min_z, door.max_x, door.max_z)) {
            return plant_reason::accepted;
        }
        const auto applied = applies(scope, door, point, ordinal, x, z, work, target);
        if (const auto* status = std::get_if<plant_status>(&applied))
            return *status;
        const float dx = x - door.centre_x, dz = z - door.centre_z;
        return *std::get_if<bool>(&applied) && std::sqrt(dx * dx + dz * dz) < door.door_radius ? plant_reason::door
                                                                                               : plant_reason::accepted;
    };
    const auto accepted = [](const tile& outcome) {
        const auto* reason = std::get_if<plant_reason>(&outcome);
        return reason != nullptr && *reason == plant_reason::accepted;
    };
    const auto nearby = door_index_ ? door_index_->query(x, z, worker.door_hits) : std::nullopt;
    if (nearby) {
        for (const auto i : *nearby) {
            const auto outcome = visit(doors_[i]);
            if (!accepted(outcome))
                return outcome;
        }
    } else {
        for (const auto& door : doors_) {
            const auto outcome = visit(door);
            if (!accepted(outcome))
                return outcome;
        }
    }
    return plant_reason::accepted;
}

plant_surface_point plant_clearance::evaluate(const fp::FpScope& scope, const plant_surface_point& point, float x,
                                              float z, plant_worker& worker,
                                              plant_clearance_work* budget) const noexcept try {
    if (point.status != plant_status::complete)
        return plant_refused({point.status, point.refusal});
    if (point.reason != plant_reason::accepted)
        return point;
    auto result = point;
    const auto reject = [&](plant_reason reason) {
        result.reason = reason;
        result.density = 0;
        return result;
    };
    plant_clearance_work direct;
    auto& work = budget == nullptr ? direct : *budget;
    std::optional<std::int32_t> ordinal;
    if (worker.cell_metrics != nullptr && options_.cache_answers && !entries_.empty() && !own_answers_)
        ++worker.cell_metrics->uncached_clearance_queries;
    const auto reason = own_tile_reason(scope, point, x, z, ordinal, work);
    if (const auto* status = std::get_if<plant_status>(&reason))
        return plant_refused(*status);
    const auto clearance_reason = *std::get_if<plant_reason>(&reason);
    if (clearance_reason != plant_reason::accepted)
        return reject(clearance_reason);
    const auto door = door_reason(scope, point, x, z, ordinal, worker, work);
    if (const auto* status = std::get_if<plant_status>(&door))
        return plant_refused(*status);
    if (*std::get_if<plant_reason>(&door) == plant_reason::door)
        return reject(plant_reason::door);
    const auto factor = edge(scope, point, x, z, worker, work);
    if (const auto* status = std::get_if<plant_status>(&factor))
        return plant_refused(*status);
    const float faded = *std::get_if<float>(&factor);
    result.reason = faded <= 0 ? plant_reason::edge_zero : plant_reason::accepted;
    result.density = std::clamp(point.density * faded, 0.0F, 1.0F);
    return result;
} catch (const plant_clearance_exhausted&) {
    return plant_refused({plant_status::capacity_exceeded, refusal_reason::work_capacity_exceeded});
} catch (const std::bad_alloc&) {
    return plant_refused(plant_allocation_failure());
} catch (const std::length_error&) {
    return plant_refused(plant_status::capacity_exceeded);
}

} // namespace khaoz::worlddata::map
