#pragma once

#include "tiles_handover_rows.hpp"
#include "tiles_region_rows.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/catalog.hpp"
#include "worlddata/tiles/region_source.hpp"
#include "worlddata/tiles/resident_order.hpp"

#include <algorithm>
#include <bit>
#include <cstdint>
#include <set>
#include <span>
#include <stdexcept>

namespace khaoz::test {

inline void add_changed_parts(handover_rows& rows, const product_input& input, const worlddata::version& base) {
    const auto& header = input.header;
    const auto* identity = tiles::tile_part<tiles::manifest>(base, tiles::manifest_kind);
    const auto* geometry = tiles::tile_part<tiles::manifest>(base, tiles::geometry_kind);
    const auto bits = [](float value) { return std::bit_cast<std::uint32_t>(value); };
    if (!geometry || !identity || !tiles::same_manifest_identity(*identity, header) ||
        geometry->plane_count != header.plane_count || bits(geometry->tile_size) != bits(header.tile_size) ||
        bits(geometry->plane_height) != bits(header.plane_height))
        rows.set_header(header);
    if (!identity || identity->markers != header.markers)
        rows.set_index(header);

    const auto changed_part = [&](tiles::tile_kind kind, const auto& value, auto member, auto action) {
        if (header.*action == tiles::block_action::keep)
            return false;
        const auto* previous = tiles::tile_part<tiles::manifest>(base, kind);
        if (!previous || !value)
            return (previous != nullptr) != value.has_value();
        tiles::manifest part;
        part.*member = value;
        part.*action = header.*action;
        return tiles::encode_manifest_rows(*previous) != tiles::encode_manifest_rows(part);
    };
    if (changed_part(tiles::foliage_kind, header.foliage_layers, &tiles::manifest::foliage_layers,
                     &tiles::manifest::foliage_action))
        rows.set_foliage(header);
    if (changed_part(tiles::clearance_kind, header.clearance, &tiles::manifest::clearance,
                     &tiles::manifest::clearance_action))
        rows.set_clearance(header);

    if (input.same_catalog)
        return;
    const auto* catalog = tiles::catalog(base);
    const bool changed_catalog = input.catalog ? !catalog || tiles::encode_catalog_rows(catalog->rows()) !=
                                                                 tiles::encode_catalog_rows(*input.catalog)
                                               : catalog != nullptr;
    if (changed_catalog)
        rows.set_catalog(input.catalog);
}

inline void add_changed_regions(handover_rows& rows, const product_input& input, const worlddata::version& base) {
    std::set<worlddata::block_key> requested;
    for (const auto& slot : tiles::required_row(input.header.regions)) {
        const auto& known = tiles::required_row(slot);
        const tiles::region_coord coord{known.rx, known.rz};
        if (!requested.insert(tiles::tile_key(tiles::region_kind, coord)).second)
            throw std::invalid_argument("A known region appears twice");
        const auto* old = tiles::tile_part<tiles::source_hash>(base, tiles::source_kind, coord);
        if (!old || !tiles::same_text(tiles::text_ref(old->text), tiles::text_ref(known.hash)))
            rows.add_known(known);
    }

    const auto previous = tiles::order_of(base).value_or(tiles::resident_order_view{});
    auto retained = std::span<const tiles::region_coord>(previous);
    for (const auto& authored : input.residents) {
        if (!requested.insert(tiles::tile_key(tiles::region_kind, authored.coord)).second)
            throw std::invalid_argument("A loaded region appears twice or is also known");
        // The store appends arrivals, so only the prefix that keeps its relative order can stay.
        const auto place = std::ranges::find(retained, authored.coord);
        const bool arrived = place == retained.end();
        retained = retained.subspan(arrived ? retained.size() : static_cast<std::size_t>(place - retained.begin()) + 1);
        const auto* old = tiles::find_region(base, authored.coord);
        const auto body = store_region(authored);
        if (arrived || !old || !tiles::same_region_rows(*old, body))
            rows.add_loaded(body, arrived);
    }
    for (const auto entry : tiles::regions_of(base)) {
        if (!requested.contains(tiles::tile_key(tiles::region_kind, entry.coord())))
            rows.add_state(entry.coord(), KHAOZ_TILES_REGION_GONE);
    }
}

} // namespace khaoz::test
