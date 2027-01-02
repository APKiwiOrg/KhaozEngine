#include "scene_demand.hpp"

#include "answer_errors.hpp"
#include "effective_seats.hpp"
#include "filled.hpp"
#include "lattice_answer.hpp"
#include "membership_coordinates.hpp"
#include "refusal_error.hpp"
#include "resource_pose.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "scene_ground_search.hpp"
#include "surface_scope.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <deque>
#include <filesystem>
#include <limits>
#include <set>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
constexpr auto infinity = std::numeric_limits<double>::infinity();

} // namespace

std::string scene_scope_identity(const fp::FpScope& fp, const scene_scope& scope, std::string_view surfaces) {
    sha256_stream hash;
    std::string text;
    form_writer out(fp, text, member_order::written, hash);
    out.array([&] {
        out.text("kemap/scene-scope/1");
        out.text(surfaces);
        for (const auto value : {scope.draw.min_x, scope.draw.min_y, scope.draw.min_z, scope.draw.max_x,
                                 scope.draw.max_y, scope.draw.max_z, scope.motion_padding})
            out.integer(std::bit_cast<std::int64_t>(value));
        out.integer(static_cast<std::uint8_t>(scope.channels));
    });
    out.flush();
    return hex_text(hash.digest());
}

scene_box scene_discovery_bounds(const scene_scope& scope) {
    if (auto error = check_scope(scope.surfaces))
        throw scene_refused{scene_status::invalid, std::move(error)};
    const auto& draw = scope.draw;
    const auto values =
        std::array{draw.min_x, draw.min_y, draw.min_z, draw.max_x, draw.max_y, draw.max_z, scope.motion_padding};
    const auto channels = static_cast<std::uint8_t>(scope.channels);
    if (channels > static_cast<std::uint8_t>(scene_channels::all) || scope.motion_padding < 0 ||
        !std::ranges::all_of(
            values, [](double value) { return std::isfinite(value); }) ||
        draw.min_x > draw.max_x || draw.min_y > draw.max_y || draw.min_z > draw.max_z)
        throw scene_refused{scene_status::invalid, refusal(reason::bounds_invalid).operation("SceneScope")};
    const scene_box expanded{draw.min_x - scope.motion_padding, -infinity, draw.min_z - scope.motion_padding,
                             draw.max_x + scope.motion_padding, infinity,  draw.max_z + scope.motion_padding};
    if (!std::isfinite(expanded.min_x) || !std::isfinite(expanded.min_z) || !std::isfinite(expanded.max_x) ||
        !std::isfinite(expanded.max_z))
        throw scene_refused{scene_status::invalid, refusal(reason::bounds_invalid).operation("SceneScope")};
    return expanded;
}

namespace {

exact_point support_marker_position(const fp::FpScope& scope, const scene_marker_seat& seat) {
    exact_point point{};
    require(exact_value::from_single(seat.position.x, point.x));
    require(exact_value::from_single(seat.position.y, point.y));
    require(exact_value::from_single(seat.position.z, point.z));
    if (seat.pose)
        point = scene_value(resource_pose(*seat.pose).point(scope, point));
    return point;
}

/// What stands outside of the world is refused with its name, when the scene is resolved.
bool in_world(double x, double z) noexcept { return std::max(std::abs(x), std::abs(z)) <= pose_world_limit; }

bool physical(std::string_view kind) noexcept { return kind == "Surface" || kind == "Record" || kind == "Patch"; }

bool draw_kind(std::string_view kind, scene_channels channels) noexcept {
    const auto bits = static_cast<unsigned>(channels);
    if (kind == "Placement")
        return (bits & static_cast<unsigned>(scene_channels::placements)) != 0;
    if (physical(kind))
        return (bits &
                (static_cast<unsigned>(scene_channels::terrain) | static_cast<unsigned>(scene_channels::rooms))) != 0;
    if (kind == "WaterBody" || kind == "WaterMedium")
        return (bits & static_cast<unsigned>(scene_channels::water)) != 0;
    if (kind == "Foliage")
        return (bits & static_cast<unsigned>(scene_channels::foliage)) != 0;
    return (bits & static_cast<unsigned>(scene_channels::annotations)) != 0;
}

class scene_discovery {
  public:
    scene_discovery(const scene_generation& capture, scene_demand_result& result, scene_demand_limits limits,
                    scene_acquisition_admission* shared, scene_acquisition_admission::workspace* workspace)
        : capture_(capture), result_(result), limits_(limits), shared_(shared), workspace_(workspace) {}

    void run(const fp::FpScope& fp, scene_manifest manifest, scene_scope scope,
             std::optional<scene_foliage_demand> foliage, scene_merge_mode mode) {
        if (limits_.selected_resources < 0 || limits_.prepared_bytes < 0)
            throw scene_refused{scene_status::invalid, refusal(reason::value_outside_range).operation("SceneDemand")};
        const auto draw = scene_discovery_bounds(scope);
        if (foliage)
            reserve(foliage->prepared_bytes);
        reserve(128U + 4U * scope.surfaces.roles.size() +
                8U * (scope.surfaces.space_ids ? scope.surfaces.space_ids->size() : 0));
        const std::vector roles(scope.surfaces.roles.begin(), scope.surfaces.roles.end());
        scope.surfaces.roles = roles;
        std::vector<std::string_view> space_ids;
        if (scope.surfaces.space_ids) {
            space_ids.assign(scope.surfaces.space_ids->begin(), scope.surfaces.space_ids->end());
            scope.surfaces.space_ids = space_ids;
        }
        result_.scope_digest = scene_scope_identity(fp, scope, scene_value(scope_digest(scope.surfaces)));
        manifest.before_reads(capture_.lease());
        if (foliage)
            for (const auto name : foliage->owners)
                add_key(name);
        discover(draw, [&](const scene_resource& row) { return draw_kind(row.key.kind, scope.channels); });
        placed_ = foliage.has_value();
        seat_limits_ = scope.surfaces.limits;
        main_searched_ = !foliage || static_cast<std::uint8_t>(scope.channels) != 0;
        scene_ground_search main(capture_, scope.surfaces, placed_);
        discover_ground(main, main_searched_);
        if (foliage)
            for (const auto& window : foliage->seats) {
                scene_ground_search seat(capture_, window, placed_);
                discover_seat(seat, false);
            }
        while (!pending_.empty()) {
            const auto id = pending_.front();
            pending_.pop_front();
            visit(fp, capture_.contents().owners.find(id)->second);
        }
        result_.discovery_bytes = prepared_;
        result_.source_bytes = foliage_work_.source_bytes;
        if (mode == scene_merge_mode::merge_owners)
            reserve(4096U + 128U * owners_.size() + 128U * native_patches_.size());
        result_.owners.assign(owners_.begin(), owners_.end());
        if (mode == scene_merge_mode::merge_owners)
            result_.merged = scene_value(merge_scene_owners(result_.backing, result_.owners));
    }

    void publish() {
        result_.prepared_bytes = prepared_;
        result_.foliage_work = foliage_work_;
        result_.metadata_rows = required_.size();
        result_.required.assign(required_.begin(), required_.end());
        result_.native_patches.assign(native_patches_.begin(), native_patches_.end());
    }

  private:
    struct patch_less {
        bool operator()(patch_key_view left, patch_key_view right) const noexcept {
            return key_compare(left, right) < 0;
        }
    };

    [[noreturn]] void limit(std::string_view name, scene_capacity_demand demand) const {
        auto error = refusal(reason::work_capacity_exceeded).budget(name).limit(demand.allowance);
        if (demand.requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
            error.actual_count(static_cast<std::int64_t>(demand.requested));
        throw limit_reached(std::move(error));
    }

    void reserve(std::uint64_t amount) {
        if (owner_workspace_)
            owner_workspace_->reserve(amount);
        else if (workspace_)
            workspace_->reserve(amount);
        const auto attempted = prepared_ + amount;
        if (attempted > static_cast<std::uint64_t>(limits_.prepared_bytes) || attempted < prepared_)
            limit("MaxPreparedBytes", {attempted, limits_.prepared_bytes});
        prepared_ = attempted;
    }

    void before_key(scene_dependency_key key) {
        if (shared_)
            shared_->before_resource(key.kind, key.id);
        if (required_.size() >= static_cast<std::size_t>(limits_.selected_resources))
            limit("MaxSelectedResources", {required_.size() + 1, limits_.selected_resources});
        if (limits_.foliage) {
            const auto& foliage = *limits_.foliage;
            if (key.kind == "Foliage")
                before_foliage("MaxChunkDescriptors", foliage_work_.chunks, 1, foliage.chunks);
            else if (key.kind == "Placement")
                before_foliage("MaxPlacements", foliage_work_.placements, 1, foliage.placements);
            else if (key.kind == "Patch")
                before_foliage("MaxSurfacePatches", foliage_work_.patches, 1, foliage.patches);
        }
        reserve(512);
    }

    void before_foliage(std::string_view name, std::uint64_t& count, std::uint64_t extra, std::int64_t ceiling) {
        if (ceiling < 0 || count + extra > static_cast<std::uint64_t>(ceiling))
            limit(name, {count + extra, ceiling});
        count += extra;
    }

    bool admit(scene_dependency_key key) {
        if (required_.contains(key))
            return false;
        before_key(key);
        required_.insert(key);
        return true;
    }

    void add_owner(std::string_view id) {
        if (owners_.contains(id))
            return;
        if (owners_.size() >= static_cast<std::size_t>(limits_.selected_resources))
            limit("MaxSelectedResources", {owners_.size() + 1, limits_.selected_resources});
        owners_.insert(id);
        pending_.push_back(id);
        for (const auto key : capture_.contents().owners.find(id)->second.resources)
            (void)admit(key);
    }

    void add_patch(patch_key_view key) {
        const auto entry = capture_.native().patches.find(scene_patch_id(key));
        if (entry == capture_.native().patches.end()) {
            const auto name = scene_patch_id(key);
            add_key({"Patch", name});
            return;
        }
        if (admit({"Patch", entry->first}))
            native_patches_.insert(entry->second->key.view());
    }

    void add_key(scene_dependency_key key) {
        if (required_.contains(key))
            return;
        before_key(key);
        key = keep(key);
        required_.insert(key);
        const auto row = capture_.contents().rows.find(key);
        if (row != capture_.contents().rows.end())
            if (const auto owner = row->second.owner) {
                add_owner(*owner);
                return;
            }
        if (key.kind == "Patch") {
            const auto found = capture_.native().patches.find(key.id);
            if (found != capture_.native().patches.end()) {
                native_patches_.insert(found->second->key.view());
                return;
            }
        } else if (key.kind == "Record") {
            const auto found = capture_.native().records.find(key.id);
            if (found != capture_.native().records.end()) {
                add_patch(found->second);
                return;
            }
        } else if (key.kind == "Surface" && capture_.lease().surface(key.id)) {
            result_.native_surfaces.push_back(key.id);
            return;
        }
        if (key.kind == "Foliage" && row != capture_.contents().rows.end()) {
            result_.foliage_selection.push_back(key.id);
            return;
        }
        if (capture_.contents().globals.contains(key))
            return;
        result_.unavailable.push_back(key);
        throw scene_refused{scene_status::missing,
                            refusal(reason::reference_missing).entity_id(key.id).child_kind(key.kind)};
    }

    scene_dependency_key keep(scene_dependency_key key) {
        const auto row = capture_.contents().rows.find(key);
        if (row != capture_.contents().rows.end())
            return row->second.key;
        if (!transient_)
            transient_ = std::make_shared<std::set<std::string, ordinal_less>>();
        return {*transient_->emplace(key.kind).first, *transient_->emplace(key.id).first};
    }

    template <typename Filter> void discover(scene_box bounds, const Filter& filter) {
        const scene_row_filter accepts{&filter, [](const void* context, const scene_resource& row) {
                                           return (*static_cast<const Filter*>(context))(row);
                                       }};
        const auto hits = capture_.spatial().query(
            bounds, accepts, static_cast<std::size_t>(limits_.selected_resources), result_.nodes_visited);
        for (const auto key : hits)
            add_key(key);
    }

    void discover_ground(scene_ground_search& window, bool asked = true) {
        if (result_.windows.empty())
            result_.main_paint = window.includes_paint();
        else if (!window.includes_paint()) {
            if (workspace_)
                workspace_->reserve(2 * sizeof(std::size_t));
            result_.windows_without_paint.push_back(result_.windows.size());
        }
        result_.windows.push_back(window.extent());
        if (asked)
            discover(window.box(), [&](const scene_resource& row) { return window.finds(row); });
    }

    void discover_seat(exact_point point) {
        const auto scope = support_seat_scope(point, seat_limits_);
        if (auto error = check_scope(scope))
            reject(*error);
        scene_ground_search seat(capture_, scope, placed_);
        discover_seat(seat, true);
    }

    void discover_seat(scene_ground_search& seat, bool automatic) {
        const auto covered = main_searched_ && result_.windows.front().covers(seat.extent());
        const auto paint_only = covered && !result_.main_paint && seat.includes_paint();
        if (automatic && covered && !paint_only)
            return;
        constexpr std::uint64_t seat_row = 128;
        static_assert(2 * sizeof(membership_rect) <= seat_row);
        if (workspace_ && (automatic || paint_only))
            workspace_->reserve(seat_row);
        if (paint_only)
            result_.paint_only_windows.push_back(seat.extent());
        else
            discover_ground(seat);
    }

    void visit(const fp::FpScope& scope, const scene_owner& owner) {
        const auto preparation = prepared_;
        if (workspace_)
            owner_workspace_.emplace(workspace_->subscope());
        for (const auto edge : owner.owner_edges) {
            ++result_.memberships;
            add_owner(edge);
        }
        for (const auto name : owner.resources)
            for (const auto dependency : capture_.contents().rows.find(name)->second.dependencies)
                add_key(dependency);
        const auto bytes = 512U * owner.resources.size();
        auto source_bytes = foliage_work_.source_bytes;
        if (shared_)
            shared_->require_source(bytes);
        if (limits_.foliage)
            before_foliage("MaxSourceUtf8Bytes", source_bytes, bytes, limits_.foliage->source_bytes);
        else
            source_bytes += bytes;
        reserve(bytes);
        foliage_work_.source_bytes = source_bytes;
        if (shared_)
            shared_->record_source(bytes);
        ++result_.payload_reads;
        for (const auto& attachment : owner.attachments)
            for (const auto& child : attachment.children) {
                if (child.local_child.kind == "Surface") {
                    const auto native = capture_.native().by_surface.find(child.world_id);
                    if (native != capture_.native().by_surface.end())
                        for (const auto* row : native->second)
                            add_patch(row->key.view());
                }
                if (const auto anchor = child.anchor)
                    add_patch(*anchor);
            }
        for (const auto key : owner.resources) {
            if (key.kind != "Surface")
                continue;
            const auto& row = capture_.contents().rows.find(key)->second;
            const auto native_surface = [&](scene_dependency_key dependency) {
                return dependency.kind == "Surface" && capture_.lease().surface(dependency.id);
            };
            if (!std::ranges::any_of(row.dependencies, native_surface))
                continue;
            std::set<std::string_view, ordinal_less> target_ids;
            for (const auto dependency : row.dependencies)
                target_ids.insert(dependency.id);
            discover(filled(row.bounds), [&](const scene_resource& found) {
                return found.key.kind == "Patch" &&
                       target_ids.contains(capture_.native().patches.find(found.key.id)->second->key.surface_id);
            });
        }
        for (const auto& footprint : owner.footprints)
            result_.footprints.push_back(&footprint);
        for (const auto& [x, z] : owner.placement_seats)
            if (in_world(x, z))
                discover_seat(
                    {lattice_value(freeze_coordinate(scope, x)), {}, lattice_value(freeze_coordinate(scope, z))});
        for (const auto& marker : owner.marker_seats)
            if (const auto point = support_marker_position(scope, marker);
                in_world(point.x.to_double(scope), point.z.to_double(scope)))
                discover_seat(point);
        owner_workspace_.reset();
        prepared_ = preparation;
    }

  public:
    void publish_text() { result_.retained_names = std::move(transient_); }

  private:
    const scene_generation& capture_;
    scene_demand_result& result_;
    scene_demand_limits limits_;
    scene_acquisition_admission* shared_;
    scene_acquisition_admission::workspace* workspace_;
    std::optional<scene_acquisition_admission::workspace> owner_workspace_;
    std::uint64_t prepared_ = 0;
    space_query_limits seat_limits_{};
    bool placed_ = false;
    bool main_searched_ = false;
    scene_foliage_discovery_work foliage_work_;
    std::set<scene_dependency_key, scene_key_less> required_;
    std::set<std::string_view, ordinal_less> owners_;
    std::deque<std::string_view> pending_;
    std::set<patch_key_view, patch_less> native_patches_;
    std::shared_ptr<std::set<std::string, ordinal_less>> transient_;
};

} // namespace

std::variant<std::string, refusal> hash_scene_scope(const scene_scope& scope) noexcept {
    try {
        const fp::FpScope fp;
        return scene_scope_identity(fp, scope, scene_value(scope_digest(scope.surfaces)));
    } catch (const refusal_error& failure) {
        return failure.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

scene_demand_result discover_scene(scene_manifest manifest, std::shared_ptr<const scene_generation> source,
                                   const scene_scope& scope, scene_demand_limits limits,
                                   std::optional<scene_foliage_demand> foliage, scene_merge_mode mode,
                                   scene_acquisition_admission* shared,
                                   scene_acquisition_admission::workspace* workspace) noexcept {
    scene_demand_result result{};
    result.backing = std::move(source);
    if (!result.backing) {
        result.status = scene_status::invalid;
        return result;
    }
    try {
        const fp::FpScope fp;
        scene_discovery work(*result.backing, result, limits, shared, workspace);
        try {
            work.run(fp, manifest, scope, foliage, mode);
        } catch (scene_refused& error) {
            result.status = error.status;
            result.detail = std::move(error.detail);
        } catch (refusal_error& error) {
            result.status = scene_classify(error.detail);
            result.detail = std::move(error.detail);
        } catch (limit_reached& error) {
            result.status = scene_classify(error.detail);
            result.detail = std::move(error.detail);
        } catch (const not_exact&) {
            result.status = scene_status::not_representable;
        }
        work.publish();
        work.publish_text();
    } catch (const std::bad_alloc&) {
        result = {};
        result.status = scene_status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        result = {};
        result.status = scene_status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error&) {
        result.status = scene_status::corrupt;
    }
    return result;
}

} // namespace khaoz::worlddata::map
