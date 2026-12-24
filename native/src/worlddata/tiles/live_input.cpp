#include "live_input.hpp"

#include "catalog_rows.hpp"
#include "common/fp_scope.hpp"
#include "manifest_rows.hpp"
#include "region_rows.hpp"

#include <set>

namespace khaoz::worlddata::tiles {

khaoz_status decode_live(const fp::FpScope&, live_view input, patch_image& result, refusal_detail& refusal) {
    refusal = {};
    patch_image staged;
    if (input.header && !decode_manifest_rows(*input.header, staged.header.emplace()))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (input.catalog_action > block_action::replace ||
        (input.catalog_action == block_action::replace) != input.catalog.has_value())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    staged.catalog_action = input.catalog_action;
    if (input.catalog && !decode_catalog_rows(*input.catalog, staged.catalog.emplace()))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    staged.all_residents = input.all_residents;
    std::set<std::pair<std::int32_t, std::int32_t>> seen;
    staged.regions.reserve(input.regions.size());
    for (const auto& entry : input.regions) {
        if (!seen.emplace(entry.coord.rx, entry.coord.rz).second)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        auto& row = staged.regions.emplace_back();
        row.coord = entry.coord;
        if (!entry.rows) {
            if (entry.canonical || input.all_residents)
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            continue;
        }
        auto& body = row.body.emplace();
        std::uint64_t revision = 0;
        const bool decoded = entry.planes ? decode_shared_region_rows(*entry.rows, *entry.planes, body, revision)
                                          : decode_region_rows(*entry.rows, body, revision);
        if (!decoded || revision != 0 || body.coord != entry.coord)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (entry.canonical) {
            if (entry.canonical->empty() || !canonical_writable(body))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            row.canonical.emplace(*entry.canonical);
        }
    }
    result = std::move(staged);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
