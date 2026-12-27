#include "objects_channel.hpp"

#include "channel_text.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "manifest.hpp"
#include "placement.hpp"
#include "row_tally.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct channel_rows {
    std::vector<object_row> rows;
    std::vector<std::uint8_t> text;
    objects_channel channel;

    channel_rows(std::uint64_t generation, tile_origin origin) noexcept : channel{generation, origin, {}, {}} {}
    channel_rows(const channel_rows&) = delete;
    channel_rows& operator=(const channel_rows&) = delete;
};

/// Stops at the first failure.
void add_objects(const fp::FpScope& scope, const product_view& view, const region_block& body, std::int32_t plane,
                 channel_rows& into, product_outcome& outcome) {
    key_texts keys(into.text);
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held)
            return;
        const auto object = borrowed(held);
        if (object.plane != plane)
            continue;
        object_row row{};
        row.object_slot = narrow_count(slot);
        row.object_id = object.id;
        row.archetype_key = keys.range_of(object.archetype_id);
        row.anchor_tile = {object.x, object.z, object.plane};
        row.raw_rotation = object.rotation;
        if (const auto* archetype = find_archetype(*view.catalog, object.archetype_id))
            row.placement = resolved_placement(scope, view, {*archetype, object}, into.channel.origin, outcome);
        if (outcome.failed())
            return;
        into.rows.push_back(row);
    }
}

} // namespace

std::shared_ptr<const objects_channel> build_objects_channel(const fp::FpScope& scope, const product_view& view,
                                                             std::uint64_t generation, region_coord region,
                                                             std::int32_t plane, product_outcome& outcome) {
    const auto built = std::make_shared<channel_rows>(generation, region_origin(view, region));
    if (const auto* body = view.resident(region))
        add_objects(scope, view, *body, plane, *built, outcome);
    if (outcome.failed())
        return nullptr;
    built->rows.shrink_to_fit();
    built->text.shrink_to_fit();
    built->channel.objects = built->rows;
    built->channel.text_utf16le = built->text;
    return {built, &built->channel};
}

} // namespace khaoz::worlddata::tiles
