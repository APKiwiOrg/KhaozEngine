#include "scene_plant_window.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_kernel.hpp"
#include "scene_preparation_inventory.hpp"

#include <algorithm>
#include <filesystem>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

// The charges of what a window keeps, each below the managed one for the same thing.
constexpr std::uint64_t chunk_row_bytes = 24, name_row_bytes = 32, key_row_bytes = 64, digest_bytes = 64,
                        plant_row_bytes = 96;

static_assert(sizeof(scene_plant_window_chunk) + sizeof(std::unique_ptr<const scene_plant_rows>) <= chunk_row_bytes);
static_assert(sizeof(scene_resource_identity) <= key_row_bytes);

plant_status plant_of(scene_status status) noexcept {
    switch (status) {
    case scene_status::capacity_exceeded:
    case scene_status::out_of_memory:
        return plant_status::capacity_exceeded;
    case scene_status::not_representable:
        return plant_status::not_representable;
    case scene_status::invalid:
        return plant_status::invalid;
    default:
        return plant_status::unavailable;
    }
}

plant_status plant_of(scoped_scene_status status) noexcept {
    switch (status) {
    case scoped_scene_status::capacity_exceeded:
    case scoped_scene_status::out_of_memory:
        return plant_status::capacity_exceeded;
    case scoped_scene_status::not_representable:
        return plant_status::not_representable;
    case scoped_scene_status::invalid:
        return plant_status::invalid;
    default:
        return plant_status::unavailable;
    }
}

scene_plant_window_failure failure_of(scene_status status, std::optional<refusal> detail,
                                      const scene_plant_window_work& work) noexcept {
    scene_plant_window_failure result{plant_of(status), std::move(detail), {}, work};
    if (result.status == plant_status::capacity_exceeded)
        result.capacity = result.detail;
    return result;
}

scene_plant_window_failure out_of_memory(const scene_plant_window_work& work) noexcept {
    return {plant_status::capacity_exceeded, refusal(reason::out_of_memory), {}, work};
}

bool valid(const scene_plant_window_limits& limits) noexcept {
    return limits.scene.patch_scopes >= 0 && limits.scene.prepared_faces >= 0 &&
           limits.scene.demand.selected_resources >= 0;
}

std::uint64_t held(const scene_acquisition_admission& admission) {
    const auto counts = admission.counts();
    return counts.retained_bytes + counts.transient_bytes;
}

} // namespace

scene_plant_window::scene_plant_window(const scene_acquisition_limits& limits)
    : admission_(std::make_unique<scene_acquisition_admission>(limits)), kept_(admission_->begin()),
      inputs_(admission_->begin()) {}

scene_plant_window_result scene_plant_window::capture(const open_map& map,
                                                      const std::shared_ptr<const scene_generation>& generation,
                                                      const scene_scope& scope,
                                                      const scene_plant_window_limits& limits) noexcept {
    try {
        if (!valid(limits))
            return scene_plant_window_failure{plant_status::invalid,
                                              refusal(reason::value_outside_range).operation("FoliageWindow")};
        auto planned = plan_scene_foliage(map, generation, scope, limits.scene.demand, limits.owner_candidates);
        if (auto* failed = std::get_if<scene_foliage_window_failure>(&planned))
            return failure_of(failed->status, std::move(failed->detail), {.chunks = failed->chunk_descriptors});
        const auto& window = *std::get_if<scene_foliage_window>(&planned);
        auto acquisition = limits.scene;
        acquisition.demand = window.limits;
        acquisition.paint_targets = window.limits.foliage.value_or(scene_foliage_limits{}).paint_targets;
        auto output = std::unique_ptr<scene_plant_window>(new scene_plant_window(acquisition));
        if (auto failed = output->acquire(map, generation, window))
            return std::move(*failed);
        return std::move(output);
    } catch (const std::bad_alloc&) {
        return out_of_memory({});
    } catch (const std::length_error&) {
        return out_of_memory({});
    }
}

std::optional<scene_plant_window_failure>
scene_plant_window::acquire(const open_map& map, const std::shared_ptr<const scene_generation>& generation,
                            const scene_foliage_window& planned) {
    work_.chunks = planned.chunk_descriptors;
    try {
        auto acquired = acquire_scene(map, generation, planned.dependency_scope, admission_->limits(),
                                      scene_acquisition_foliage{planned.demand(), planned.chunks}, admission_.get());
        work_.source_bytes = acquired.work.foliage.source_bytes;
        work_.chunks = std::max(work_.chunks, acquired.work.foliage.chunks);
        work_.placements = acquired.work.foliage.placements;
        work_.patches = acquired.work.foliage.patches;
        work_.paint_targets = acquired.work.paint_targets;
        if (!acquired.scene) {
            scene_plant_window_failure failed{plant_of(acquired.status), std::move(acquired.detail),
                                              std::move(acquired.capacity), work_};
            return failed;
        }
        witness_ = std::move(acquired.witness);
        witness_.scope_digest = planned.scope_digest;
        witness_.whole_world_complete = false;
        const auto& scene = *acquired.scene;
        const foliage_window_witness counts{witness_.required.size(), witness_.present.size(),
                                            witness_.known_empty.size(), witness_.unavailable.size(),
                                            scene_product_inventory(scene.product())};
        auto built = build_scene_foliage_kernel(planned, scene.product_owner(), scene.foliage_owner(), counts,
                                                static_cast<std::size_t>(admission_->limits().demand.prepared_bytes));
        if (auto* failed = std::get_if<scene_foliage_window_failure>(&built))
            return failure_of(failed->status, std::move(failed->detail), work_);
        kernel_ = std::move(*std::get_if<std::shared_ptr<const scene_foliage_kernel>>(&built));
        scene_scan manifest({.scanned_bytes = std::numeric_limits<std::int64_t>::max()});
        attest_scene_manifest(map, generation->lease(), manifest);
        snapshot_ = kernel_->snapshot_id();

        for (const auto& chunk : planned.chunks) {
            // The planner gives the chunks layer by layer.
            if (layers_.empty() || layers_.back() != chunk.layer_id)
                layers_.emplace_back(chunk.layer_id);
            chunks_.push_back({static_cast<std::uint32_t>(layers_.size() - 1), chunk.key});
        }
        rows_.reserve(chunks_.size());

        // The scene goes here, and the window's own charge covers what the kernel still holds of it.
        acquired.scene.reset();
        const auto modeled = static_cast<std::uint64_t>(kernel_->inventory_bytes());
        if (modeled > held(*admission_))
            inputs_.reserve(modeled - held(*admission_));
        if (chunks_.empty())
            release_inputs();
        return {};
    } catch (scene_refused& error) {
        return failure_of(error.status, std::move(error.detail), work_);
    } catch (refusal_error& error) {
        return failure_of(scene_classify(error.detail), std::move(error.detail), work_);
    } catch (limit_reached& error) {
        return failure_of(scene_status::capacity_exceeded, std::move(error.detail), work_);
    } catch (const std::filesystem::filesystem_error&) {
        return failure_of(scene_status::corrupt, {}, work_);
    }
}

void scene_plant_window::release_inputs() {
    kernel_.reset();
    inputs_.release(inputs_.bytes());
    // The chunk list and the witness stay, both inside the charge that just went.
    const auto keys =
        witness_.required.size() + witness_.present.size() + witness_.known_empty.size() + witness_.unavailable.size();
    std::uint64_t bytes = chunk_row_bytes * chunks_.size() + key_row_bytes * keys + digest_bytes;
    for (const auto& layer : layers_)
        bytes += name_row_bytes + layer.size();
    kept_.reserve(bytes);
}

const scene_plant_window_failure* scene_plant_window::refuse(scene_plant_window_failure failure) noexcept {
    failed_.emplace(std::move(failure));
    rows_.clear();
    kernel_.reset();
    inputs_.release(inputs_.bytes());
    kept_.release(kept_.bytes());
    return &*failed_;
}

const scene_plant_window_failure* scene_plant_window::generate_next(scene_plant_limits limits) noexcept {
    if (failed_)
        return &*failed_;
    if (made() == chunks_.size())
        return nullptr;
    try {
        const auto& chunk = chunks_[made()];
        const auto allowance = admission_->limits().demand.prepared_bytes;
        limits.bytes = std::min(limits.bytes, allowance - static_cast<std::int64_t>(held(*admission_)));
        limits.admission = admission_.get();
        auto batch = generate_scene_plant_chunk(*kernel_, layers_[chunk.layer], chunk.key, limits);
        if (batch.status != plant_status::complete) {
            scene_plant_window_failure failed{batch.status, {}, std::move(batch.capacity), work_};
            if (batch.refusal)
                failed.detail.emplace(*batch.refusal);
            return refuse(std::move(failed));
        }
        std::uint64_t bytes = sizeof(scene_plant_rows) + digest_bytes + plant_row_bytes * batch.columns.xs.size();
        for (const auto& name : batch.columns.models)
            bytes += name_row_bytes + name.size();
        for (const auto& name : batch.columns.supports)
            bytes += name_row_bytes + name.size();
        kept_.reserve(bytes);
        rows_.push_back(std::make_unique<const scene_plant_rows>(
            scene_plant_rows{std::move(batch.columns), batch.work, std::move(batch.digest)}));
        if (made() == chunks_.size())
            release_inputs();
        return nullptr;
    } catch (refusal_error& error) {
        return refuse(failure_of(scene_classify(error.detail), std::move(error.detail), work_));
    } catch (limit_reached& error) {
        return refuse(failure_of(scene_status::capacity_exceeded, std::move(error.detail), work_));
    } catch (const std::bad_alloc&) {
        return refuse(out_of_memory(work_));
    } catch (const std::length_error&) {
        return refuse(out_of_memory(work_));
    }
}

} // namespace khaoz::worlddata::map
