#include "admission.hpp"

#include "catalog.hpp"
#include "region_source.hpp"

#include <algorithm>
#include <stdexcept>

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
            for (size_t i = 0; i < layer_names.size(); ++i)
                if ((unsigned{req.layers} & ~unsigned{mask} & (1U << i)) != 0)
                    return deny(KHAOZ_TILES_UNCOVERED_FIELD, layer_names[i]);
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

const admission* admission_of(const version& snapshot) { return tile_part<admission>(snapshot, admission_kind); }

const region_block* find_region(const version& snapshot, region_coord coord) {
    return dynamic_cast<const region_block*>(snapshot.find(tile_key(region_kind, coord)));
}

region_range::iterator::iterator(const admission* state, std::optional<std::uint32_t> selected) noexcept
    : selected_(selected), legacy_(state != nullptr) {
    if (state) {
        at_ = state->regions.begin();
        end_ = state->regions.end();
        seek();
    }
}

void region_range::iterator::seek() noexcept {
    while (at_ != end_ && selected_ && at_->second.membership != *selected_)
        ++at_;
}

region_record region_range::iterator::operator*() const noexcept {
    return {at_->first, at_->second.membership, &at_->second};
}

region_range::iterator& region_range::iterator::operator++() noexcept {
    ++at_;
    seek();
    return *this;
}

bool region_range::iterator::operator==(std::default_sentinel_t) const noexcept { return !legacy_ || at_ == end_; }

region_range regions_of(const version& snapshot) { return {admission_of(snapshot), std::nullopt}; }
region_range loaded_regions(const version& snapshot) { return {admission_of(snapshot), KHAOZ_TILES_RESIDENT}; }
region_range known_regions(const version& snapshot) { return {admission_of(snapshot), KHAOZ_TILES_UNLOADED}; }

world_scope scope_of(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    return state ? world_scope{state->all_residents, state->header, state->clearance, state->foliage} : world_scope{};
}

std::uint64_t binding_of(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    return state ? state->binding : 0;
}

std::optional<region_record> inspect_region(const version& snapshot, region_coord coord) {
    const auto* state = admission_of(snapshot);
    if (!state)
        return std::nullopt;
    const auto found = state->regions.find(tile_key(region_kind, coord));
    if (found == state->regions.end())
        return std::nullopt;
    return region_record{found->first, found->second.membership, &found->second};
}

std::uint32_t state_of(const version& snapshot, region_coord coord) {
    const auto found = inspect_region(snapshot, coord);
    return found ? found->membership : std::uint32_t{KHAOZ_TILES_ABSENT};
}

bool has_region_digest(const version& snapshot, region_coord coord) {
    const auto* body = find_region(snapshot, coord);
    const auto* stored = tile_part<canonical_content>(snapshot, canonical_kind, coord);
    return body && stored && stored->revision == body->generation();
}

digest256 region_digest(const version& snapshot, region_coord coord) {
    const auto* stored = tile_part<canonical_content>(snapshot, canonical_kind, coord);
    if (!stored)
        throw std::logic_error("A resident region has no canonical digest");
    return stored->digest;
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
        return binding_of(snapshot) == req.context.expected_binding ? ok : deny(KHAOZ_TILES_WRONG_BINDING);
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
