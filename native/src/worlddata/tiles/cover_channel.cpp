#include "cover_channel.hpp"

#include "../terrain/cover.hpp"
#include "channel_inputs.hpp"
#include "channel_text.hpp"
#include "common/fp_scope.hpp"
#include "cover_objects.hpp"
#include "cover_settings.hpp"
#include "cover_surface.hpp"
#include "manifest.hpp"
#include "row_tally.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct cover_rows {
    std::vector<cover_instance> instances;
    std::vector<cover_layer> layers;
    std::vector<text_range> models;
    std::vector<std::uint8_t> text;
    cover_channel channel{};

    cover_rows() = default;
    cover_rows(const cover_rows&) = delete;
    cover_rows& operator=(const cover_rows&) = delete;
};

/// The column of the weights and its sum, as the managed distribution adds it up once per layer.
struct model_weights {
    std::vector<float> values;
    float total = 0.0F;

    explicit model_weights(const manifest_foliage& layer) {
        for (const auto& model : required_row(layer.archetypes)) {
            values.push_back(required_row(model).weight);
            total += values.back();
        }
    }
};

/// For a value that the request check refuses, unless a sample has failed before.
void fail_unchecked(product_outcome& outcome) noexcept {
    product_outcome unchecked;
    unchecked.kind = KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
    fail(outcome, unchecked);
}

vec3 vector_of(const khaoz_terrain_vec3& value) noexcept { return {value.x, value.y, value.z}; }

/// Decides one candidate. Nothing means a sample that the kernel refuses, which a failed one is too.
std::optional<terrain::cover_decision> decide(const fp::FpScope& scope, const product_view& view,
                                              const cover_source& source, const terrain::cover_desc& desc,
                                              const terrain::cover_candidate& candidate, product_outcome& outcome) {
    const auto sample = sample_cover(scope, view, source, {candidate.world_x, candidate.world_z}, outcome);
    const terrain::cover_surface surface{
        1, {}, sample.height, sample.density, {sample.normal.x, sample.normal.y, sample.normal.z}};
    terrain::cover_decision decision{};
    if (terrain::decide_cover(scope, desc, candidate, surface, decision) != KHAOZ_OK)
        return std::nullopt;
    return decision;
}

/// Plants one layer in the scan order of GroundCoverDistribution.Run, z before x, and stops at a refused sample.
/// `first` names the layer and its first model.
void plant(const fp::FpScope& scope, const product_view& view, const cover_source& source, const cover_area& area,
           const cover_instance& first, std::vector<cover_instance>& into, product_outcome& outcome) {
    const auto& layer = source.layer;
    const auto addresses = lattice_over(scope, area, layer.spacing);
    if (!addresses)
        return fail_unchecked(outcome);
    const model_weights weights(layer);
    terrain::cover_desc desc{};
    desc.scale_min = layer.scale_min;
    desc.scale_max = layer.scale_max;
    desc.root_offset = layer.root_offset;
    desc.total_weight = weights.total;
    desc.model_weights = weights.values.data();
    desc.model_count = narrow_count(weights.values.size());
    // The last address can be the last one of 32 bits.
    for (std::int64_t z = addresses->first_z; z <= addresses->last_z; ++z)
        for (std::int64_t x = addresses->first_x; x <= addresses->last_x; ++x) {
            const auto candidate = terrain::make_cover_candidate(
                scope, {static_cast<std::int32_t>(x), static_cast<std::int32_t>(z), layer.seed}, layer.spacing);
            if (!area.holds({candidate.world_x, candidate.world_z}))
                continue;
            const auto decision = decide(scope, view, source, desc, candidate, outcome);
            if (!decision)
                return fail_unchecked(outcome);
            if (decision->kind == KHAOZ_TERRAIN_COVER_ACCEPTED)
                into.push_back({vector_of(decision->position), vector_of(decision->normal), decision->scale,
                                decision->yaw, decision->rank, first.layer, first.model + decision->model_index});
        }
}

} // namespace

std::shared_ptr<const cover_channel> build_cover_channel(const fp::FpScope& scope, const product_view& view,
                                                         std::uint64_t generation, region_coord region,
                                                         bool smooth_normals, product_outcome& outcome) {
    // The kernels promise nothing for these settings, so a build without the check stops here.
    if (refused_setting(scope, view, region)) {
        fail_unchecked(outcome);
        return nullptr;
    }
    const auto& layers = foliage_of(*view.snapshot);
    const auto built = std::make_shared<cover_rows>();
    if (!layers.empty()) {
        const auto inputs = inputs_of(scope, *view.snapshot, region, tile_channel::Cover);
        const auto objects = collect_cover_objects(scope, view, layers, region, inputs.regions.searched(view), outcome);
        const auto area = area_of(scope, view, region);
        key_texts keys(built->text);
        for (const auto& row : layers) {
            if (outcome.failed())
                break;
            const auto& layer = required_row(row);
            cover_layer planted{};
            planted.model_offset = narrow_count(built->models.size());
            planted.instance_offset = narrow_count(built->instances.size());
            for (const auto& model : required_row(layer.archetypes))
                built->models.push_back(keys.range_of(required_row(model).id));
            planted.model_count = narrow_count(built->models.size()) - planted.model_offset;
            cover_instance first{};
            first.layer = narrow_count(built->layers.size());
            first.model = planted.model_offset;
            plant(scope, view, {layer, objects.on(layer.plane), smooth_normals}, area, first, built->instances,
                  outcome);
            planted.instance_count = narrow_count(built->instances.size()) - planted.instance_offset;
            built->layers.push_back(planted);
        }
    }
    if (outcome.failed())
        return nullptr;
    built->instances.shrink_to_fit();
    built->models.shrink_to_fit();
    built->text.shrink_to_fit();
    built->channel = {generation, built->instances, built->layers, built->models, built->text};
    return {built, &built->channel};
}

} // namespace khaoz::worlddata::tiles
