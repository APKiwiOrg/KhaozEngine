#include "region_request.hpp"

#include "abi/abi_guard.hpp"
#include "channel_inputs.hpp"
#include "common/fp_scope.hpp"
#include "cover_settings.hpp"
#include "manifest.hpp"
#include "version_facts.hpp"

#include <algorithm>
#include <optional>

namespace khaoz::worlddata::tiles {
namespace {

using refused = region_read_refusal_reason;

struct generation_slot {
    std::uint32_t channel;
    std::uint64_t region_generations::* generation;
};
constexpr std::array<generation_slot, 10> generation_slots{{
    {tile_channel::Height, &region_generations::height},
    {tile_channel::Ground, &region_generations::ground},
    {tile_channel::Walk, &region_generations::walk},
    {tile_channel::Reach, &region_generations::reach},
    {tile_channel::Water, &region_generations::water},
    {tile_channel::Materials, &region_generations::materials},
    {tile_channel::Objects, &region_generations::objects},
    {tile_channel::Archetypes, &region_generations::archetypes},
    {tile_channel::Cover, &region_generations::cover},
    {tile_channel::CoverFlat, &region_generations::cover_flat},
}};
constexpr std::uint32_t known_channels = [] {
    std::uint32_t mask = 0;
    for (const auto& slot : generation_slots)
        mask |= slot.channel;
    return mask;
}();
/// Their batches rest on the layers of the document and on no requested plane.
constexpr std::uint32_t cover_channels = tile_channel::Cover | tile_channel::CoverFlat;

struct denial {
    refused why = refused::None;
    std::optional<block_key> key;
};

/// The layers that a channel reads on the requested plane, as bits in the order of layer_names, and the objects.
struct needed_values {
    unsigned layers = 0;
    bool objects = false;
};

constexpr unsigned heights_bit = 1, underlay_bit = 2, overlay_bit = 4, shape_bit = 8, rotation_bit = 16,
                   settings_bit = 32;

needed_values values_of(std::uint32_t channel, bool own_region) noexcept {
    switch (channel) {
    case tile_channel::Height:
        return {heights_bit, false};
    case tile_channel::Ground:
        return {region_plane::full, false};
    case tile_channel::Water:
        return {heights_bit | underlay_bit | settings_bit, false};
    case tile_channel::Walk:
    case tile_channel::Objects:
        return {heights_bit, own_region};
    case tile_channel::Reach:
        return {0, true};
    default:
        return {};
    }
}

bool holds_objects(const region_block& body) {
    return std::ranges::all_of(body.objects, [](const auto& object) { return object.has_value(); });
}

bool holds_values(const region_block& body, std::int32_t plane, needed_values needed) {
    constexpr std::size_t tiles = std::size_t{region_edge} * region_edge;
    const auto slot = static_cast<std::size_t>(static_cast<std::uint32_t>(plane));
    if (slot >= body.planes.size())
        return false;
    const auto whole = [&](unsigned bit, const auto& layer) {
        return (needed.layers & bit) == 0 || !layer || layer->size() >= tiles;
    };
    const auto& at = body.planes[slot];
    return whole(heights_bit, at.heights) && whole(heights_bit, body.planes.front().heights) &&
           whole(underlay_bit, at.underlay) && whole(overlay_bit, at.overlay) && whole(shape_bit, at.overlay_shape) &&
           whole(rotation_bit, at.overlay_rotation) && whole(settings_bit, at.settings) &&
           (!needed.objects || holds_objects(body));
}

/// The lowest key of the regions that it was given.
struct first_region {
    std::optional<block_key> key;

    void add(region_coord region) {
        if (const auto next = tile_key(region_kind, region); !key || next < *key)
            key = next;
    }
};

/// Adds the regions that keep a batch from being built, by an empty object slot anywhere or by their own ground.
void add_unreadable_cover(const fp::FpScope& scope, const product_view& view, region_coord region,
                          first_region& first) {
    const auto& layers = foliage_of(*view.snapshot);
    if (layers.empty())
        return;
    for (const auto resident : view.order)
        if (const auto* body = view.resident(resident); body && !holds_objects(*body))
            first.add(resident);
    const auto inputs = inputs_of(scope, *view.snapshot, region, tile_channel::Cover);
    for (const auto searched : inputs.regions.searched(view)) {
        const auto* body = view.resident(searched);
        const auto holds_ground = [&](const auto& layer) {
            return holds_values(*body, required_row(layer).plane, {region_plane::full, false});
        };
        if (body && !std::ranges::all_of(layers, holds_ground))
            first.add(searched);
    }
}

/// The first region by key that a requested channel reads and that lacks a value it needs.
std::optional<block_key> first_unreadable(const fp::FpScope& scope, const product_view& view,
                                          const region_read_request& request) {
    first_region first;
    for (const auto& [channel, generation] : generation_slots) {
        if ((request.mask & channel & ~cover_channels) == 0)
            continue;
        const auto inputs = inputs_of(scope, *view.snapshot, request.region, channel);
        for (const auto region : inputs.regions.searched(view)) {
            const auto* body = view.resident(region);
            if (body && !holds_values(*body, request.plane, values_of(channel, region == request.region)))
                first.add(region);
        }
    }
    if ((request.mask & cover_channels) != 0)
        add_unreadable_cover(scope, view, request.region, first);
    return first.key;
}

/// Why no read can use this version, whatever it asks for.
denial find_version_denial(const version& snapshot, std::uint64_t expected_lineage) {
    const auto* state = admission_of(snapshot);
    if (!state || state->family != family::tiles)
        return {refused::WrongFamily, {}};
    if (state->lineage != expected_lineage)
        return {refused::WrongLineage, {}};
    if (const auto gap = check_complete(snapshot); gap.reason)
        return {refused::IncompleteCoverage,
                gap.region ? std::optional(tile_key(region_kind, *gap.region)) : std::nullopt};
    if (const auto mismatch = first_mismatch(snapshot))
        return {refused::IncompleteCoverage, mismatch};
    return {};
}

/// Whether the version selects the catalog of this binding. It has passed the check above.
bool selects(const version& snapshot, std::uint64_t binding) {
    return catalog(snapshot) && admission_of(snapshot)->binding == binding;
}

denial find_denial(const fp::FpScope& scope, const version& snapshot, const region_read_request& request) {
    if (request.mask == 0 || (request.mask & ~known_channels) != 0)
        return {refused::InvalidMask, {}};
    if (const auto denied = find_version_denial(snapshot, request.expected_lineage); denied.why != refused::None)
        return denied;
    const bool asks_cover = (request.mask & cover_channels) != 0;
    if (asks_cover && !admission_of(snapshot)->foliage)
        return {refused::IncompleteCoverage, tile_key(foliage_kind)};
    if (!selects(snapshot, request.expected_binding))
        return {refused::WrongCatalog, {}};

    const auto view = product_view_of(snapshot, product_need::catalog);
    product_outcome absent;
    if (!check_plane(view, request.plane, absent))
        return {refused::AbsentPlane, {}};
    if (!view.resident(request.region))
        return {refused::MissingTarget, tile_key(region_kind, request.region)};
    if (asks_cover)
        if (const auto setting = refused_setting(scope, view, request.region))
            return {refused::ManagedOnlyInputs, setting};
    if (!is_readable(snapshot))
        if (const auto region = first_unreadable(scope, view, request))
            return {refused::ManagedOnlyInputs, region};
    return {};
}

denial find_interiors_denial(const version& snapshot, const world_read_request& request) {
    if (const auto denied = find_version_denial(snapshot, request.expected_lineage); denied.why != refused::None)
        return denied;
    if (!selects(snapshot, request.expected_binding))
        return {refused::WrongCatalog, {}};
    const auto view = product_view_of(snapshot, product_need::catalog);
    if (!is_bounded_tile(view.geometry.tile_size))
        return {refused::ManagedOnlyInputs, tile_key(geometry_kind)};
    if (const auto region = first_without_interiors(view))
        return {refused::ManagedOnlyInputs, region};
    return {};
}

khaoz_status answer(const denial& denied, const region_read_request& request, region_read_refusal& refusal) {
    if (denied.why == refused::None)
        return KHAOZ_OK;
    refusal = {request, denied.why, denied.key.has_value(), denied.key.value_or(block_key{})};
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace

khaoz_status check_region_request(const fp::FpScope& scope, const version_lease& snapshot,
                                  const region_read_request& request, region_read_refusal& refusal) {
    if (!snapshot.get())
        return KHAOZ_ERROR_STALE_HANDLE;
    return answer(find_denial(scope, *snapshot, request), request, refusal);
}

khaoz_status check_description_request(const version_lease& snapshot, std::uint64_t expected_lineage,
                                       region_read_refusal& refusal) {
    if (!snapshot.get())
        return KHAOZ_ERROR_STALE_HANDLE;
    region_read_request request{};
    request.expected_lineage = expected_lineage;
    return answer(find_version_denial(*snapshot, expected_lineage), request, refusal);
}

khaoz_status check_interiors_request(const version_lease& snapshot, const world_read_request& request,
                                     region_read_refusal& refusal) {
    if (!snapshot.get())
        return KHAOZ_ERROR_STALE_HANDLE;
    return answer(find_interiors_denial(*snapshot, request), refused_request(request), refusal);
}

khaoz_status read_region_generations(const version_lease& snapshot, region_read_request request,
                                     region_generations& result, region_read_refusal& refusal) noexcept {
    const fp::FpScope scope;
    result = {};
    refusal = {};
    region_generations found{};
    const auto status = abi::guard([&]() -> khaoz_status {
        if (const auto checked = check_region_request(scope, snapshot, request, refusal); checked != KHAOZ_OK)
            return checked;
        for (const auto& [channel, generation] : generation_slots)
            if ((request.mask & channel) != 0)
                found.*generation = channel_generation(scope, *snapshot, request, channel);
        return KHAOZ_OK;
    });
    if (status == KHAOZ_OK)
        result = found;
    return status;
}

khaoz_status read_world_interiors_generation(const version_lease& snapshot, world_read_request request,
                                             uint64_t& generation, region_read_refusal& refusal) noexcept {
    const fp::FpScope scope;
    generation = 0;
    refusal = {};
    return abi::guard([&]() -> khaoz_status {
        const auto checked = check_interiors_request(snapshot, request, refusal);
        if (checked == KHAOZ_OK)
            generation = interiors_generation(*snapshot);
        return checked;
    });
}

} // namespace khaoz::worlddata::tiles
