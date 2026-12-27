#include "admission.hpp"

#include "catalog.hpp"
#include "region_source.hpp"
#include "region_write.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {
admission_result deny(khaoz_tiles_admission_reason reason, std::string_view field = {}) { return {{}, reason, field}; }

} // namespace

const admission* admission_of(const version& snapshot) { return tile_part<admission>(snapshot, admission_kind); }

const region_block* find_region(const version& snapshot, region_coord coord) {
    return dynamic_cast<const region_block*>(snapshot.find(tile_key(region_kind, coord)));
}

bool is_handed_over(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    return state && state->family == family::tiles && !state->from_files;
}

std::span<const version_entry> tile_entries(const version& snapshot, tile_kind kind) {
    const auto of_kind = [](const version_entry& entry) { return std::pair(entry.key.area, entry.key.kind); };
    const auto key = tile_key(kind);
    return std::ranges::equal_range(snapshot.entries(), std::pair(key.area, key.kind), {}, of_kind);
}

region_range::region_range(const version& snapshot, std::optional<std::uint32_t> selected)
    : state_(admission_of(snapshot)), selected_(selected) {
    if (state_ && state_->family == family::tiles && !state_->from_files) {
        loaded_ = tile_entries(snapshot, region_kind);
        sources_ = tile_entries(snapshot, source_kind);
        state_ = nullptr;
    }
}

region_range::iterator::iterator(const region_range& range) noexcept
    : loaded_(range.loaded_), sources_(range.sources_), selected_(range.selected_),
      from_files_(range.state_ != nullptr) {
    if (range.state_) {
        at_ = range.state_->regions.begin();
        end_ = range.state_->regions.end();
    }
    seek();
}

bool region_range::iterator::next_is_loaded() const noexcept {
    if (sources_.empty())
        return true;
    if (loaded_.empty())
        return false;
    const auto& body = loaded_.front().key;
    const auto& source = sources_.front().key;
    return std::pair(body.x, body.z) <= std::pair(source.x, source.z);
}

void region_range::iterator::advance() noexcept {
    if (from_files_) {
        ++at_;
    } else if (next_is_loaded()) {
        const auto& body = loaded_.front().key;
        if (!sources_.empty() && body.x == sources_.front().key.x && body.z == sources_.front().key.z)
            sources_ = sources_.subspan(1);
        loaded_ = loaded_.subspan(1);
    } else {
        sources_ = sources_.subspan(1);
    }
}

void region_range::iterator::seek() noexcept {
    while (*this != std::default_sentinel && selected_ && (**this).membership != *selected_)
        advance();
}

region_record region_range::iterator::operator*() const noexcept {
    if (from_files_)
        return {at_->first, at_->second.membership, &at_->second};
    if (next_is_loaded())
        return {loaded_.front().key, KHAOZ_TILES_RESIDENT, nullptr};
    const auto& source = sources_.front().key;
    return {tile_key(region_kind, {source.x, source.z}), KHAOZ_TILES_UNLOADED, nullptr};
}

region_range::iterator& region_range::iterator::operator++() noexcept {
    advance();
    seek();
    return *this;
}

bool region_range::iterator::operator==(std::default_sentinel_t) const noexcept {
    return from_files_ ? at_ == end_ : loaded_.empty() && sources_.empty();
}

region_range regions_of(const version& snapshot) { return {snapshot, std::nullopt}; }
region_range loaded_regions(const version& snapshot) { return {snapshot, KHAOZ_TILES_RESIDENT}; }
region_range known_regions(const version& snapshot) { return {snapshot, KHAOZ_TILES_UNLOADED}; }

std::uint64_t binding_of(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    if (state && state->family == family::tiles && !state->from_files) {
        const auto* stored = dynamic_cast<const catalog_block*>(snapshot.find(tile_key(catalog_kind)));
        return stored ? stored->generation() : 0;
    }
    return state ? state->binding : 0;
}

std::optional<region_record> inspect_region(const version& snapshot, region_coord coord) {
    const auto* state = admission_of(snapshot);
    if (!state || state->family != family::tiles)
        return std::nullopt;
    const auto key = tile_key(region_kind, coord);
    if (!state->from_files) {
        if (find_region(snapshot, coord))
            return region_record{key, KHAOZ_TILES_RESIDENT, nullptr};
        if (tile_part<source_hash>(snapshot, source_kind, coord))
            return region_record{key, KHAOZ_TILES_UNLOADED, nullptr};
        return region_record{key, KHAOZ_TILES_ABSENT, nullptr};
    }
    const auto found = state->regions.find(key);
    if (found == state->regions.end())
        return std::nullopt;
    return region_record{found->first, found->second.membership, &found->second};
}

std::uint32_t state_of(const version& snapshot, region_coord coord) {
    const auto found = inspect_region(snapshot, coord);
    return found ? found->membership : std::uint32_t{KHAOZ_TILES_ABSENT};
}

digest256 region_digest(const version& snapshot, region_coord coord) {
    const auto* body = find_region(snapshot, coord);
    if (!body)
        throw std::logic_error("A region digest needs a resident region");
    return body->digest.get([&] {
        const auto bytes = write_region_text(*body);
        return sha256(std::as_bytes(std::span(bytes)));
    });
}

const catalog_block* catalog(const version& snapshot) {
    const auto* state = admission_of(snapshot);
    if (!state || state->family != family::tiles ||
        (state->from_files && (state->selection != KHAOZ_TILES_COMPLETE || !state->catalog)))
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
        if (!catalog(snapshot))
            return deny(KHAOZ_TILES_CATALOG_UNAVAILABLE);
        return binding_of(snapshot) == req.context.expected_binding ? ok : deny(KHAOZ_TILES_WRONG_BINDING);
    case KHAOZ_TILES_WORLD_IDENTITY:
        return tile_part<manifest>(snapshot, geometry_kind) ? ok : deny(KHAOZ_TILES_INCOMPLETE_SCOPE, "geometry");
    case KHAOZ_TILES_RESIDENTS:
    case KHAOZ_TILES_MANIFEST:
        return ok;
    case KHAOZ_TILES_FIELDS:
    case KHAOZ_TILES_REGION:
    case KHAOZ_TILES_MEMBERSHIP: {
        const region_coord coord{req.rx, req.rz};
        ok.value.membership = state_of(snapshot, coord);
        if (req.operation == KHAOZ_TILES_MEMBERSHIP)
            return ok;
        if (ok.value.membership != KHAOZ_TILES_RESIDENT)
            return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
        const auto* body = find_region(snapshot, coord);
        if (!body)
            return deny(KHAOZ_TILES_UNCOVERED_FIELD, "region");
        if (req.layers && (req.plane < 0 || static_cast<std::size_t>(req.plane) >= body->planes.size()))
            return deny(KHAOZ_TILES_UNCOVERED_FIELD, "plane");
        ok.value.canonical_valid = 1;
        return ok;
    }
    default:
        return deny(KHAOZ_TILES_INCOMPLETE_SCOPE);
    }
}
} // namespace khaoz::worlddata::tiles
