#include "membership_chain.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::map {

membership_chain_demand_result membership_chain_cells(const map_effective_view& view, const boundary_chain& chain,
                                                      std::span<const chain_vertex> vertices) noexcept {
    membership_chain_demand result;
    if (!chain.source_patch)
        return result;
    const auto* read = view.read(*chain.source_patch);
    if (read == nullptr || read->status != surface_patch_status::present || read->payload == nullptr)
        return membership_prepare_failure{membership_prepare_status::invalid, {}};
    result.read = static_cast<std::size_t>(read - view.reads.data());
    const auto& patch = read->payload->data();
    const auto& rect = patch.rectangle;
    const auto origin_x = signed_product(patch.key.slot_x, slot_cells_per_side);
    const auto origin_z = signed_product(patch.key.slot_z, slot_cells_per_side);
    const auto low_x = origin_x + int128{rect.min_x}, low_z = origin_z + int128{rect.min_z};
    const auto high_x = low_x + int128{rect.width}, high_z = low_z + int128{rect.depth};
    const auto precision = membership_prepare_failure{membership_prepare_status::not_representable, {}};
    if (!fits_int64(origin_x) || !fits_int64(origin_z) || !fits_int64(high_x) || !fits_int64(high_z))
        return precision;
    for (const auto& vertex : vertices) {
        const auto address = vertex.vertex.address;
        exact_value x, z;
        if (exact_value::make(address.x, address.denominator, x) != exact_status::ok ||
            exact_value::make(address.z, address.denominator, z) != exact_status::ok ||
            x.ceiling() == std::numeric_limits<std::int64_t>::min() ||
            z.ceiling() == std::numeric_limits<std::int64_t>::min())
            return precision;
        const auto x0 = std::max(low_int64(low_x), x.ceiling() - 1);
        const auto z0 = std::max(low_int64(low_z), z.ceiling() - 1);
        const auto x1 = std::min(low_int64(high_x) - 1, x.floor());
        const auto z1 = std::min(low_int64(high_z) - 1, z.floor());
        for (auto row = z0; row <= z1; ++row)
            for (auto column = x0; column <= x1; ++column)
                static_cast<void>(result.cells.add(slot_cell(column, row)));
    }
    return result;
}

bool portal_uses_prism(const cave_portal& portal, std::span<const topology_record* const> records) noexcept {
    return std::ranges::any_of(records, [&](const topology_record* record) {
        const auto* prism = std::get_if<prism_domain>(&record->value);
        return prism != nullptr && (prism->space.id == portal.from_space.id || prism->space.id == portal.to_space.id);
    });
}

} // namespace khaoz::worlddata::map
