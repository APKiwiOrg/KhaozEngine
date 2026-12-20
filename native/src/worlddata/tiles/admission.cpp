#include "admission.hpp"

#include "catalog.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::tiles {
namespace {
admission_result deny(khaoz_tiles_admission_reason reason, std::string_view field = {}) { return {{}, reason, field}; }

admission_result check_body(const coverage& row, const requirement& req, admission_result ok) {
    if (row.membership != KHAOZ_TILES_RESIDENT)
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
    if (req.operation == KHAOZ_TILES_REGION) {
        if (!row.whole())
            return deny(KHAOZ_TILES_UNCOVERED_FIELD, "region");
    } else {
        if (req.layers != 0) {
            if (req.plane < 0 || static_cast<size_t>(req.plane) >= row.planes.size())
                return deny(KHAOZ_TILES_UNCOVERED_FIELD, "plane");
            const auto mask = row.planes[static_cast<size_t>(req.plane)];
            constexpr std::array fields{"heights",      "underlay",        "overlay",
                                        "overlayShape", "overlayRotation", "settings"};
            for (size_t i = 0; i < fields.size(); ++i)
                if ((unsigned{req.layers} & ~unsigned{mask} & (1U << i)) != 0)
                    return deny(KHAOZ_TILES_UNCOVERED_FIELD, fields[i]);
        }
        if (req.objects && !row.objects)
            return deny(KHAOZ_TILES_UNCOVERED_FIELD, "objects");
        if (req.markers && !row.markers)
            return deny(KHAOZ_TILES_UNCOVERED_FIELD, "markers");
    }
    ok.value.canonical_valid = static_cast<uint8_t>(row.canonical);
    return ok;
}
} // namespace

bool coverage::whole() const {
    return objects && markers && !planes.empty() &&
           std::ranges::all_of(planes, [](auto mask) { return mask == region_plane::full; });
}

const admission* admission_of(const version& snapshot) {
    const auto* stored = dynamic_cast<const admission_block*>(snapshot.find(tile_key(admission_kind)));
    return stored ? &stored->value : nullptr;
}

const region_block* find_region(const version& snapshot, region_coord coord) {
    return dynamic_cast<const region_block*>(snapshot.find(tile_key(region_kind, coord)));
}

const catalog_block* catalog(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    if (!state || state->selection != KHAOZ_TILES_COMPLETE || !state->catalog)
        return nullptr;
    return dynamic_cast<const catalog_block*>(snapshot.find(tile_key(catalog_kind)));
}

admission_result admit(const version& snapshot, const requirement& req) {
    const auto* state = admission_of(snapshot);
    if (!state || state->family != family::tiles)
        return deny(KHAOZ_TILES_WRONG_FAMILY);
    if (state->lineage != req.context.expected_lineage)
        return deny(KHAOZ_TILES_WRONG_LINEAGE);
    admission_result ok;
    ok.value.generation = snapshot.generation();
    ok.value.admitted = 1;
    switch (req.operation) {
    case KHAOZ_TILES_CATALOG_IDENTITY:
    case KHAOZ_TILES_CATALOG:
        if (!state->catalog || state->selection != KHAOZ_TILES_COMPLETE)
            return deny(KHAOZ_TILES_CATALOG_UNAVAILABLE);
        return state->binding == req.context.expected_binding ? ok : deny(KHAOZ_TILES_WRONG_BINDING);
    case KHAOZ_TILES_WORLD_IDENTITY:
        if (!state->all_residents || !state->header || !state->clearance || !state->foliage)
            return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
        for (const auto& [key, row] : state->regions) {
            if (row.membership != KHAOZ_TILES_RESIDENT)
                continue;
            if (!row.whole())
                return deny(KHAOZ_TILES_UNCOVERED_FIELD, "region");
            if (!row.canonical)
                return deny(KHAOZ_TILES_MISSING_CANONICAL);
        }
        return ok;
    case KHAOZ_TILES_RESIDENTS:
        return state->all_residents ? ok : deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
    case KHAOZ_TILES_MANIFEST:
        return state->header && state->clearance && state->foliage ? ok : deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
    case KHAOZ_TILES_FIELDS:
    case KHAOZ_TILES_REGION:
    case KHAOZ_TILES_MEMBERSHIP: {
        auto it = state->regions.find(tile_key(region_kind, {req.rx, req.rz}));
        if (it == state->regions.end()) {
            if (req.operation != KHAOZ_TILES_MEMBERSHIP || !state->header || !state->all_residents)
                return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
            ok.value.membership = KHAOZ_TILES_ABSENT;
            return ok;
        }
        const auto& row = it->second;
        ok.value.membership = row.membership;
        if (req.operation == KHAOZ_TILES_MEMBERSHIP)
            return row.membership == KHAOZ_TILES_UNKNOWN ? deny(KHAOZ_TILES_INCOMPLETE_SCOPE) : ok;
        return check_body(row, req, ok);
    }
    default:
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
    }
}
} // namespace khaoz::worlddata::tiles
