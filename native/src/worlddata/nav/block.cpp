#include "block.hpp"
#include "block_walk.hpp"
#include "nav_retirement.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

template <class T> std::size_t bytes_of(const std::vector<T>& rows) noexcept { return rows.capacity() * sizeof(T); }

std::vector<uint64_t> packed(std::span<const uint8_t> flags) {
    std::vector<uint64_t> bits;
    for (const auto flag : flags)
        if (flag != 0) {
            bits.resize((flags.size() + 63) / 64);
            break;
        }
    for (std::size_t i = 0; i < flags.size() && !bits.empty(); ++i)
        bits[i / 64] |= uint64_t{flags[i]} << (i % 64);
    return bits;
}

/// The planes that a question without these areas reads, always with the one of every view.
constexpr uint64_t views_of(uint32_t areas) noexcept { return areas == 0 ? 0 : uint64_t{1} << every_view | areas; }

bool set(const std::vector<uint64_t>& bits, std::size_t i) noexcept {
    return !bits.empty() && (bits[i / 64] >> (i % 64) & 1u) != 0;
}

} // namespace

surface_columns::surface_columns(const column_facts& facts) {
    heights_.reserve(facts.surfaces.size());
    std::vector<uint8_t> covered(facts.surfaces.size());
    std::size_t covers = 0;
    for (std::size_t i = 0; i < facts.surfaces.size(); ++i) {
        const auto& surface = facts.surfaces[i];
        heights_.push_back(surface.height);
        covered[i] =
            static_cast<uint8_t>(surface.areas != 0 || surface.headroom != std::numeric_limits<float>::infinity());
        covers += covered[i];
    }
    covered_ = row_marks(covered);
    covers_.reserve(covers);
    for (std::size_t i = 0; i < facts.surfaces.size(); ++i)
        if (covered[i] != 0)
            covers_.push_back({facts.surfaces[i].headroom, facts.surfaces[i].areas});
    if (std::ranges::all_of(facts.counts, [](uint8_t count) { return count == 1; }))
        return;
    rows_.resize(block_side);
    offsets_.resize(std::size_t{block_side} * (block_side + 1));
    uint32_t total = 0;
    for (std::size_t z = 0; z < block_side; ++z) {
        rows_[z] = total;
        uint16_t offset = 0;
        for (std::size_t x = 0; x < block_side; ++x) {
            offset = static_cast<uint16_t>(offset + facts.counts[z * block_side + x]);
            offsets_[z * (block_side + 1) + x + 1] = offset;
        }
        total += offset;
    }
}

khaoz_nav_surface surface_columns::covered(uint32_t surface) const noexcept {
    const auto [headroom, areas] = covers_[covered_.number(surface)];
    return {heights_[surface], headroom, areas};
}

std::size_t surface_columns::storage_bytes() const noexcept {
    return sizeof(*this) + bytes_of(rows_) + bytes_of(offsets_) + bytes_of(heights_) + covered_.storage_bytes() +
           bytes_of(covers_);
}

block_body::block_body(const body_facts& facts, const std::shared_ptr<const surface_columns>& ground)
    : own_(facts.own),
      columns_(own_ == own_columns::none ? ground : std::make_shared<const surface_columns>(facts.columns)) {
    const auto surfaces = facts.stands.size();
    std::vector<uint8_t> closed(surfaces), noted(surfaces);
    std::vector<uint32_t> stands;
    stands.reserve(facts.steps.size());
    steps_.resize(surfaces);
    resting_.assign(surfaces, std::numeric_limits<float>::quiet_NaN());
    uint32_t first = 0;
    for (uint32_t surface = 0; surface < surfaces; ++surface) {
        if (facts.stands[surface] == 0) {
            closed[surface] = 1;
            continue;
        }
        const auto stand = stands.size();
        stands.push_back(surface);
        steps_[surface] = facts.steps[stand];
        resting_[surface] = facts.resting[stand];
        if (const auto ways = facts.noted[stand]; ways != 0) {
            noted[surface] = 1;
            notes_.push_back(first << 8u | ways);
            first += static_cast<uint32_t>(std::popcount(ways));
        }
    }
    notes_.shrink_to_fit();
    closed_ = row_marks(closed);
    noted_ = row_marks(noted);
    note_ranks_ = facts.notes;
    add_links(facts);
    add_refusals(facts, stands);
    areas_ = connect_stands(*this);
    if (areas_.count <= 1)
        areas_.labels = std::vector<uint8_t>{};
    spreads_ = spread_rests(*this);
    if (!facts.descents.ways.empty())
        descents_ = std::make_unique<const descent_facts>(facts.descents);
}

void block_body::add_links(const body_facts& facts) {
    if (facts.links.empty())
        return;
    std::vector<uint8_t> linked(facts.stands.size());
    links_.reserve(facts.links.size());
    uint32_t stand = 0;
    std::size_t next = 0;
    for (std::size_t surface = 0; surface < facts.stands.size(); ++surface) {
        if (facts.stands[surface] == 0)
            continue;
        if (next < facts.links.size() && facts.links[next].stand == stand) {
            linked[surface] = 1;
            first_links_.push_back(static_cast<uint32_t>(next));
        }
        for (; next < facts.links.size() && facts.links[next].stand == stand; ++next) {
            const auto& link = facts.links[next];
            links_.push_back(
                {link.landing, link.price, link.areas, link.dx, link.dz, link.rank, link.kind, link.terrain});
        }
        ++stand;
    }
    first_links_.push_back(static_cast<uint32_t>(links_.size()));
    first_links_.shrink_to_fit();
    linked_ = row_marks(linked);
}

void block_body::add_refusals(const body_facts& facts, std::span<const uint32_t> surfaces) {
    refusals_.reserve(facts.refusals.size());
    for (const auto& plane : facts.refusals) {
        std::vector<uint8_t> cells(facts.stands.size()), steps(facts.stands.size());
        bool stepped = false;
        for (std::size_t stand = 0; stand < surfaces.size(); ++stand) {
            cells[surfaces[stand]] = plane.cells[stand];
            steps[surfaces[stand]] = plane.steps[stand];
            stepped |= plane.steps[stand] != 0;
        }
        if (!stepped)
            steps = std::vector<uint8_t>{};
        refusals_.push_back({uint64_t{1} << plane.view, packed(cells), packed(plane.links), std::move(steps)});
    }
}

unsigned block_body::stand_count(int x, int z) const noexcept {
    const auto [first, count] = columns_->column(x, z);
    if (!closed_.any())
        return count;
    unsigned stands = 0;
    for (uint32_t i = 0; i < count; ++i)
        stands += static_cast<unsigned>(!closed_.at(first + i));
    return stands;
}

uint8_t block_body::same_layer(uint32_t surface, stand_place at, std::size_t to) const noexcept {
    if (noted_.at(surface)) {
        const auto note = notes_[noted_.number(surface)];
        const auto noted = note & 0xffu;
        if ((noted >> to & 1u) != 0)
            return note_ranks_[(note >> 8u) + static_cast<unsigned>(std::popcount(noted & ((1u << to) - 1)))];
    }
    const int nx = at.x + directions[to].x;
    const int nz = at.z + directions[to].z;
    if (!in_block(nx, nz))
        return at.rank;
    return unnoted_rank(at.rank, true, stand_count(nx, nz));
}

near_stand nearest_stand(const block_body& body, direction column, float height) noexcept {
    near_stand nearest;
    uint8_t rank = 0;
    const auto [first, count] = body.columns().column(column.x, column.z);
    for (uint32_t surface = first; surface < first + count; ++surface) {
        if (!body.stands(surface))
            continue;
        const float resting = body.resting(surface);
        if (const float distance = std::abs(height - resting); distance < nearest.distance)
            nearest = {rank, resting, distance};
        ++rank;
    }
    return nearest;
}

std::span<const block_link> block_body::links_from(uint32_t surface) const noexcept {
    const auto row = linked_.number(surface);
    return std::span(links_).subspan(first_links_[row], first_links_[row + 1] - first_links_[row]);
}

bool block_body::refuses(uint32_t areas) const noexcept {
    return std::ranges::any_of(refusals_, [&](const auto& plane) { return (plane.view & views_of(areas)) != 0; });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The surface comes first, as in every other question.
refused_bits block_body::refused(uint32_t surface, uint32_t areas) const noexcept {
    refused_bits result;
    const auto views = views_of(areas);
    for (const auto& plane : refusals_)
        if ((plane.view & views) != 0) {
            result.cell |= set(plane.cells, surface);
            result.exits |= plane.steps.empty() ? uint8_t{0} : plane.steps[surface];
        }
    return result;
}

bool block_body::refuses_link(const block_link& link, uint32_t areas) const noexcept {
    const auto views = views_of(areas);
    const auto index = static_cast<std::size_t>(&link - links_.data());
    for (const auto& plane : refusals_)
        if ((plane.view & views) != 0 && set(plane.links, index))
            return true;
    return false;
}

const descent_way& block_body::way_of(const block_link& link) const noexcept {
    const auto before = std::span(links_).first(static_cast<std::size_t>(&link - links_.data()));
    return descents_->ways[static_cast<std::size_t>(std::ranges::count_if(before, &block_link::descends))];
}

std::size_t block_body::storage_bytes() const noexcept {
    std::size_t bytes = sizeof(*this) + closed_.storage_bytes() + noted_.storage_bytes() + linked_.storage_bytes() +
                        bytes_of(steps_) + bytes_of(resting_) + bytes_of(spreads_) + bytes_of(notes_) +
                        bytes_of(note_ranks_) + bytes_of(first_links_) + bytes_of(links_) + bytes_of(refusals_) +
                        bytes_of(areas_.labels) + bytes_of(areas_.sizes) + bytes_of(areas_.outer) +
                        bytes_of(areas_.landings);
    for (const auto& plane : refusals_)
        bytes += bytes_of(plane.cells) + bytes_of(plane.links) + bytes_of(plane.steps);
    if (descents_)
        bytes += sizeof(descent_facts) + bytes_of(descents_->points) + bytes_of(descents_->corners) +
                 bytes_of(descents_->faces) + bytes_of(descents_->rounds) + bytes_of(descents_->ways) +
                 bytes_of(descents_->uses) + bytes_of(descents_->fringe);
    return own_ == own_columns::none ? bytes : bytes + columns_->storage_bytes();
}

block::block(const block_facts& facts, block_place place, const digest256& digest,
             std::shared_ptr<const block_source> source)
    : place_(place), digest_(digest), source_(std::move(source)),
      ground_(std::make_shared<const surface_columns>(facts.ground)), water_(facts.water) {
    bodies_.reserve(facts.bodies.size());
    for (const auto& body : facts.bodies)
        bodies_.emplace_back(body, ground_);
}

std::size_t block::storage_bytes() const noexcept {
    std::size_t bytes = sizeof(*this) + ground_->storage_bytes() + bytes_of(water_);
    for (const auto& body : bodies_)
        bytes += body.storage_bytes();
    return bytes;
}

std::size_t block_source::storage_bytes() const noexcept {
    std::size_t bytes = sizeof(*this) + bytes_of(bodies) + bytes_of(trials) + bytes_of(names) + bytes_of(relied);
    for (const auto& body : names) {
        bytes += bytes_of(body.owners);
        for (const auto& owner : body.owners)
            bytes += owner.world.capacity() + owner.local.capacity();
    }
    return bytes;
}

std::vector<std::shared_ptr<const block>> make_blocks(const square_facts& facts, uint32_t chosen) {
    const auto source = std::make_shared<const block_source>(
        block_source{facts.hash, facts.frame, facts.rules, facts.bodies, facts.trials, facts.names, facts.relied});
    std::vector<std::shared_ptr<const block>> blocks;
    for (std::size_t i = 0; i < facts.blocks.size(); ++i)
        if ((chosen >> i & 1u) != 0)
            blocks.push_back(retire_nav(new block(facts.blocks[i], facts.place(i), facts.digests[i], source),
                                        block_retirement_scope::current));
    return blocks;
}

} // namespace khaoz::worlddata::nav
