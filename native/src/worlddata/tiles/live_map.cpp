#include "live_map.hpp"

#include <algorithm>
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

void live_map::set_regions(std::span<const live_map_change> changes) {
    if (changes.empty())
        return;
    auto prepared = prepare(changes);
    if (!exchange(prepared, {}))
        throw std::logic_error("Another writer changed the live collision map");
}

live_map::prepared_regions live_map::prepare(std::span<const live_map_change> changes) {
    prepared_regions prepared;
    prepared.before_ = revision_;
    prepared.after_ = ++next_revision_;
    if (changes.empty())
        return prepared;
    region_table staged;
    staged.reserve(changes.size());
    for (const auto& [region, block] : changes) {
        check_block(block);
        staged.insert_or_assign(region, block);
    }

    prepared.changes_.reserve(staged.size());
    std::size_t capacity = regions_.size();
    while (!staged.empty()) {
        auto staged_node = staged.extract(staged.begin());
        const auto region = staged_node.key();
        if (regions_.contains(region))
            prepared.changes_.push_back({region, std::move(staged_node.mapped()), {}});
        else if (staged_node.mapped()) {
            prepared.changes_.push_back({region, {}, std::move(staged_node)});
            ++capacity;
        }
    }
    const auto buckets = regions_.bucket_count();
    // The libstdc++ of older systems already grows when the last bucket fills.
    if (capacity != 0 && capacity >= buckets) {
        const std::unique_lock hold(mutex_);
        regions_.reserve(std::max(capacity + 1, std::size_t{2} * buckets));
    }
    return prepared;
}

bool live_map::exchange(prepared_regions& prepared, std::span<live_flag_change> flags) {
    const std::unique_lock hold(mutex_);
    if (revision_ != prepared.before_)
        return false;
    for (auto& [region, replacement, node] : prepared.changes_) {
        if (replacement)
            replacement.swap(regions_.find(region)->second);
        else if (node)
            regions_.insert(std::move(node));
        else
            node = regions_.extract(region);
    }
    for (auto& [flag, value] : flags) {
        const auto before = read_live_flag(*flag);
        write_live_flag(*flag, value);
        value = before;
    }
    revision_ = prepared.after_;
    std::swap(prepared.before_, prepared.after_);
    return true;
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
