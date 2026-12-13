#include "manifest_foliage.hpp"

#include "common/fp_scope.hpp"
#include "manifest.hpp"

#include <algorithm>
#include <cmath>
#include <unordered_set>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t max_samples = 16'777'216;

bool validate_layer(const fp::FpScope&, manifest_foliage& layer, std::int32_t planes,
                    std::unordered_set<std::string>& ids, manifest_input input, refusal_detail& error) {
    const auto reject = [&](khaoz_tiles_refusal_reason reason) {
        error.source_name.emplace(input.source_name);
        error.reason = reason;
        error.layer_id = file_text(layer.id);
        error.cause = manifest_cause::foliage;
        error.inner_reason = reason;
        return false;
    };
    if (!layer.archetypes)
        return reject(KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPES_NULL);
    if (!layer.density) {
        error.set(input, KHAOZ_TILES_REASON_FOLIAGE_DENSITY_NULL, "density");
        error.layer_id = file_text(layer.id);
        error.cause = manifest_cause::argument_null;
        error.param_name = "density";
        return false;
    }
    if (!layer.id || manifest_blank(file_text(*layer.id)))
        return reject(KHAOZ_TILES_REASON_FOLIAGE_ID_BLANK);
    if (layer.plane < 0) {
        error.plane = layer.plane;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_PLANE_NEGATIVE);
    }
    if (!std::isfinite(layer.origin_x) || !std::isfinite(layer.origin_z)) {
        error.origin_x = layer.origin_x;
        error.origin_z = layer.origin_z;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_ORIGIN_NON_FINITE);
    }
    if (!std::isfinite(layer.cell_size) || layer.cell_size <= 0) {
        error.cell_size = layer.cell_size;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_CELL_SIZE_INVALID);
    }
    if (layer.width < 1 || layer.height < 1) {
        error.width = layer.width;
        error.height = layer.height;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_DIMENSIONS_NON_POSITIVE);
    }
    const auto samples = static_cast<std::int64_t>(layer.width) * layer.height;
    if (samples > max_samples) {
        error.sample_count = samples;
        error.maximum_sample_count = max_samples;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_SAMPLE_LIMIT_EXCEEDED);
    }
    if (layer.density->size() != static_cast<std::size_t>(samples)) {
        error.width = layer.width;
        error.height = layer.height;
        error.actual_count = static_cast<std::int32_t>(layer.density->size());
        error.expected_count = static_cast<std::int32_t>(samples);
        error.foliage_expected_count = samples;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_DENSITY_LENGTH_MISMATCH);
    }
    if (!std::isfinite(layer.spacing) || layer.spacing <= 0) {
        error.spacing = layer.spacing;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_SPACING_INVALID);
    }
    if (!std::isfinite(layer.scale_min) || !std::isfinite(layer.scale_max) || layer.scale_min <= 0 ||
        layer.scale_max < layer.scale_min) {
        error.scale_min = layer.scale_min;
        error.scale_max = layer.scale_max;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_SCALE_RANGE_INVALID);
    }
    if (!std::isfinite(layer.root_offset)) {
        error.root_offset = layer.root_offset;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_ROOT_OFFSET_NON_FINITE);
    }
    if (!std::isfinite(layer.door_clearance) || layer.door_clearance < 0) {
        error.door_clearance = layer.door_clearance;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_DOOR_CLEARANCE_INVALID);
    }
    if (!std::isfinite(layer.edge_fade) || layer.edge_fade < 0) {
        error.edge_fade = layer.edge_fade;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_EDGE_FADE_INVALID);
    }

    const auto& models = *layer.archetypes;
    if (models.empty()) {
        error.archetype_count = 0;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPES_EMPTY);
    }
    // The managed constructor materializes the projection before checking any model weights.
    for (std::size_t i = 0; i < models.size(); ++i) {
        if (!models[i]) {
            error.archetype_index = static_cast<std::int32_t>(i);
            return reject(KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_NULL);
        }
    }
    std::unordered_set<std::string> model_ids;
    float total = 0;
    for (std::size_t i = 0; i < models.size(); ++i) {
        const auto& model = required_row(models[i]);
        if (!model.id || manifest_blank(file_text(*model.id))) {
            error.archetype_id = file_text(model.id);
            error.archetype_index = static_cast<std::int32_t>(i);
            return reject(KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_ID_BLANK);
        }
        if (!model_ids.insert(file_text(*model.id)).second) {
            error.archetype_id = file_text(model.id);
            return reject(KHAOZ_TILES_REASON_FOLIAGE_ARCHETYPE_DUPLICATE);
        }
        if (!std::isfinite(model.weight) || model.weight <= 0) {
            error.archetype_id = file_text(model.id);
            error.weight = model.weight;
            return reject(KHAOZ_TILES_REASON_FOLIAGE_WEIGHT_INVALID);
        }
        total += model.weight;
    }
    if (!std::isfinite(total)) {
        error.total_weight = total;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_TOTAL_WEIGHT_NON_FINITE);
    }

    auto& materials = layer.allowed_underlays;
    std::ranges::sort(materials);
    materials.erase(std::unique(materials.begin(), materials.end()), materials.end());
    if (!materials.empty() && materials.front() == 0) {
        error.material_id = 0;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_UNDERLAY_VOID);
    }
    if (!ids.insert(file_text(*layer.id)).second)
        return reject(KHAOZ_TILES_REASON_FOLIAGE_LAYER_DUPLICATE);
    if (layer.plane >= planes) {
        error.plane = layer.plane;
        error.plane_count = planes;
        return reject(KHAOZ_TILES_REASON_FOLIAGE_PLANE_OUTSIDE_WORLD);
    }
    return true;
}

} // namespace

bool validate_foliage(const fp::FpScope& scope, manifest& value, manifest_input input, refusal_detail& refusal) {
    if (!value.foliage_layers)
        return true;
    std::unordered_set<std::string> ids;
    for (auto& layer : *value.foliage_layers) {
        if (!layer) {
            refusal.set(input, KHAOZ_TILES_REASON_FOLIAGE_LAYER_NULL);
            refusal.cause = manifest_cause::foliage;
            refusal.inner_reason = refusal.reason;
            refusal.layer_index = static_cast<std::int32_t>(ids.size());
            return false;
        }
        if (!validate_layer(scope, *layer, value.plane_count, ids, input, refusal))
            return false;
    }
    return true;
}

} // namespace khaoz::worlddata::tiles
