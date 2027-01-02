#include "water_scoped.hpp"

#include "membership_byte_sizes.hpp"

#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "water_cell_publish.hpp"
#include "water_cell_schedule.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <iterator>
#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using status = scoped_scene_status;
constexpr std::uint64_t result_overhead = 384;
constexpr std::uint64_t cell_row_bytes = water_cell_storage::cell_bytes;
constexpr std::uint64_t address_row_bytes = 24;
constexpr std::uint64_t rank_bytes = membership_byte_sizes::rank;
static_assert(!membership_byte_sizes::release_container_layout || sizeof(water_cell_storage) <= result_overhead);
static_assert(sizeof(water_cell_address) <= address_row_bytes);

status body_status(water_body_status state) noexcept {
    switch (state) {
    case water_body_status::complete:
        return status::complete_for_scope;
    case water_body_status::incomplete:
        return status::incomplete;
    case water_body_status::capacity_exceeded:
        return status::capacity_exceeded;
    case water_body_status::not_representable:
        return status::not_representable;
    case water_body_status::invalid:
        return status::invalid;
    }
    return status::invalid;
}

status project_scope_refusal(const refusal& detail) noexcept {
    switch (detail.reason) {
    case reason::out_of_memory:
        return status::out_of_memory;
    case reason::work_capacity_exceeded:
        return status::capacity_exceeded;
    case reason::geometry_not_representable:
        return status::not_representable;
    default:
        return status::invalid;
    }
}

class scoped_compiler {
  public:
    scoped_compiler(const open_map& map, const scoped_scene& scene, std::shared_ptr<const scene_witness> witness,
                    const water_scoped_request& request, scene_acquisition_admission& admission, const fp::FpScope& fp)
        : map_(map), scene_(scene), parent_witness_(std::move(witness)), request_(request), admission_(admission),
          preparation_(admission.begin()), witness_work_(admission.begin()),
          dependencies_(scene.generation(), admission), fp_(fp),
          pairs_(request.limits.pair_checks, water_budget_mode::compile),
          grid_{request.cell_size, scene.generation().lease().picture().root->tile_size()},
          policy_(water_cell_geometry_policy(grid_)) {}

    water_scoped_result run() {
        result_.status = status::complete_for_scope;
        try {
            preparation_.reserve(result_overhead);
            if (parent_witness_->complete_for_scope)
                process();
            else
                result_.status = status::incomplete;
            return finish();
        } catch (const water_work_refusal& failure) {
            refuse(status::capacity_exceeded, failure.finding);
            if (failure.capacity_requested)
                result_.capacity = failure.finding;
        } catch (const scene_refused& failure) {
            refuse(status::invalid, failure.detail);
        } catch (const refusal_error& failure) {
            refuse(project_scope_refusal(failure.detail), failure.detail);
            if (result_.status == status::capacity_exceeded)
                result_.capacity = failure.detail;
        } catch (const water_cell_capacity& capacity) {
            result_.detail = capacity.what();
            result_.finding = capacity.finding;
            result_.status = status::capacity_exceeded;
        } catch (const paint::precision_error&) {
            refuse(status::not_representable, refusal(reason::geometry_not_representable));
        } catch (const std::bad_alloc&) {
            refuse(status::out_of_memory, refusal(reason::out_of_memory));
        }
        return finish();
    }

  private:
    void refuse(status value, const std::optional<refusal>& detail) {
        result_.status = value;
        result_.finding = detail;
    }

    void process() {
        const auto& source = scene_.product();
        const auto& water = source.annotations().water;
        if (!water ||
            (static_cast<unsigned>(request_.scope.channels) & static_cast<unsigned>(scene_channels::water)) == 0)
            return;
        result_.storage = std::make_unique<water_cell_storage>();
        auto ranks = preparation_.subscope();
        std::map<std::string_view, const water_body*, ordinal_less> local;
        std::map<std::string_view, const effective_transform*, ordinal_less> poses;
        std::map<std::string_view, const water_body*, ordinal_less> ordered;
        const auto index = [&](auto& rows, std::string_view id, const auto* value) {
            const auto position = rows.lower_bound(id);
            if (position == rows.end() || position->first != id) {
                ranks.reserve(64);
                rows.emplace_hint(position, id, value);
            }
        };
        for (const auto* body : source.context().water_sources())
            index(local, body->id, body);
        for (const auto& row : source.transforms())
            if (row.kind == "WaterBody")
                index(poses, row.owner_id, &row.pose);
        for (const auto& body : water->bodies)
            index(ordered, body.id, &body);
        for (const auto& [id, published] : ordered) {
            const auto authored = local.find(id);
            const auto frame = poses.find(id);
            std::optional<resource_pose> pose;
            if (frame != poses.end())
                pose.emplace(*frame->second);
            const water_body_input input{authored == local.end() ? *published : *authored->second, water->media,
                                         pose ? &*pose : nullptr};
            if (!body(input))
                return;
        }
    }

    bool body(const water_body_input& input) {
        auto work = preparation_.subscope();
        water_cell_schedule schedule(fp_, input, pairs_, request_.limits, &work);
        select_water_cell_schedule(schedule, request_.scope, grid_, pairs_, result_.candidates, &work);
        work.reserve(address_row_bytes * schedule.cells.size());
        const std::vector addresses(schedule.cells.begin(), schedule.cells.end());
        const auto dispatch = [&](water_cell_address address, water_cell_leaf leaf) {
            return observe(schedule, address, std::move(leaf));
        };
        const std::span remaining(addresses);
        for (std::size_t start = 0; start < remaining.size();) {
            const auto size = std::min(request_.slice_size, remaining.size() - start);
            if (!run_water_cell_leaves(fp_, map_, scene_, schedule, grid_, remaining.subspan(start, size),
                                       request_.limits, pairs_, admission_, dispatch, &dependencies_,
                                       request_.dependency_provider))
                return false;
            start += size;
        }
        return true;
    }

    bool observe(const water_cell_schedule& schedule, water_cell_address address, water_cell_leaf leaf) {
        auto& dependency = leaf.dependency;
        witnesses_.record(std::move(dependency.witness), witness_work_);
        if (!dependency.scene || !leaf.compiled) {
            const auto state = dependency.status == status::missing ? status::incomplete : dependency.status;
            refuse(state, dependency.detail);
            result_.capacity = dependency.capacity;
            return false;
        }
        if (const auto* error = std::get_if<refusal>(&*leaf.compiled)) {
            refuse(project_scope_refusal(*error), *error);
            if (result_.status == status::capacity_exceeded)
                result_.capacity = *error;
            return false;
        }
        const auto& compiled = std::get<water_body_geometry>(*leaf.compiled);
        if (compiled.status != water_body_status::complete) {
            result_.detail = compiled.detail;
            const auto finding = compiled.finding ? std::optional(compiled.finding->detail) : std::nullopt;
            refuse(body_status(compiled.status), finding);
            if (compiled.requested_capacity)
                result_.capacity = finding;
            return false;
        }
        if (!leaf.workspace || !leaf.limbs) {
            refuse(status::invalid, refusal(reason::reference_missing).field_path("waterCellPreparation"));
            return false;
        }
        auto& cell_work = *leaf.workspace;
        result_.peak_leaf_limb_bytes = std::max(result_.peak_leaf_limb_bytes, leaf.limbs->peak());
        water_exact_storage geometry(*std::pmr::new_delete_resource());
        const auto extent = water_cell_extent(geometry, grid_, address);
        const auto view = scene_discovery_bounds(request_.scope);
        const water_geometry::bounds draw{{geometry.from_double(view.min_x), geometry.from_double(view.min_z)},
                                          {geometry.from_double(view.max_x), geometry.from_double(view.max_z)}};
        const bool drawn = std::ranges::binary_search(schedule.draw_cells, address);
        auto receive = [&](water_resource_cell&& cell) {
            auto id = water_resource_identity(fp_, cell.key);
            admission_.before_resource("WaterCell", id);
            witnesses_.cell(std::move(id), witness_work_);
            cell.digest = water_resource_digest(fp_, cell);
            if (drawn && water_cell_draws(cell, draw, pairs_, cell_work)) {
                reserve_row(result_.visible, visible_slots_, rank_bytes);
                result_.visible.push_back(result_.acquired.size());
            }
            reserve_row(result_.acquired, cell_slots_, cell_row_bytes);
            cell_work.transfer_to(preparation_, water_cell_inventory(cell) - water_cell_storage::cell_bytes);
            result_.acquired.push_back(std::move(cell));
        };
        using receiver = decltype(receive);
        const water_cell_sink sink{&receive, [](void* owner, water_resource_cell&& cell) {
                                       (*static_cast<receiver*>(owner))(std::move(cell));
                                   }};
        publish_water_cell(fp_, compiled, {address, extent, policy_, *result_.storage, preparation_}, pairs_, vertices_,
                           cell_work, sink);
        return true;
    }

    template <typename Row> void reserve_row(std::vector<Row>& rows, std::size_t& slots, std::uint64_t width) {
        if (rows.size() < slots)
            return;
        const auto next = slots + std::max<std::size_t>(1, slots / 2);
        preparation_.reserve(width * next);
        rows.reserve(next);
        preparation_.release(width * slots);
        slots = next;
    }

    template <typename Row> void compact_rows(std::vector<Row>& rows, std::size_t slots, std::uint64_t width) {
        if (rows.size() == slots)
            return;
        preparation_.reserve(width * rows.size());
        std::vector<Row> compact;
        compact.reserve(rows.size());
        std::ranges::move(rows, std::back_inserter(compact));
        rows = std::move(compact);
        preparation_.release(width * slots);
    }

    water_scoped_result finish() {
        const bool complete = result_.status == status::complete_for_scope;
        result_.pair_checks = pairs_.charged();
        auto finish_work = admission_.begin();
        result_.witness = witnesses_.finish(fp_, parent_witness_, policy_, complete, complete ? &finish_work : nullptr);
        if (complete) {
            compact_rows(result_.acquired, cell_slots_, cell_row_bytes);
            compact_rows(result_.visible, visible_slots_, rank_bytes);
            if (result_.storage)
                result_.storage->seal(result_.acquired, preparation_);
            finish_work.transfer_to(preparation_, result_.witness.inventory());
            result_.preparation = preparation_.publish(preparation_.bytes());
        } else {
            std::vector<water_resource_cell>().swap(result_.acquired);
            std::vector<std::size_t>().swap(result_.visible);
            result_.storage.reset();
        }
        return std::move(result_);
    }

    const open_map& map_;
    const scoped_scene& scene_;
    std::shared_ptr<const scene_witness> parent_witness_;
    const water_scoped_request& request_;
    scene_acquisition_admission& admission_;
    scene_acquisition_admission::workspace preparation_;
    scene_acquisition_admission::workspace witness_work_;
    scene_dependency_store dependencies_;
    const fp::FpScope& fp_;
    water_pair_budget pairs_;
    water_cell_grid grid_;
    std::string policy_;
    water_scope_witness_inventory witnesses_;
    std::uint32_t vertices_ = 0;
    std::size_t visible_slots_ = 0;
    std::size_t cell_slots_ = 0;
    water_scoped_result result_;
};

} // namespace

std::uint64_t water_scoped_inventory(const water_scoped_result& result) noexcept {
    auto bytes = result_overhead + result.witness.inventory() + result.witness.excluded_inventory() +
                 rank_bytes * result.visible.size() + cell_row_bytes * result.acquired.size();
    if (result.storage)
        bytes += result.storage->inventory();
    for (const auto& cell : result.acquired)
        bytes += water_cell_inventory(cell) - water_cell_storage::cell_bytes;
    return bytes;
}

water_scoped_result compile_water_scoped(const open_map& map, const scoped_scene& scene,
                                         std::shared_ptr<const scene_witness> parent,
                                         const water_scoped_request& request) try {
    const fp::FpScope fp;
    const auto invalid = invalid_water_work_limit(request.limits);
    if (!invalid.empty() || !std::isfinite(request.cell_size) || request.cell_size <= 0 || request.cell_size > 2 ||
        request.slice_size == 0) {
        water_scoped_result result;
        result.finding = refusal(reason::value_outside_range)
                             .field_path(!invalid.empty()          ? invalid
                                         : request.slice_size == 0 ? "sliceSize"
                                                                   : "cellMetres");
        return result;
    }
    if (!parent) {
        water_scoped_result result;
        result.finding = refusal(reason::reference_missing).field_path("parentWitness");
        return result;
    }
    if (request.admission)
        return scoped_compiler(map, scene, std::move(parent), request, *request.admission, fp).run();
    scene_acquisition_admission admission(scene.limits());
    return scoped_compiler(map, scene, std::move(parent), request, admission, fp).run();
} catch (const std::bad_alloc&) {
    water_scoped_result result;
    result.status = scoped_scene_status::out_of_memory;
    result.finding = refusal(refusal_reason::out_of_memory);
    return result;
}

} // namespace khaoz::worlddata::map
