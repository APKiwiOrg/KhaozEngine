#include "exclusions.hpp"
#include "column_interest.hpp"
#include "footprint.hpp"

#include <bit>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

constexpr uint64_t intrinsic = uint64_t{1} << 32u;

bool allows(const map& owner, khaoz_nav_vector from, khaoz_nav_vector to, uint32_t areas) noexcept {
    return footprint_allows(owner, {from, to}, areas, footprint_rule::exclusions);
}

uint8_t refused_exits(const map& owner, uint32_t areas, const layer& grid, const cell_state& cell, direction at,
                      khaoz_nav_vector from, uint8_t intrinsic_exits) noexcept {
    uint8_t refused = 0;
    unsigned exits = cell.exits & ~static_cast<unsigned>(intrinsic_exits);
    while (exits) {
        const auto bit = static_cast<std::size_t>(std::countr_zero(exits));
        const auto [dx, dz] = directions[bit];
        if (!allows(owner, from, grid.feet(at.x + dx, at.z + dz), areas))
            refused |= static_cast<uint8_t>(1u << bit);
        exits &= exits - 1;
    }
    return refused;
}

const refusal_page* intrinsic_page(const page& source) noexcept {
    for (auto* item = source.exclusions.load(std::memory_order_acquire); item; item = item->next)
        if (item->mask == intrinsic)
            return item;
    return nullptr;
}

bool link_allows(const map& owner, const khaoz_nav_link& link, uint32_t areas,
                 const column_interest& interest) noexcept {
    const auto from = owner.layers[static_cast<std::size_t>(link.from_layer)].feet(link.from_x, link.from_z);
    const auto to = owner.layers[static_cast<std::size_t>(link.to_layer)].feet(link.to_x, link.to_z);
    const auto allowed = [&](khaoz_nav_segment segment) {
        return !interest.may_refuse(segment, owner.body.radius) || allows(owner, segment.from, segment.to, areas);
    };
    if (!link.terrain)
        return allowed({from, to});
    return (link.areas & areas) == 0 && allowed({from, from}) && allowed({to, to});
}

std::unique_ptr<refusal_page> compute_page(const map& owner, const layer& grid, const page& source, direction first,
                                           uint64_t mask, const column_interest& columns,
                                           const layer_interest& interest) {
    const auto areas = static_cast<uint32_t>(mask);
    const auto* base = areas ? intrinsic_page(source) : nullptr;
    std::unique_ptr<refusal_page> refused;
    auto payload = [&]() -> refusal_page& {
        if (!refused) {
            refused = std::make_unique<refusal_page>();
            refused->mask = mask;
        }
        return *refused;
    };
    for (int dz = 0; dz < page_side && dz < grid.grid.height - first.z; ++dz)
        for (int dx = 0; dx < page_side && dx < grid.grid.width - first.x; ++dx) {
            const auto at = page::offset(dx, dz);
            const auto& cell = source.cells[at];
            if (!cell.accepted)
                continue;
            const int x = first.x + dx;
            const int z = first.z + dz;
            if (!interest.may_refuse({x, z}))
                continue;
            const auto from = grid.feet(x, z, cell);
            if (!(base && base->cells[at]) && !allows(owner, from, from, areas))
                payload().cells.set(at);
            if (const auto exits =
                    refused_exits(owner, areas, grid, cell, {x, z}, from, base ? base->exits[at] : uint8_t{0}))
                payload().exits[at] = exits;
        }
    for (std::size_t i = 0; i < source.links.size(); ++i) {
        if ((base && base->refuses_link(i)) || link_allows(owner, source.links[i], areas, columns))
            continue;
        auto& bits = payload().links;
        if (bits.empty())
            bits.resize((source.links.size() - 1) / 64 + 1);
        bits[i / 64] |= uint64_t{1} << (i % 64);
    }
    return refused;
}

void publish(const page& source, refusal_page& refused) noexcept {
    auto& head = source.exclusions;
    auto* current = head.load(std::memory_order_acquire);
    do {
        refused.next = current;
    } while (!head.compare_exchange_weak(current, &refused, std::memory_order_acq_rel, std::memory_order_acquire));
}

} // namespace

void exclusion_cache::prepare(const map& owner, uint32_t areas) {
    if (!areas)
        return;
    prepare_plane(owner, 32);
    for (uint32_t bits = areas & owner.known_areas; bits; bits &= bits - 1)
        prepare_plane(owner, static_cast<unsigned>(std::countr_zero(bits)));
}

void exclusion_cache::prepare_plane(const map& owner, unsigned bit) {
    auto& target = planes_[bit];
    std::call_once(target.ready, [&] {
        std::vector<std::pair<const page*, std::unique_ptr<refusal_page>>> pending;
        const auto mask = uint64_t{1} << bit;
        const column_interest columns(owner.columns, static_cast<uint32_t>(mask));
        for (const auto& grid : owner.layers) {
            const layer_interest interest(columns, grid, owner.columns, owner.body.radius);
            for (std::size_t i = 0; i < grid.pages.size(); ++i) {
                const auto* source = grid.pages[i].get();
                if (!source)
                    continue;
                const auto x = static_cast<int>((i % grid.page_width) * page_side);
                const auto z = static_cast<int>((i / grid.page_width) * page_side);
                if (auto refused = compute_page(owner, grid, *source, {x, z}, mask, columns, interest))
                    pending.emplace_back(source, std::move(refused));
            }
        }
        target.pages.reserve(pending.size());
        for (auto& [source, refused] : pending) {
            publish(*source, *refused);
            target.pages.push_back(std::move(refused));
        }
    });
}

bool refusal_page::refuses_link(std::size_t link_index) const noexcept {
    return link_index / 64 < links.size() && (links[link_index / 64] & (uint64_t{1} << (link_index % 64))) != 0;
}

refused_bits page_exclusions::at(std::size_t offset) const noexcept {
    refused_bits result;
    for (auto* item = first; item; item = item->next)
        if (item->mask & mask) {
            result.cell |= item->cells[offset];
            result.exits |= item->exits[offset];
        }
    return result;
}

bool page_exclusions::refuses_link(std::size_t link_index) const noexcept {
    for (auto* item = first; item; item = item->next)
        if ((item->mask & mask) && item->refuses_link(link_index))
            return true;
    return false;
}

page_exclusions view::refusals_at(const page& source) const noexcept {
    if (!areas)
        return {};
    return {source.exclusions.load(std::memory_order_acquire), intrinsic | areas};
}

refused_bits view::refused(const page& source, std::size_t offset) const noexcept {
    return refusals_at(source).at(offset);
}

bool view::refuses_link(const page& source, std::size_t link_index) const noexcept {
    return refusals_at(source).refuses_link(link_index);
}

} // namespace khaoz::worlddata::nav
