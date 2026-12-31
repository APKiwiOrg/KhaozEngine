#include "window_plants.hpp"

#include "membership_byte_sizes.hpp"
#include "plant_raster.hpp"
#include "scene_foliage_kernel.hpp"
#include "scene_preparation_inventory.hpp"
#include "window_bytes.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint64_t plant_row_bytes = 96;

window_status window_status_of(plant_status status) noexcept {
    switch (status) {
    case plant_status::complete:
        return window_status::complete;
    case plant_status::missing_support:
        return window_status::missing_support;
    case plant_status::unavailable:
        return window_status::incomplete;
    case plant_status::partial_residency:
        return window_status::partial_residency;
    case plant_status::ambiguous:
        return window_status::ambiguous;
    case plant_status::capacity_exceeded:
        return window_status::capacity_exceeded;
    case plant_status::not_representable:
        return window_status::not_representable;
    case plant_status::invalid:
        return window_status::invalid;
    }
    return window_status::invalid;
}

scene_foliage_window plan(window_inputs& window, std::int32_t owner_candidates,
                          scene_acquisition_admission::workspace& charge, scene_foliage_discovery_work& work) {
    auto planned = plan_scene_foliage(window.manifest(), window.generation(), window.scope(),
                                      window.ledger().limits().demand, owner_candidates, &charge);
    if (const auto* failed = std::get_if<scene_foliage_window_failure>(&planned)) {
        work.chunks = failed->chunk_descriptors;
        throw window_refused(window_status_of(failed->status), failed->detail);
    }
    auto& result = *std::get_if<scene_foliage_window>(&planned);
    work.chunks = result.chunk_descriptors;
    return std::move(result);
}

/// The managed window skips a chunk that is proven off its raster before it looks at any limit.
void leave_out_off_raster(window_plant_capture& capture) {
    const fp::FpScope scope;
    std::erase_if(capture.chunks, [&](const window_plant_key& key) {
        const auto* layer = capture.kernel->captured_layer(capture.layers[key.layer]);
        if (layer == nullptr)
            return false;
        plant_chunk_view chunk({0, 0});
        chunk.layer = layer->description;
        chunk.chunk = key.chunk;
        const auto rectangle = plant_chunk_rectangle(scope, chunk);
        return rectangle && plant_known_off_raster(scope, *layer->description, *rectangle);
    });
}

} // namespace

window_plant_capture capture_window_plants(window_inputs& window, std::int32_t owner_candidates,
                                           scene_foliage_discovery_work& work) {
    auto& ledger = window.ledger();
    const auto before = window.held();
    window_plant_capture result{ledger.begin(), {}, {}, {}, {}, {}};
    const auto planned = plan(window, owner_candidates, result.charge, work);
    // The acquisition charges what the plan prepared.
    result.charge.release(result.charge.bytes());

    auto acquired = acquire_scene(window.manifest(), window.generation(), planned.dependency_scope, ledger.limits(),
                                  scene_acquisition_foliage{planned.demand(), planned.chunks}, &ledger);
    const auto planned_chunks = work.chunks;
    work = acquired.work.foliage;
    work.chunks = std::max(work.chunks, planned_chunks);
    if (!acquired.scene)
        throw window_refused(window_status_of(acquired.status), std::move(acquired.detail),
                             std::move(acquired.capacity));
    result.witness = std::move(acquired.witness);
    result.witness.scope_digest = planned.scope_digest;
    result.witness.whole_world_complete = false;

    const auto& scene = *acquired.scene;
    const foliage_window_witness counts{result.witness.required.size(), result.witness.present.size(),
                                        result.witness.known_empty.size(), result.witness.unavailable.size(),
                                        scene_product_inventory(scene.product())};
    const auto allowance = static_cast<std::uint64_t>(ledger.limits().demand.prepared_bytes) - before;
    auto built = build_scene_foliage_kernel(planned, scene.product_owner(), scene.foliage_owner(), counts,
                                            static_cast<std::size_t>(allowance));
    if (const auto* failed = std::get_if<scene_foliage_window_failure>(&built))
        throw window_refused(window_status_of(failed->status), failed->detail);
    result.kernel = std::move(*std::get_if<std::shared_ptr<const scene_foliage_kernel>>(&built));
    result.snapshot = result.kernel->snapshot_id();

    result.chunks.reserve(planned.chunks.size());
    for (const auto& chunk : planned.chunks) {
        // The planner gives the chunks layer by layer.
        if (result.layers.empty() || result.layers.back() != chunk.layer_id)
            result.layers.emplace_back(chunk.layer_id);
        result.chunks.push_back({static_cast<std::uint32_t>(result.layers.size() - 1), chunk.key});
    }

    // The scene goes here, and the charge covers what the kernel still holds of it.
    acquired.scene.reset();
    const auto modeled = static_cast<std::uint64_t>(result.kernel->inventory_bytes());
    const auto own = window.held() - before;
    if (modeled > own)
        result.charge.reserve(modeled - own);
    return result;
}

bool window_plants::joins(window_step step) const noexcept {
    return step == window_step::plant_inputs || step == window_step::plant_rows;
}

bool window_plants::advance(window_step step, window_inputs& window) {
    if (step == window_step::plant_inputs) {
        capture_ =
            std::make_unique<window_plant_capture>(capture_window_plants(window, limits_.owner_candidates, work_));
        leave_out_off_raster(*capture_);
        rows_ = std::make_unique<window_plant_rows>(window_plant_rows{window.ledger().begin()});
        made_.reserve(capture_->chunks.size());
        return true;
    }
    if (made_.size() < capture_->chunks.size())
        make_chunk(window);
    if (made_.size() < capture_->chunks.size())
        return false;
    finish_rows();
    return true;
}

void window_plants::discard() noexcept {
    rows_.reset();
    made_ = decltype(made_)();
    capture_.reset();
}

scene_plant_limits window_plants::chunk_limits(window_inputs& window) const {
    constexpr std::int64_t face_bytes = 2560;
    const auto& ceilings = window.ledger().limits();
    const auto counts = window.admitted();
    const auto available = ceilings.demand.prepared_bytes - static_cast<std::int64_t>(window.held());
    auto limits = limits_.declared.value_or(scene_plant_limits{});
    auto& chunk = limits.chunk;
    if (!limits_.declared)
        chunk.prepare_scopes = chunk.faces = std::numeric_limits<std::int32_t>::max();
    chunk.prepare_scopes = std::min(chunk.prepare_scopes, ceilings.patch_scopes - counts.patch_scopes);
    chunk.faces = static_cast<std::int32_t>(
        std::min({std::int64_t{chunk.faces}, ceilings.prepared_faces - static_cast<std::int64_t>(counts.prepared_faces),
                  available / face_bytes}));
    chunk.query_samples -= samples_;
    limits.bytes = std::min(limits.bytes - static_cast<std::int64_t>(chunk_bytes_), available);
    limits.admission = &window.ledger();
    return limits;
}

void window_plants::make_chunk(window_inputs& window) {
    const auto key = capture_->chunks[made_.size()];
    auto batch =
        generate_scene_plant_chunk(*capture_->kernel, capture_->layers[key.layer], key.chunk, chunk_limits(window));
    if (batch.status != plant_status::complete)
        throw window_refused(batch.refusal == refusal_reason::out_of_memory ? window_status::out_of_memory
                                                                            : window_status_of(batch.status),
                             batch.refusal ? std::optional(refusal(*batch.refusal)) : std::nullopt,
                             std::move(batch.capacity));
    auto charge = window.ledger().begin();
    charge.reserve(sizeof(window_plant_chunk) + membership_byte_sizes::shared_control + text_bytes(batch.digest) +
                   plant_row_bytes * batch.columns.xs.size() + text_list_bytes(batch.columns.models) +
                   text_list_bytes(batch.columns.supports));
    samples_ += static_cast<std::int64_t>(batch.columns.xs.size());
    chunk_bytes_ += charge.bytes();
    made_.push_back(std::make_shared<window_plant_chunk>(
        window_plant_chunk{std::move(charge), key, std::move(batch.columns), batch.work, std::move(batch.digest)}));
}

void window_plants::number_models() {
    std::vector<std::string_view> names;
    for (const auto& chunk : made_)
        names.insert(names.end(), chunk->columns.models.begin(), chunk->columns.models.end());
    std::ranges::sort(names, ordinal_less{});
    const auto repeated = std::ranges::unique(names);
    names.erase(repeated.begin(), repeated.end());
    rows_->models.assign(names.begin(), names.end());
    for (auto& chunk : made_) {
        const auto& columns = chunk->columns;
        chunk->charge.reserve(columns.models.size() * sizeof(std::uint32_t));
        chunk->models.reserve(columns.models.size());
        for (const auto& name : columns.models)
            chunk->models.push_back(
                static_cast<std::uint32_t>(std::ranges::lower_bound(names, name, ordinal_less{}) - names.begin()));
    }
}

void window_plants::finish_rows() {
    rows_->witness = std::move(capture_->witness);
    rows_->snapshot = std::move(capture_->snapshot);
    rows_->layers = std::move(capture_->layers);
    capture_.reset();
    // What follows stays inside the charge that just went.
    number_models();
    rows_->chunks.reserve(made_.size());
    for (auto& chunk : made_) {
        const auto& columns = chunk->columns;
        const auto anchor = plant_rows_anchor(columns.transforms);
        if (!anchor)
            throw window_refused(window_status::not_representable, refusal(refusal_reason::geometry_not_representable));
        chunk->view = {columns.transforms,
                       columns.ranks,
                       columns.model_indices,
                       chunk->models,
                       {anchor->x, anchor->y, anchor->z},
                       worlddata::plant_space::world};
        rows_->chunks.push_back(std::move(chunk));
    }
    made_ = decltype(made_)();
    rows_->charge.reserve(sizeof(window_plant_rows) + witness_bytes(rows_->witness) + text_bytes(rows_->snapshot) +
                          text_list_bytes(rows_->layers) + text_list_bytes(rows_->models) + list_bytes(rows_->chunks));
}

} // namespace khaoz::worlddata::map
