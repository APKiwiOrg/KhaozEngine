#include "live_map.hpp"

#include <bit>
#include <mutex>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::uint32_t region_cells = region_edge * region_edge;

} // namespace

std::size_t live_map::region_hash::operator()(region_coord region) const noexcept {
    const auto x = static_cast<std::uint32_t>(region.rx);
    const auto z = static_cast<std::uint32_t>(region.rz);
    return std::rotl(x * 0x9e3779b9U, 16) ^ (z * 0x85ebca6bU);
}

live_map::live_map(std::int32_t plane_count) : plane_count_(plane_count) {
    if (plane_count < 1)
        throw std::invalid_argument("The collision map must have a plane");
}

std::int32_t live_map::plane_count() const noexcept { return plane_count_; }

void live_map::check_block(const flag_block& flags) const {
    const auto expected = static_cast<std::uint64_t>(plane_count_) * region_cells;
    if (flags && (flags->kind() != KHAOZ_TILES_BLOCK_SHORTS || flags->count() != expected))
        throw std::invalid_argument("The region block does not hold the collision map's planes");
}

void live_map::apply(region_coord region, const flag_block& flags) {
    if (flags)
        regions_.insert_or_assign(region, flags);
    else
        regions_.erase(region);
}

void live_map::set_regions(std::span<const live_map_change> changes) {
    if (changes.empty())
        return;
    if (changes.size() == 1) {
        const auto& [region, block] = changes.front();
        check_block(block);
        const std::unique_lock hold(mutex_);
        apply(region, block);
        return;
    }

    region_table staged;
    staged.reserve(changes.size());
    for (const auto& [region, block] : changes) {
        check_block(block);
        staged.insert_or_assign(region, block);
    }

    const std::unique_lock hold(mutex_);
    auto final_size = regions_.size();
    for (const auto& [region, block] : staged) {
        const bool stored = regions_.contains(region);
        final_size += static_cast<std::size_t>(block && !stored);
        final_size -= static_cast<std::size_t>(!block && stored);
    }
    if (final_size != 0 && (regions_.empty() || final_size > regions_.bucket_count()))
        regions_.reserve(final_size);

    // Remove first so moving the prepared nodes cannot trigger a rehash.
    for (const auto& [region, block] : staged)
        if (!block)
            regions_.erase(region);
    while (!staged.empty()) {
        auto row = staged.extract(staged.begin());
        if (row.mapped()) {
            const auto found = regions_.find(row.key());
            if (found == regions_.end())
                regions_.insert(std::move(row));
            else
                found->second = std::move(row.mapped());
        }
    }
}

void live_map::wait_for_readers() const { const std::unique_lock hold(mutex_); }

const std::uint16_t* live_map::flags(region_coord region) const noexcept {
    const auto found = regions_.find(region);
    return found == regions_.end() ? nullptr : static_cast<const std::uint16_t*>(found->second->data());
}

std::uint16_t* live_map::writable(region_coord region) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast): The block header is shared and its flags remain writable.
    return const_cast<std::uint16_t*>(flags(region));
}

live_map::reading::reading(const live_map& map) : map_(&map), hold_(map.mutex_) {}

std::int32_t live_map::reading::plane_count() const noexcept { return map_->plane_count(); }

const std::uint16_t* live_map::reading::flags(region_coord region) const noexcept { return map_->flags(region); }

} // namespace khaoz::worlddata::tiles
