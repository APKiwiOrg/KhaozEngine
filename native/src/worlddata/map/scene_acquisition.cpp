#include "scene_acquisition.hpp"

#include "answer_errors.hpp"
#include "effective_acquire.hpp"
#include "membership_coordinates.hpp"
#include "scene_capture_checks.hpp"
#include "scene_dependency_store.hpp"
#include "scene_effective_input.hpp"
#include "scene_paint.hpp"
#include "scene_preparation_inventory.hpp"
#include "scene_surface_admission.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <filesystem>
#include <functional>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using status = scoped_scene_status;
using scene_workspace = scene_acquisition_admission::workspace;

struct admitted_scene {
    std::shared_ptr<const scene_acquisition_admission::retention> inventory;
    std::vector<std::shared_ptr<const scene_acquisition_admission::retention>> patches;
    std::shared_ptr<const scoped_scene> scene;
};

struct admitted_product {
    std::shared_ptr<const scene_acquisition_admission::retention> inventory;
    std::shared_ptr<const effective_product> value;
};

bool owns_patch(effective_source_input source, const space_patch_read& read) noexcept {
    const auto item = std::ranges::lower_bound(source.patches, read.key, surface_detail::key_less{},
                                               [](const auto& row) { return row.patch->data().key; });
    return item != source.patches.end() && item->patch == read.payload;
}

struct failed_scene final : std::exception {
    failed_scene(status result, std::optional<refusal> cause = {}, std::optional<refusal> exceeded = {}) noexcept
        : state(result), detail(std::move(cause)), capacity(std::move(exceeded)) {}

    status state;
    std::optional<refusal> detail{};
    std::optional<refusal> capacity{};
};

status scoped_status(scene_native_status source) noexcept {
    switch (source) {
    case scene_native_status::incomplete:
        return status::incomplete;
    case scene_native_status::missing:
        return status::missing;
    case scene_native_status::corrupt:
        return status::corrupt;
    case scene_native_status::capacity_exceeded:
        return status::capacity_exceeded;
    case scene_native_status::not_representable:
        return status::not_representable;
    }
    return status::invalid;
}

failed_scene classify_refusal(const refusal& detail) noexcept {
    const auto state = scene_classify(detail);
    const auto capacity = state == scene_status::capacity_exceeded ? std::optional(detail) : std::nullopt;
    return {scoped_status(state), detail, capacity};
}

void demand_limit(std::string_view budget, std::uint64_t count, std::int64_t maximum) {
    if (maximum >= 0 && count <= static_cast<std::uint64_t>(maximum))
        return;
    auto capacity = refusal(reason::work_capacity_exceeded).budget(budget).limit(maximum);
    if (count <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
        capacity.actual_count(static_cast<std::int64_t>(count));
    throw failed_scene{status::capacity_exceeded, capacity, capacity};
}

std::shared_ptr<const effective_product>
resolve_product(const scene_source& source, const scene_effective_input& input, const space_query_limits& query,
                std::uint64_t input_bytes, const scene_acquisition_limits& limits, scene_acquisition_work& work,
                scene_surface_admission& admission, scene_workspace* workspace) {
    const auto water = input.enumeration.authored.water_media;
    const auto bodies = input.enumeration.authored.water_bodies;
    const auto has_water = (water && !water->empty()) || (bodies && !bodies->empty());
    auto enumeration =
        scene_value(enumerate_effective_children(source.root(), source.assets_owner(), input.enumeration));
    std::optional<scene_workspace> construction;
    if (workspace) {
        construction.emplace(workspace->subscope());
        construction->reserve(scene_context_workspace(*enumeration));
    }
    auto context = scene_value(build_effective_context(std::move(enumeration)));
    if (workspace)
        workspace->reserve(scene_product_workspace(context->source()));
    const auto ceiling = static_cast<std::uint64_t>(limits.demand.prepared_bytes);
    paint_face_work faces{static_cast<std::uint64_t>(limits.prepared_faces), 0, admission.shared()};
    const effective_product_request request{.native = input.native,
                                            .limits = query,
                                            .authored_water_present = has_water,
                                            .prepared_bytes = static_cast<std::size_t>(ceiling - input_bytes),
                                            .scene_faces = &faces,
                                            .admission = &admission,
                                            .construction = construction ? &*construction : nullptr,
                                            .product_rows = workspace};
    auto product = build_effective_product(std::move(context), request);
    work.prepared_faces = faces.admitted;
    const auto total_bytes_refusal = [&](const refusal& error) {
        if (error.budget().view() == "MaxPreparedBytes" && error.has(refusal_field::actual_count)) {
            const auto asked = static_cast<std::uint64_t>(error.actual_count());
            demand_limit("MaxPreparedBytes", input_bytes + asked, limits.demand.prepared_bytes);
        }
    };
    if (const auto* error = std::get_if<refusal>(&product)) {
        total_bytes_refusal(*error);
        if ((error->reason == reason::support_unresolved || error->reason == reason::marker_support_unresolved) &&
            error->has(refusal_field::budget) && error->has(refusal_field::limit))
            throw failed_scene{status::capacity_exceeded, *error, *error};
        reject(*error);
    }
    if (const auto* error = std::get_if<findings_refusal>(&product))
        reject(error->first);
    if (const auto* error = std::get_if<paint_capacity_refusal>(&product)) {
        total_bytes_refusal(error->capacity);
        throw failed_scene{status::capacity_exceeded, error->first, error->capacity};
    }
    if (auto* result = std::get_if<std::shared_ptr<const effective_product>>(&product))
        return std::move(*result);
    reject(refusal(reason::prefab_state_unreadable));
}

void observe_view(scene_witness_inventory& witness, const scoped_acquisition& acquired) {
    const auto& view = acquired.view();
    witness.observe(view);
    if (view.status == space_acquire_status::complete)
        return;
    if (view.status == space_acquire_status::capacity_exceeded)
        throw failed_scene{status::capacity_exceeded, acquired.capacity(), acquired.capacity()};
    if (view.status == space_acquire_status::not_representable)
        throw failed_scene{status::not_representable};
    if (std::ranges::find(view.unavailable, surface_patch_status::corrupt, &space_unavailable::status) !=
        view.unavailable.end())
        throw failed_scene{status::corrupt};
    if (std::ranges::find(view.unavailable, surface_patch_status::missing, &space_unavailable::status) !=
        view.unavailable.end())
        throw failed_scene{status::missing};
    throw failed_scene{status::incomplete};
}

std::shared_ptr<const scoped_acquisition> acquire_view(const std::shared_ptr<const effective_product>& product,
                                                       const space_scope& scope, scene_surface_admission& admission,
                                                       scene_workspace* workspace, bool ground_alone) {
    admission.before_scope(scope);
    const std::array hashes{product->context().source().digest};
    const acquisition_request request{scope, hashes, 2, 2, workspace, product, ground_alone};
    auto acquired = std::visit(
        [&](const auto& source) { return acquire_effective(source, request, {.scene_admission = admission.shared()}); },
        product->source());
    if (const auto* error = std::get_if<refusal>(&acquired);
        error && error->reason == reason::geometry_not_representable && error->operation().view() == "LocalScope")
        throw failed_scene{status::not_representable, *error};
    return scene_value(std::move(acquired));
}

bool world_complete(const scene_source& source, const scene_scope& scope, const scene_demand_result& demand,
                    std::size_t patches) {
    const auto& surfaces = scope.surfaces;
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto whole = source.whole_counts();
    if (!whole || scope.channels != scene_channels::all || surfaces.min_y || surfaces.max_y || surfaces.space_ids ||
        !std::ranges::all_of(
            roles, [&](auto role) { return std::ranges::find(surfaces.roles, role) != surfaces.roles.end(); }) ||
        demand.owners.size() != whole->owners || demand.foliage_selection.size() != whole->chunks ||
        patches != whole->patches)
        return false;
    const auto bounds = checked_scene_world(*source.root());
    const auto covers = [&](const scene_box& candidate) {
        return candidate.min_x <= bounds.min_x && candidate.min_z <= bounds.min_z && candidate.max_x >= bounds.max_x &&
               candidate.max_z >= bounds.max_z;
    };
    if (!covers(scope.draw))
        return false;
    const fp::FpScope fp;
    membership_rect physical{};
    require(scope_rectangle(surfaces, physical));
    return covers({physical.minimum.x.to_double(fp), 0, physical.minimum.z.to_double(fp),
                   physical.maximum.x.to_double(fp), 0, physical.maximum.z.to_double(fp)});
}

class acquisition {
  public:
    acquisition(scene_manifest manifest, std::shared_ptr<const scene_source> source, const scene_scope& scope,
                const scene_acquisition_limits& limits, scene_acquisition_result& returned,
                scene_acquisition_admission* shared, scene_dependency_store* dependencies)
        : manifest_(manifest), generation_(std::move(source)), scope_(scope), limits_(limits), result_(returned),
          shared_(shared), dependencies_(dependencies) {
        if (shared_)
            workspace_.emplace(shared_->begin());
    }

    void run(std::optional<scene_acquisition_foliage> request) {
        if (!generation_ || limits_.patch_scopes < 0 || limits_.prepared_faces < 0 ||
            (limits_.paint_targets && *limits_.paint_targets < 0)) {
            throw failed_scene{status::invalid, refusal(reason::value_outside_range).operation("SceneAcquisition")};
        }
        auto& value = result_.witness;
        value.closure_hash = generation_->assets().graph().hash();
        value.generation = generation_->digest();
        const auto demand = discover_scene(manifest_, generation_, scope_, limits_.demand,
                                           request ? std::optional(request->demand) : std::nullopt,
                                           scene_merge_mode::defer, shared_, work_of(workspace_));
        value.scope_digest = demand.scope_digest;
        witness_.require(demand.required);
        witness_.unavailable(demand.unavailable);
        result_.work.index_nodes_visited = demand.nodes_visited;
        result_.work.memberships = demand.memberships;
        result_.work.metadata_rows = demand.metadata_rows;
        result_.work.payload_reads = demand.payload_reads;
        require_ready(demand.status, demand.detail);
        auto foliage =
            acquire_scene_foliage(demand, limits_.demand, request ? std::optional(request->chunks) : std::nullopt,
                                  shared_, work_of(workspace_));
        witness_.require(foliage.required);
        witness_.present(foliage.present);
        witness_.empty(foliage.empty);
        witness_.unavailable(foliage.unavailable);
        result_.work.payload_reads += foliage.payload_reads;
        require_ready(foliage.status, foliage.detail);
        if (!foliage.unavailable.empty())
            throw failed_scene{status::incomplete};

        const auto input_bytes =
            foliage.prepared_bytes + 4096U + 128U * (demand.owners.size() + demand.native_patches.size());
        demand_limit("MaxPreparedBytes", input_bytes, limits_.demand.prepared_bytes);
        std::optional<scene_acquisition_admission::workspace> input_work;
        if (shared_) {
            input_work.emplace(shared_->begin());
            input_work->reserve(4096U + 128U * (demand.owners.size() + demand.native_patches.size()));
        }
        auto merged = scene_value(merge_scene_owners(generation_, demand.owners));
        auto native = acquire_native(demand, request.has_value(), work_of(input_work));
        scene_surface_admission admission(result_.work.patch_scopes, limits_.patch_scopes, limits_.paint_targets,
                                          shared_);
        check_paint_targets(native, admission);
        auto paint = find_scene_paint(generation_, demand, scope_, native, admission, work_of(input_work));
        if (paint.opened_native)
            ++result_.work.native_queries;
        const auto has_paint = !paint.empty();
        const auto input_payload_bytes = native.retained_payload_bytes + paint.retained_payload_bytes;
        auto input = make_scene_effective_input(generation_, std::move(merged), std::move(native),
                                                demand.native_surfaces, !request, std::move(paint));
        const auto reusable = dependencies_ && !request && demand.foliage_selection.empty() && !has_paint;
        if (dependencies_ && !reusable)
            dependencies_->break_resolution_run();
        const auto same = reusable && dependencies_->same_resolution(demand.owners, demand.native_surfaces,
                                                                     scene_query_key(scope_.surfaces.limits));
        auto product = same && input_work ? dependencies_->borrow_resolution() : nullptr;
        const auto fresh = !product;
        auto payload_bytes = fresh ? input_payload_bytes : 0;
        std::optional<scene_dependency_store::payload_capture> payloads;
        if (fresh) {
            if (reusable) {
                payloads.emplace(*dependencies_);
                admission.observe_payloads(payloads->observer());
            }
            ++result_.work.resolutions;
            product = resolve_product(*generation_, input, scope_.surfaces.limits, input_bytes, limits_, result_.work,
                                      admission, work_of(input_work));
            admission.observe_payloads({});
        }
        const auto native_patch_count = input.native_patch_count;
        input = {};
        const auto product_inventory = input_work ? scene_product_inventory(*product) : 0;
        if (fresh && input_work) {
            auto retained = std::make_shared<const admitted_product>(
                admitted_product{input_work->publish(product_inventory), product});
            product = std::shared_ptr<const effective_product>(std::move(retained), product.get());
            if (reusable && payloads)
                dependencies_->remember_resolution(product, *payloads);
        }
        input_work.reset();
        auto main = acquire_view(product, scope_.surfaces, admission, work_of(workspace_), !demand.searches_ground);
        observe_view(witness_, *main);
        std::vector<std::shared_ptr<const scene_acquisition_admission::retention>> view_patches;
        const auto source = product->context().source();
        if (shared_) {
            const auto extra = [&](const space_patch_read& read) {
                return read.status == surface_patch_status::present && !owns_patch(source, read);
            };
            const auto reads = main->view().reads;
            const auto count = static_cast<std::size_t>(std::ranges::count_if(reads, extra));
            work_of(workspace_)->reserve(16 * count);
            view_patches.reserve(count);
            for (const auto& read : reads)
                if (extra(read)) {
                    auto hold = shared_->retain_patch(*generation_->root(), *read.payload);
                    payload_bytes += hold.charged_bytes;
                    view_patches.push_back(std::move(hold.ownership));
                }
        }
        if (request)
            for (auto seat : request->demand.seats) {
                seat.limits = scope_.surfaces.limits;
                if (shared_) {
                    auto seat_work = shared_->begin();
                    observe_view(witness_, *acquire_view(product, seat, admission, &seat_work, false));
                } else {
                    observe_view(witness_, *acquire_view(product, seat, admission, nullptr, false));
                }
            }
        witness_.finish(value.scope_digest);
        demand_limit("MaxSelectedResources", witness_.required_count(), limits_.demand.selected_resources);
        const auto whole = world_complete(*generation_, scope_, demand, native_patch_count);
        manifest_.after_reads(*generation_);

        std::shared_ptr<const scene_foliage_result> retained_foliage;
        if (generation_->foliage_source())
            retained_foliage = std::make_shared<const scene_foliage_result>(std::move(foliage));
        if (auto* workspace = work_of(workspace_))
            workspace->reserve(scene_publication_index(product->context().source(), main->view()) +
                               witness_.publication_inventory());
        auto published = std::make_shared<const scoped_scene>(generation_, std::move(product), std::move(main),
                                                              std::move(retained_foliage), limits_);
        witness_.publish(value, true, whole);
        if (auto* workspace = work_of(workspace_)) {
            const auto modeled =
                scene_publication_inventory(*published, value) - product_inventory + 16 * view_patches.size();
            auto retained = std::make_shared<const admitted_scene>(
                admitted_scene{workspace->publish(modeled), std::move(view_patches), published});
            published = std::shared_ptr<const scoped_scene>(std::move(retained), published.get());
            result_.work.retained_bytes = modeled + payload_bytes + (fresh ? product_inventory : 0);
        } else {
            result_.work.retained_bytes = scene_publication_inventory(*published, value);
        }
        result_.scene = std::move(published);
        result_.status = whole ? status::whole_world_complete : status::complete_for_scope;
    }

    void refuse(failed_scene failed) {
        // A session of the ground gives only the reason, and a missing file and a damaged one have the same.
        if (const auto* ended = generation_ ? generation_->ended() : nullptr)
            failed = {scoped_status(ended->status), ended->detail,
                      ended->status == scene_status::capacity_exceeded ? ended->detail : std::nullopt};
        witness_.publish(result_.witness, false, false);
        result_.witness.known_empty.clear();
        result_.status = failed.state;
        result_.detail = std::move(failed.detail);
        result_.capacity = std::move(failed.capacity);
    }

  private:
    static void require_ready(scene_status state, const std::optional<refusal>& detail) {
        if (state == scene_status::ready)
            return;
        throw failed_scene{scoped_status(state), detail,
                           state == scene_status::capacity_exceeded ? detail : std::nullopt};
    }

    static scene_acquisition_admission::workspace*
    work_of(std::optional<scene_acquisition_admission::workspace>& work) noexcept {
        return work ? &*work : nullptr;
    }

    scene_native_input acquire_native(const scene_demand_result& demand, bool placed,
                                      scene_acquisition_admission::workspace* workspace) {
        scene_native_work counters;
        auto native = acquire_scene_native(generation_->ground(), *generation_->root(), demand.native_patches,
                                           {scope_.surfaces.limits, limits_.patch_scopes}, counters, shared_, workspace,
                                           dependencies_,
                                           {demand.windows, placed, generation_.get(), demand.native_surfaces,
                                            demand.footprints, demand.searches_ground});
        result_.work.patch_scopes = counters.patch_scopes;
        result_.work.native_queries = counters.queries_opened;
        if (const auto* error = std::get_if<scene_native_failure>(&native))
            throw failed_scene{scoped_status(error->status), error->capacity, error->capacity};
        if (const auto* error = std::get_if<refusal>(&native))
            reject(*error);
        if (auto* result = std::get_if<scene_native_input>(&native))
            return std::move(*result);
        reject(refusal(reason::prefab_state_unreadable));
    }

    void check_paint_targets(const scene_native_input& native, scene_surface_admission& admission) const {
        if (!limits_.paint_targets && shared_ == nullptr)
            return;
        for (const auto* surface : native.surfaces)
            if (surface->ground.role == static_cast<std::uint8_t>(surface_role::paint_override)) {
                const auto id = surface->row->paint_target_surface_id
                                    ? std::string_view(*surface->row->paint_target_surface_id)
                                    : surface->ground.id;
                admission.before_paint_target(id);
            }
    }

    scene_manifest manifest_;
    std::shared_ptr<const scene_source> generation_;
    const scene_scope& scope_;
    const scene_acquisition_limits& limits_;
    scene_acquisition_result& result_;
    scene_witness_inventory witness_;
    scene_acquisition_admission* shared_;
    scene_dependency_store* dependencies_;
    std::optional<scene_acquisition_admission::workspace> workspace_;
};

} // namespace

scoped_scene_status scoped_status(scene_status source) noexcept {
    switch (source) {
    case scene_status::ready:
        return status::complete_for_scope;
    case scene_status::invalid:
        return status::invalid;
    case scene_status::incomplete:
        return status::incomplete;
    case scene_status::missing:
        return status::missing;
    case scene_status::corrupt:
        return status::corrupt;
    case scene_status::stale:
        return status::stale;
    case scene_status::not_representable:
        return status::not_representable;
    case scene_status::capacity_exceeded:
        return status::capacity_exceeded;
    case scene_status::out_of_memory:
        return status::out_of_memory;
    }
    return status::invalid;
}

static scene_acquisition_result acquire(scene_manifest manifest, std::shared_ptr<const scene_source> source,
                                        const scene_scope& scope, const scene_acquisition_limits& limits,
                                        std::optional<scene_acquisition_foliage> foliage,
                                        scene_acquisition_admission* shared,
                                        scene_dependency_store* dependencies) noexcept {
    try {
        scene_acquisition_result result;
        acquisition run(manifest, std::move(source), scope, limits, result, shared, dependencies);
        try {
            run.run(foliage);
        } catch (failed_scene& failure) {
            run.refuse(std::move(failure));
        } catch (const scene_refused& failure) {
            const auto capacity = failure.status == scene_status::capacity_exceeded ? failure.detail : std::nullopt;
            run.refuse({scoped_status(failure.status), failure.detail, capacity});
        } catch (const refusal_error& failure) {
            run.refuse(classify_refusal(failure.detail));
        } catch (const limit_reached& failure) {
            run.refuse(classify_refusal(failure.detail));
        } catch (const std::bad_variant_access&) {
            run.refuse({status::corrupt, refusal(reason::prefab_state_unreadable)});
        } catch (const not_exact&) {
            run.refuse({status::not_representable});
        } catch (const std::filesystem::filesystem_error&) {
            run.refuse({status::corrupt});
        }
        if (shared) {
            const auto total = shared->counts();
            result.work.patch_scopes = total.patch_scopes;
            result.work.prepared_faces = total.prepared_faces;
            result.work.foliage = total.foliage;
        }
        return result;
    } catch (const std::bad_alloc&) {
        scene_acquisition_result failed;
        failed.status = status::out_of_memory;
        failed.detail = refusal(reason::out_of_memory);
        return failed;
    } catch (const std::length_error&) {
        scene_acquisition_result failed;
        failed.status = status::out_of_memory;
        failed.detail = refusal(reason::out_of_memory);
        return failed;
    }
}

static scene_acquisition_result dependencies_of(scene_manifest manifest, const scoped_scene& scene,
                                                const scene_scope& scope, scene_acquisition_admission* shared,
                                                scene_dependency_store* dependencies) noexcept {
    const auto limits = [](const space_query_limits& query) {
        const auto refine = query.refinement.value_or(space_refinement_limits{});
        return std::array{query.candidate_patches,
                          query.inspected_faces,
                          query.support_intersections,
                          query.page_reads,
                          query.record_reads,
                          query.record_depth,
                          refine.source_faces_per_bound,
                          refine.pair_checks,
                          refine.faces,
                          refine.vertices,
                          refine.context_patches,
                          refine.context_faces};
    };
    if (std::ranges::equal(limits(scope.surfaces.limits), limits(scene.acquisition().view().scope.limits),
                           std::less_equal{}))
        return acquire(manifest, scene.generation_owner(), scope, scene.limits(), {}, shared, dependencies);

    scene_acquisition_result result;
    try {
        const auto& source = scene.generation();
        result.witness.closure_hash = source.assets().graph().hash();
        result.witness.generation = source.digest();
        result.witness.scope_digest = scene_value(hash_scene_scope(scope));
        result.detail = refusal(reason::value_outside_range).operation("AcquireDependencies");
    } catch (const refusal_error& failed) {
        result.detail = failed.detail;
        result.status = scoped_status(scene_classify(failed.detail));
    } catch (const std::bad_alloc&) {
        result.status = status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        result.status = status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    }
    return result;
}

scene_acquisition_result acquire_scene(scene_manifest manifest, std::shared_ptr<const scene_source> source,
                                       const scene_scope& scope, const scene_acquisition_limits& limits,
                                       std::optional<scene_acquisition_foliage> foliage,
                                       scene_acquisition_admission* shared) noexcept {
    return acquire(manifest, std::move(source), scope, limits, foliage, shared, nullptr);
}

scene_acquisition_result acquire_scene_dependencies(scene_manifest manifest, const scoped_scene& scene,
                                                    const scene_scope& scope,
                                                    scene_acquisition_admission* shared) noexcept {
    return dependencies_of(manifest, scene, scope, shared, nullptr);
}

scene_acquisition_result acquire_scene_dependencies(scene_manifest manifest, const scoped_scene& scene,
                                                    const scene_scope& scope,
                                                    scene_dependency_store& dependencies) noexcept {
    auto* store = &dependencies.generation() == &scene.generation() ? &dependencies : nullptr;
    return dependencies_of(manifest, scene, scope, &dependencies.admission(), store);
}

} // namespace khaoz::worlddata::map
