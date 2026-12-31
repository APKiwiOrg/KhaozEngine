#include "window_plants.hpp"

#include "membership_byte_sizes.hpp"
#include "scene_foliage_kernel.hpp"
#include "scene_generation.hpp"
#include "scene_preparation_inventory.hpp"
#include "window_bytes.hpp"
#include "window_placements.hpp"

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

std::uint64_t summary_bytes(const plant_chunk_summary& summary) {
    return sizeof(plant_chunk_summary) + list_bytes(summary.ranges) + text_bytes(summary.digest);
}

plant_model_rules model_rules(window_inputs& window, const window_plant_assembly& assembly) {
    return {window.generation()->assets().graph(), assembly.extents, window.scope().motion_padding};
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
        rows_ = std::make_unique<window_plant_rows>(window_plant_rows{window.ledger().begin()});
        made_.reserve(capture_->chunks.size());
        return true;
    }
    if (assembly_) {
        if (!assemble(window, *assembly_))
            return false;
    } else {
        if (made_.size() < capture_->chunks.size())
            make_chunk(window);
        if (made_.size() < capture_->chunks.size())
            return false;
    }
    finish_rows();
    return true;
}

bool window_plants::assemble(window_inputs& window, const window_plant_assembly& assembly) {
    if (made_.empty())
        require_models(window, assembly);
    if (made_.size() < capture_->chunks.size()) {
        make_chunk(window);
        return false;
    }
    if (summed_ < made_.size()) {
        summarize(window, assembly, *made_[summed_++]);
        return false;
    }
    place(window, assembly);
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

void window_plants::require_models(window_inputs& window, const window_plant_assembly& assembly) const {
    const auto rules = model_rules(window, assembly);
    for (const auto& name : capture_->layers) {
        const auto* layer = capture_->kernel->captured_layer(name);
        // A layer without a stored chunk grows nothing here, so its models may be unknown.
        if (layer == nullptr || layer->advertised.empty())
            continue;
        for (const auto& model : layer->description->models)
            static_cast<void>(require_plant_model(rules, model.asset_id));
    }
    const auto routes = assembly.placements.routes();
    if (routes.empty())
        return;
    const std::span placements(window.scene().scene->product().seating().placements);
    for (std::size_t at = 0; at < routes.size(); ++at)
        if (routes[at] == placement_route::animated)
            static_cast<void>(require_plant_model(rules, placements[at].asset.value_or("")));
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

void window_plants::summarize(window_inputs& window, const window_plant_assembly& assembly,
                              window_plant_chunk& chunk) const {
    // The managed batch never sees a chunk off the raster, so a placement may have its name.
    if (chunk.work.prepare_scopes == 0)
        return;
    const std::string_view layer = capture_->layers[chunk.key.layer];
    const auto& [x, z] = chunk.key.chunk;
    const auto text = plant_chunk_name(layer, chunk.key.chunk);
    const std::string_view name(text);
    const auto& placements = window.scene().scene->product().seating().placements;
    if (std::ranges::binary_search(placements, name, ordinal_less{}, &effective_resolved_placement::id))
        throw window_refused(window_status::invalid, refusal(refusal_reason::identity_duplicate)
                                                         .owner_id(name)
                                                         .layer_id(layer)
                                                         .foliage_chunk_x(x)
                                                         .foliage_chunk_z(z));
    auto made = summarize_plant_chunk(chunk.columns, layer, chunk.key.chunk, assembly.extents, assembly.math);
    // Only missing memory ends a summary this way.
    if (made.status == plant_status::capacity_exceeded)
        throw window_refused(window_status::out_of_memory, refusal(refusal_reason::out_of_memory));
    if (made.status != plant_status::complete)
        throw window_refused(
            window_status_of(made.status),
            refusal(refusal_reason::acquisition_incomplete).layer_id(layer).foliage_chunk_x(x).foliage_chunk_z(z));
    if (!made.summary)
        return;
    chunk.charge.reserve(summary_bytes(*made.summary));
    chunk.summary = std::make_unique<const plant_chunk_summary>(std::move(*made.summary));
}

void window_plants::place(window_inputs& window, const window_plant_assembly& assembly) {
    const auto rules = model_rules(window, assembly);
    const auto routes = assembly.placements.routes();
    const auto count = made_.size() + static_cast<std::size_t>(std::ranges::count(routes, placement_route::animated));
    auto list = window.ledger().begin();
    list.reserve(count * sizeof(made_[0]));
    made_.reserve(count);
    const auto& product = window.scene().scene->product();
    const std::span placements(product.seating().placements);
    for (std::size_t at = 0; at < routes.size(); ++at) {
        if (routes[at] != placement_route::animated)
            continue;
        const auto& placement = placements[at];
        auto [columns, summary] = make_placed_plant(require_plant_model(rules, placement.asset.value_or("")), placement,
                                                    placement_pose(product.transforms(), placement), assembly.math);
        std::string id(placement.id);
        auto charge = window.ledger().begin();
        charge.reserve(sizeof(window_plant_chunk) + membership_byte_sizes::shared_control +
                       list_bytes(columns.transforms) + list_bytes(columns.ranks) + list_bytes(columns.model_indices) +
                       text_list_bytes(columns.models) + text_bytes(id) + summary_bytes(summary));
        made_.push_back(std::make_shared<window_plant_chunk>(
            window_plant_chunk{std::move(charge),
                               {},
                               std::move(columns),
                               {},
                               {},
                               std::move(id),
                               std::make_unique<const plant_chunk_summary>(std::move(summary))}));
    }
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
        const auto anchor =
            chunk->summary ? std::optional(chunk->summary->anchor) : plant_rows_anchor(columns.transforms);
        if (!anchor)
            throw window_refused(window_status::not_representable, refusal(refusal_reason::geometry_not_representable));
        chunk->view = {columns.transforms,
                       columns.ranks,
                       columns.model_indices,
                       chunk->models,
                       {anchor->x, anchor->y, anchor->z},
                       chunk->placement.empty() ? worlddata::plant_space::world : worlddata::plant_space::anchor_local};
        rows_->chunks.push_back(std::move(chunk));
    }
    made_ = decltype(made_)();
    rows_->charge.reserve(sizeof(window_plant_rows) + witness_bytes(rows_->witness) + text_bytes(rows_->snapshot) +
                          text_list_bytes(rows_->layers) + text_list_bytes(rows_->models) + list_bytes(rows_->chunks));
}

} // namespace khaoz::worlddata::map
