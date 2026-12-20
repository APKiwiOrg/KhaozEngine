#include "catalog_validation.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_worldmath.h"
#include "manifest.hpp"

#include <array>
#include <cmath>
#include <numbers>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using reason = khaoz_tiles_refusal_reason;

struct component {
    std::string_view name;
    std::optional<float> value;
};

bool bounds(std::span<const component> fields, bool box, refusal_detail& r) {
    for (const auto& [name, value] : fields) {
        if (value && !std::isfinite(*value)) {
            r.reason = box ? KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_NON_FINITE
                           : KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_NON_FINITE;
            r.field = name;
            r.value = value;
            return false;
        }
    }
    for (std::size_t i = box ? 0 : 1; i + 1 < fields.size(); i += 2) {
        const auto& [low, lo] = fields[i];
        const auto& [high, hi] = fields[i + 1];
        if (lo && hi && !(*lo < *hi)) {
            r.reason = box ? KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_BOUNDS_UNORDERED
                           : KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_BOUNDS_UNORDERED;
            r.min_field = low;
            r.max_field = high;
            r.minimum = lo;
            r.maximum = hi;
            return false;
        }
    }
    return true;
}

bool geometry(const catalog_archetype& a, refusal_detail& r) {
    if (a.walk_surfaces) {
        for (std::size_t i = 0; i < a.walk_surfaces->size(); ++i) {
            const auto& s = (*a.walk_surfaces)[i];
            if (!s)
                r.reason = KHAOZ_TILES_REASON_CATALOG_WALK_SURFACE_NULL;
            if (!s || !bounds(std::array<component, 5>{{{"height", s->height},
                                                        {"minX", s->min_x},
                                                        {"maxX", s->max_x},
                                                        {"minZ", s->min_z},
                                                        {"maxZ", s->max_z}}},
                              false, r)) {
                r.surface_index = static_cast<std::int32_t>(i);
                return false;
            }
        }
    }
    if (a.collision_height && !(std::isfinite(*a.collision_height) && *a.collision_height > 0)) {
        r.reason = KHAOZ_TILES_REASON_CATALOG_COLLISION_HEIGHT_INVALID;
        r.field = "collisionHeight";
        r.value = a.collision_height;
        return false;
    }
    if (!a.collision_boxes)
        return true;
    if (a.collision != collision_kind::solid && a.collision != collision_kind::diagonal) {
        r.reason = KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_KIND_UNSUPPORTED;
        r.collision_kind = static_cast<std::int32_t>(a.collision);
        return false;
    }
    for (std::size_t i = 0; i < a.collision_boxes->size(); ++i) {
        const auto& b = (*a.collision_boxes)[i];
        if (!b)
            r.reason = KHAOZ_TILES_REASON_CATALOG_COLLISION_BOX_NULL;
        if (!b || !bounds(std::array<component, 7>{{{"minX", b->min_x},
                                                    {"maxX", b->max_x},
                                                    {"minY", b->min_y},
                                                    {"maxY", b->max_y},
                                                    {"minZ", b->min_z},
                                                    {"maxZ", b->max_z},
                                                    {"yawDegrees", b->yaw_degrees}}},
                          true, r)) {
            r.collision_box_index = static_cast<std::int32_t>(i);
            return false;
        }
    }
    return true;
}

float cosine(const fp::FpScope&, float degrees) {
    return khaoz_worldmath_cosf(degrees * (std::numbers::pi_v<float> / 180.0F));
}

std::optional<reason> steep_problem(const fp::FpScope& scope, const catalog_material& m, const catalog_data& data,
                                    refusal_detail& r) {
    if (!m.steep)
        return std::nullopt;
    const auto& s = *m.steep;
    const auto it = data.material_index.find(s.material);
    if (s.material == m.id || it == data.material_index.end()) {
        r.companion_material_id = s.material;
        return s.material == m.id ? KHAOZ_TILES_REASON_STEEP_SELF_REFERENCE
                                  : KHAOZ_TILES_REASON_STEEP_COMPANION_MISSING;
    }
    const auto& companion = data.materials[it->second];
    if (companion.kind == material_kind::water) {
        r.companion_material_id = s.material;
        r.companion_material_name = file_text(companion.name);
        return KHAOZ_TILES_REASON_STEEP_COMPANION_WATER;
    }
    const float from = s.from_degrees.value_or(40.0F);
    const float to = s.to_degrees.value_or(55.0F);
    const auto inside = [](float angle) { return angle > 0 && angle < 90; };
    if (inside(from) && inside(to) && from < to && cosine(scope, to) < cosine(scope, from))
        return std::nullopt;
    r.from_degrees = from;
    r.to_degrees = to;
    if (!inside(from) || !inside(to)) {
        r.field = !inside(from) ? "fromDegrees" : "toDegrees";
        return !inside(from) ? KHAOZ_TILES_REASON_STEEP_FROM_OUTSIDE_RIGHT_ANGLE
                             : KHAOZ_TILES_REASON_STEEP_TO_OUTSIDE_RIGHT_ANGLE;
    }
    if (from < to)
        return KHAOZ_TILES_REASON_STEEP_COSINES_COLLAPSED;
    r.from_is_default = !s.from_degrees;
    r.to_is_default = !s.to_degrees;
    return KHAOZ_TILES_REASON_STEEP_BAND_UNORDERED;
}

std::optional<reason> relief_problem(const catalog_material& m, refusal_detail& r) {
    if (const auto h = m.height_blend_sharpness) {
        if (!m.height_texture || manifest_blank(file_text(*m.height_texture))) {
            r.field = "heightBlendSharpness";
            return KHAOZ_TILES_REASON_GROUND_MATERIAL_HEIGHT_SHARPNESS_WITHOUT_HEIGHT;
        }
        if (!(*h >= 1 && *h <= 64)) {
            r.field = "heightBlendSharpness";
            r.value = h;
            return KHAOZ_TILES_REASON_GROUND_MATERIAL_HEIGHT_SHARPNESS_OUTSIDE_RANGE;
        }
    }
    if (m.feather) {
        if (const auto w = m.feather->width_metres; w && (!std::isfinite(*w) || *w <= 0)) {
            r.field = "feather.widthMetres";
            r.value = w;
            return KHAOZ_TILES_REASON_GROUND_MATERIAL_FEATHER_WIDTH_INVALID;
        }
        if (const auto b = m.feather->breakup; b && !(*b >= 0 && *b <= 1)) {
            r.field = "feather.breakup";
            r.value = b;
            return KHAOZ_TILES_REASON_GROUND_MATERIAL_FEATHER_BREAKUP_OUTSIDE_RANGE;
        }
    }
    if (m.tiling < anti_tiling::none || m.tiling > anti_tiling::rotate) {
        r.field = "antiTiling";
        r.value = static_cast<float>(m.tiling);
        return KHAOZ_TILES_REASON_GROUND_MATERIAL_ANTI_TILING_UNDEFINED;
    }
    return std::nullopt;
}

} // namespace

bool add_material(catalog_data& data, catalog_material m, refusal_detail& r) {
    if (m.id == 0) {
        r.reason = KHAOZ_TILES_REASON_CATALOG_MATERIAL_ID_RESERVED;
    } else if (const auto it = data.material_index.find(m.id); it != data.material_index.end()) {
        r.reason = KHAOZ_TILES_REASON_CATALOG_MATERIAL_DUPLICATE;
        r.first_source_name = file_text(data.materials[it->second].source_name);
        r.material_name = file_text(m.name);
    } else {
        m.key = m.id;
        data.material_index.emplace(m.key, data.materials.size());
        data.materials.push_back(std::move(m));
        return true;
    }
    r.material_id = m.id;
    r.source_name = file_text(m.source_name);
    return false;
}

bool add_archetype(catalog_data& data, catalog_archetype a, refusal_detail& r) {
    if (!a.id || manifest_blank(file_text(*a.id))) {
        r.reason = KHAOZ_TILES_REASON_CATALOG_ARCHETYPE_ID_MISSING;
    } else {
        auto key = required_row(ordinal_key(*a.id));
        if (const auto it = data.archetype_index.find(key); it != data.archetype_index.end()) {
            r.reason = KHAOZ_TILES_REASON_CATALOG_ARCHETYPE_DUPLICATE;
            r.first_source_name = file_text(data.archetypes[it->second].source_name);
        } else {
            if (a.lod_mesh_ref && manifest_blank(file_text(*a.lod_mesh_ref)))
                a.lod_mesh_ref.reset();
            if (a.walk_surfaces && a.walk_surfaces->empty())
                a.walk_surfaces.reset();
            if (a.collision_boxes && a.collision_boxes->empty())
                a.collision_boxes.reset();
            if (geometry(a, r)) {
                a.key = *a.id;
                data.archetype_index.emplace(std::move(key), data.archetypes.size());
                data.archetypes.push_back(std::move(a));
                return true;
            }
        }
    }
    r.archetype_id = file_text(a.id);
    r.source_name = file_text(a.source_name);
    return false;
}

bool validate_materials(const fp::FpScope& scope, const catalog_data& data, refusal_detail& r) {
    for (bool steep : {true, false}) {
        for (const auto& entry : data.material_index) {
            const auto& m = data.materials[entry.second];
            r.reason = steep ? steep_problem(scope, m, data, r) : relief_problem(m, r);
            if (r.reason) {
                r.source_name = file_text(m.source_name);
                r.material_id = m.id;
                r.material_name = file_text(m.name);
                return false;
            }
        }
    }
    return true;
}

} // namespace khaoz::worlddata::tiles
