#include "plant_instances.hpp"

#include "plant_retention.hpp"
#include "scene_plant_input.hpp"

#include <algorithm>
#include <new>

namespace khaoz::worlddata::map {
namespace {

/// The one preparation of a chunk, made for the first candidate that asks.
class preparation {
  public:
    [[nodiscard]] plant_failure ensure(const fp::FpScope& scope, plant_chunk_view& chunk,
                                       plant_work& work, plant_instance_options options) {
        if (clearance_)
            return plant_status::complete;
        if (options.inputs != nullptr) {
            const auto status = options.inputs->prepare(scope, chunk, work);
            if (status.status != plant_status::complete)
                return status;
        }
        auto ground = plant_ground::prepare(scope, chunk, options.cache_cells, &work);
        if (const auto* refused = std::get_if<plant_failure>(&ground))
            return *refused;
        ground_.emplace(std::move(*std::get_if<plant_ground>(&ground)));
        auto clearance = plant_clearance::prepare(scope, *ground_, &work);
        if (const auto* refused = std::get_if<plant_failure>(&clearance))
            return *refused;
        clearance_.emplace(std::move(*std::get_if<plant_clearance>(&clearance)));
        return plant_status::complete;
    }

    [[nodiscard]] plant_surface_point evaluate(const fp::FpScope& scope, float x, float z, plant_worker& worker) const {
        if (!clearance_ || !ground_)
            return plant_refused(plant_status::invalid);
        return clearance_->evaluate(scope, ground_->sample(scope, x, z, worker), x, z, worker);
    }

  private:
    std::optional<plant_ground> ground_;
    std::optional<plant_clearance> clearance_;
};

plant_batch refused_batch(plant_failure failure) noexcept {
    plant_batch batch;
    batch.status = failure.status;
    batch.refusal = failure.refusal;
    return batch;
}

/// The places of the names of one table, which keeps them in the order in which they came.
using name_places = std::map<std::string, std::int32_t, std::less<>>;

std::int32_t place_of(std::vector<std::string>& table, name_places& places, std::string_view value) {
    const auto found = places.find(value);
    if (found != places.end())
        return found->second;
    const auto place = static_cast<std::int32_t>(table.size());
    table.emplace_back(value);
    places.emplace(value, place);
    return place;
}

plant_batch generate(const fp::FpScope& scope, plant_chunk_view chunk,
                     const std::function<void(const plant_decision&)>& observe, plant_instance_options options) {
    const auto& layer = *chunk.layer;
    const auto rectangle = plant_chunk_rectangle(scope, chunk);
    if (!rectangle)
        return {plant_status::not_representable, {}, {}, {}};
    if (!chunk.captured)
        return {plant_status::unavailable, {}, {}, {}};
    auto begun = plant_scan::of(scope, chunk, options.clip);
    if (const auto* refused = std::get_if<plant_status>(&begun))
        return {*refused, {}, {}, {}};
    auto& scan = std::get<plant_scan>(begun);
    plant_work unused;
    auto& work = options.work != nullptr ? *options.work : unused;
    if (options.retention != nullptr && !options.retention->begin())
        return refused_batch(plant_status::capacity_exceeded);

    std::vector<float> weights;
    float total = 0.0F;
    for (const auto& model : layer.models) {
        weights.push_back(model.weight);
        total += model.weight;
    }
    const terrain::cover_desc description{sizeof(terrain::cover_desc),
                                          KHAOZ_NATIVE_ABI_VERSION,
                                          layer.scale_min,
                                          layer.scale_max,
                                          layer.root_offset,
                                          total,
                                          weights.data(),
                                          static_cast<std::uint32_t>(weights.size()),
                                          0};
    const auto retained = std::min<std::int64_t>(chunk.limits.samples, chunk.limits.query_samples);

    plant_batch batch;
    name_places support_places, model_places;
    preparation made;
    plant_worker worker;
    worker.cell_metrics = options.cell_metrics;
    plant_candidate candidate{};
    while (scan.next(scope, candidate)) {
        ++work.candidates;
        std::optional<plant_surface_point> point;
        terrain::cover_surface surface{};
        const auto x = candidate.at.world_x, z = candidate.at.world_z;
        if (candidate.place == plant_candidate_place::off_raster) {
            point.emplace();
            point->reason = plant_reason::raster_zero;
            if (layer.support.kind == foliage::support_kind::surface)
                point->owner = layer.support.id;
        } else if (candidate.place == plant_candidate_place::on_raster) {
            if (const auto status = made.ensure(scope, chunk, work, options);
                status.status != plant_status::complete)
                return refused_batch(status);
            if (options.cell_metrics != nullptr)
                ++options.cell_metrics->roots;
            point = made.evaluate(scope, x, z, worker);
            if (point->status != plant_status::complete)
                return {point->status, {}, {}, {}, point->refusal};
        }
        if (point && point->reason != plant_reason::outside_domain)
            surface = {1, {}, point->height, point->density, {point->normal.x, point->normal.y, point->normal.z}};

        terrain::cover_decision decision{};
        if (terrain::decide_cover(scope, description, candidate.at, surface, decision) != KHAOZ_OK)
            return {plant_status::invalid, {}, {}, {}};
        if (candidate.place == plant_candidate_place::clipped)
            decision.kind = KHAOZ_TERRAIN_COVER_OUTSIDE_AREA;

        auto reason = point ? point->reason : plant_reason::outside_domain;
        const plant_instance* instance = nullptr;
        if (decision.kind == KHAOZ_TERRAIN_COVER_ACCEPTED) {
            if (!point)
                return refused_batch(plant_status::invalid);
            const auto model_id = layer.models[decision.model_index].asset_id;
            if (options.retention != nullptr) {
                const auto* asset = options.inputs->assets().find_asset(model_id);
                if (asset == nullptr)
                    return refused_batch(plant_status::invalid);
                if (!options.retention->sample(point->owner, *asset))
                    return refused_batch(plant_status::capacity_exceeded);
            } else if (static_cast<std::int64_t>(batch.instances.size()) >= retained) {
                return refused_batch(plant_status::capacity_exceeded);
            }
            const float3 position{decision.position.x, decision.position.y, decision.position.z};
            const auto support = place_of(batch.supports, support_places, point->owner.value_or(std::string_view{}));
            const auto model = place_of(batch.models, model_places, model_id);
            const auto transform =
                tiles::cover_transform(scope, {position,
                                               {decision.normal.x, decision.normal.y, decision.normal.z},
                                               decision.scale,
                                               decision.yaw,
                                               decision.rank,
                                               0,
                                               decision.model_index});
            instance = &batch.instances.emplace_back(
                plant_instance{transform, position, decision.rank, candidate.at.x, candidate.at.z, support, model});
            ++work.samples;
        } else if (decision.kind == KHAOZ_TERRAIN_COVER_DENSITY_REJECTED) {
            reason = plant_reason::density_rejected;
        }
        if (observe)
            observe({candidate.at.x, candidate.at.z, reason, decision, point ? &*point : nullptr, instance});
    }
    // The managed digest of a chunk prepares it when no candidate did, and may refuse the whole batch.
    if (!plant_known_off_raster(scope, layer, *rectangle)) {
        if (const auto status = made.ensure(scope, chunk, work, options); status.status != plant_status::complete)
            return refused_batch(status);
    }
    return batch;
}

} // namespace

plant_batch plant_instances(const fp::FpScope& scope, const plant_chunk_view& chunk,
                            const std::function<void(const plant_decision&)>& observe, plant_instance_options options) {
    try {
        return generate(scope, chunk, observe, options);
    } catch (const std::bad_alloc&) {
        return refused_batch(plant_allocation_failure());
    }
}

} // namespace khaoz::worlddata::map
