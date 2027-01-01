#include "path_world.hpp"
#include "nav_retirement.hpp"
#include "piece_refusal.hpp"
#include "relied_blocks.hpp"
#include "square_file.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

constexpr uint32_t no_block = std::numeric_limits<uint32_t>::max();
constexpr int32_t farthest_column = farthest_square * square_side;

[[noreturn]] void refuse_block(uint32_t reason, block_place place) {
    refuse_piece(reason, {KHAOZ_NAV_PIECE_BLOCKS, 0, static_cast<int32_t>(static_cast<uint32_t>(place.x) * block_side),
                          static_cast<int32_t>(static_cast<uint32_t>(place.z) * block_side)});
}

bool same_frame(const column_frame& a, const column_frame& b) noexcept {
    using bits = std::array<uint32_t, sizeof(column_frame) / sizeof(uint32_t)>;
    return std::bit_cast<bits>(a) == std::bit_cast<bits>(b);
}

struct edge_axis {
    float low, high, origin, cell_size;
};

struct column_run {
    int32_t first, count;
};

// The grid begins at the edge, as that of a whole map does, so the edge has to lie between two columns.
column_run columns_along(const edge_axis& axis) {
    const auto count = [&](float from, float to) { return (static_cast<double>(to) - from) / axis.cell_size; };
    const double first = std::round(count(axis.origin, axis.low));
    const double columns = std::ceil(count(axis.low, axis.high));
    if (!(columns > 0.0 && first >= -farthest_column && first + columns <= farthest_column) ||
        axis.low - static_cast<float>(first) * axis.cell_size != axis.origin)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {KHAOZ_NAV_PIECE_HEAD});
    return {static_cast<int32_t>(first), static_cast<int32_t>(columns)};
}

void check_squares(std::span<const block_place> squares) {
    const auto in_format = [](int32_t at) { return at >= -farthest_square && at < farthest_square; };
    for (std::size_t i = 0; i < squares.size(); ++i) {
        const auto [x, z] = squares[i];
        if (!in_format(x) || !in_format(z))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_SQUARE, {KHAOZ_NAV_PIECE_HEAD});
        if (i != 0 && !(squares[i - 1] < squares[i]))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, {KHAOZ_NAV_PIECE_HEAD, 0, x * square_side, z * square_side});
    }
}

auto square_order(block_place place) noexcept { return std::pair(square_of(place), place); }

bool leads_into(const joined_block& block, std::span<const block_place> changed) noexcept {
    return std::ranges::any_of(block.leads_to,
                               [&](block_place place) { return std::ranges::binary_search(changed, place); });
}

} // namespace

std::shared_ptr<const path_world> path_world::create(world_identity identity, std::weak_ptr<nav_retirement> queue) {
    const auto& [cell_size, origin_x, origin_z, edge] = identity.frame;
    const std::array numbers{cell_size, origin_x, origin_z, edge.min_x, edge.min_z, edge.max_x, edge.max_z};
    if (!std::ranges::all_of(numbers, [](float number) { return std::isfinite(number); }) || !(cell_size > 0.0F))
        refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {KHAOZ_NAV_PIECE_HEAD});
    if (identity.bodies.empty() || identity.bodies.size() > square_bodies_limit)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_BODY, {KHAOZ_NAV_PIECE_HEAD});
    for (uint32_t i = 0; i < identity.bodies.size(); ++i)
        if (low_piece_body(identity.bodies[i].numbers))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_LOW_BODY, {KHAOZ_NAV_PIECE_HEAD, i});
    check_squares(identity.squares);
    const auto x = columns_along({edge.min_x, edge.max_x, origin_x, cell_size});
    const auto z = columns_along({edge.min_z, edge.max_z, origin_z, cell_size});
    const auto world = retire_nav(new path_world, [queue = std::move(queue)] { return queue.lock(); });
    auto& grid = world->grid_.grid;
    grid.width = x.count;
    grid.height = z.count;
    grid.cell_size = cell_size;
    grid.origin_x = edge.min_x;
    grid.origin_z = edge.min_z;
    grid.cell_yaw_cosine = 1.0F;
    grid.box_yaw_cosine = 1.0;
    world->extent_ = {edge.min_x, edge.min_z, edge.max_x, edge.max_z, cell_size};
    world->first_ = {x.first, z.first};
    world->rim_reach_ = 1 + footprint_reach(identity.bodies, cell_size).value_or(body_reach{}).stand / block_side;
    world->identity_ = std::make_shared<const world_identity>(std::move(identity));
    world->index_blocks();
    return world;
}

std::shared_ptr<const path_world> path_world::with(std::span<const std::shared_ptr<const block>> put,
                                                   std::span<const block_place> remove,
                                                   std::weak_ptr<nav_retirement> queue) const {
    const auto edited_world = retire_nav(new path_world, [queue = std::move(queue)] { return queue.lock(); });
    edited_world->identity_ = identity_;
    edited_world->grid_ = grid_;
    edited_world->extent_ = extent_;
    edited_world->first_ = first_;
    edited_world->rim_reach_ = rim_reach_;
    edited_world->generation_ = generation_ + 1;

    std::vector<block_place> edited(remove.begin(), remove.end());
    edited.reserve(edited.size() + put.size());
    for (const auto& added : put)
        edited.push_back(added->place());
    std::ranges::sort(edited);
    if (const auto twice = std::ranges::adjacent_find(edited); twice != edited.end())
        refuse_block(KHAOZ_NAV_PIECE_REASON_ORDER, *twice);
    for (const auto place : remove)
        if (!stored(place))
            refuse_block(KHAOZ_NAV_PIECE_REASON_REACH, place);

    edited_world->blocks_.reserve(blocks_.size() - remove.size() + put.size());
    for (const auto& row : blocks_)
        if (!std::ranges::binary_search(edited, row.place))
            edited_world->blocks_.push_back(
                {row.place, row.facts->bodies().data(), row.facts, row.joined, row.since, row.rim});
    for (const auto& added : put) {
        const auto place = added->place();
        const auto* old = stored(place);
        if (old && old->facts->source().hash == added->source().hash) {
            edited_world->blocks_.push_back(
                {place, old->facts->bodies().data(), old->facts, old->joined, old->since, old->rim});
        } else {
            check_block(*added);
            edited_world->blocks_.push_back({place, added->bodies().data(), added, nullptr, edited_world->generation_});
        }
    }
    std::ranges::sort(edited_world->blocks_, {}, [](const loaded_block& row) { return square_order(row.place); });
    edited_world->index_blocks();
    edited_world->check_revisions();

    std::vector<block_place> changed(remove.begin(), remove.end());
    for (const auto& row : edited_world->blocks_) {
        const auto* old = find(row.place);
        if (row.bodies ? !old || old->facts != row.facts : old != nullptr)
            changed.push_back(row.place);
    }
    std::ranges::sort(changed);
    edited_world->find_rim(changed);
    for (auto& row : edited_world->blocks_) {
        if (!row.bodies)
            row.joined.reset();
        else if (!row.joined || leads_into(*row.joined, changed))
            row.joined = std::make_shared<const joined_block>(join_block(*edited_world, *row.facts));
    }
    return edited_world;
}

uint8_t path_world::rim_of(block_place place) const noexcept {
    const auto sign = [](int distance) { return static_cast<int>(distance > 0) - static_cast<int>(distance < 0); };
    unsigned rim = 0;
    for (int z = -rim_reach_; z <= rim_reach_; ++z)
        for (int x = -rim_reach_; x <= rim_reach_; ++x)
            if (const block_place beside{place.x + x, place.z + z}; beside != place && !find(beside) && exists(beside))
                rim |= 1U << direction_to({sign(x), sign(z)});
    return static_cast<uint8_t>(rim);
}

void path_world::find_rim(std::span<const block_place> changed) {
    std::vector<block_place> around;
    for (const auto [x, z] : changed)
        for (int dz = -rim_reach_; dz <= rim_reach_; ++dz)
            for (int dx = -rim_reach_; dx <= rim_reach_; ++dx)
                around.push_back({x + dx, z + dz});
    std::ranges::sort(around);
    const auto twice = std::ranges::unique(around);
    around.erase(twice.begin(), twice.end());
    for (const auto place : around)
        if (const auto* row = stored(place))
            blocks_[static_cast<std::size_t>(row - blocks_.data())].rim = rim_of(place);
    has_rim_ = std::ranges::any_of(blocks_, [](const loaded_block& row) { return row.bodies && row.rim != 0; });
}

void path_world::check_block(const block& added) const {
    const auto place = added.place();
    const auto& source = added.source();
    if (!same_frame(source.frame, identity_->frame))
        refuse_block(KHAOZ_NAV_PIECE_REASON_FRAME, place);
    if (source.rules != identity_->rules)
        refuse_block(KHAOZ_NAV_PIECE_REASON_RULES, place);
    if (!std::ranges::equal(source.bodies, identity_->bodies, [](const body_identity& a, const body_identity& b) {
            return same_numbers(a.numbers, b.numbers) && a.source == b.source;
        }))
        refuse_block(KHAOZ_NAV_PIECE_REASON_BODY, place);
    if (!std::ranges::binary_search(identity_->squares, square_of(place)))
        refuse_block(KHAOZ_NAV_PIECE_REASON_SQUARE, place);
    const auto inside = [](int column, int32_t first, int32_t count) {
        return column >= first && column < first + count;
    };
    const auto middles = centers();
    std::array<bool, block_side> across{}, along{};
    for (int i = 0; i < block_side; ++i) {
        const int x = place.x * block_side + i;
        const int z = place.z * block_side + i;
        const auto at = static_cast<std::size_t>(i);
        across[at] = inside(x, first_.x, grid_.grid.width);
        along[at] = inside(z, first_.z, grid_.grid.height);
        // A search never leaves the column of a point for the one that its centre rounds into.
        const auto middle = middles.at(x, z);
        const auto cell = grid_.unbounded_cell_of(middle.x, middle.z);
        if (!cell || (across[at] && cell->x + first_.x != x) || (along[at] && cell->z + first_.z != z))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {KHAOZ_NAV_PIECE_BLOCKS, 0, x, z});
    }
    const auto is_true = [](bool value) { return value; };
    if (std::ranges::all_of(across, is_true) && std::ranges::all_of(along, is_true))
        return;
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x)
            if (!(across[static_cast<std::size_t>(x)] && along[static_cast<std::size_t>(z)]) &&
                std::ranges::any_of(added.bodies(),
                                    [&](const block_body& body) { return body.columns().column(x, z).count != 0; }))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME,
                             {KHAOZ_NAV_PIECE_BLOCKS, 0, place.x * block_side + x, place.z * block_side + z});
}

void path_world::index_blocks() {
    const auto slots = std::bit_ceil(std::max<std::size_t>(blocks_.size() * 2, 2));
    shift_ = static_cast<unsigned>(64 - std::countr_zero(slots));
    table_.assign(slots, no_block);
    for (uint32_t i = 0; i < blocks_.size(); ++i) {
        auto slot = first_slot(blocks_[i].place);
        while (table_[slot] != no_block)
            slot = (slot + 1) & (slots - 1);
        table_[slot] = i;
    }
}

std::size_t path_world::first_slot(block_place place) const noexcept {
    const auto key = uint64_t{static_cast<uint32_t>(place.x)} << 32u | static_cast<uint32_t>(place.z);
    return static_cast<std::size_t>(key * 0x9e3779b97f4a7c15u >> shift_);
}

const loaded_block* path_world::find(block_place place) const noexcept {
    const auto* row = stored(place);
    return row && row->bodies ? row : nullptr;
}

const loaded_block* path_world::stored(block_place place) const noexcept {
    for (auto slot = first_slot(place);; slot = (slot + 1) & (table_.size() - 1)) {
        const auto index = table_[slot];
        if (index == no_block)
            return nullptr;
        if (blocks_[index].place == place)
            return &blocks_[index];
    }
}

bool path_world::exists(block_place place) const noexcept {
    const auto reaches = [](int32_t block, int32_t first, int32_t count) {
        const auto column = int64_t{block} * block_side;
        return column + block_side > first && column < int64_t{first} + count;
    };
    return reaches(place.x, first_.x, grid_.grid.width) && reaches(place.z, first_.z, grid_.grid.height) &&
           std::ranges::binary_search(identity_->squares, square_of(place));
}

std::optional<direction> path_world::column_of(float x, float z) const noexcept {
    const auto cell = grid_.cell_of(x, z);
    return cell ? std::optional(direction{cell->x + first_.x, cell->z + first_.z}) : std::nullopt;
}

goal_box path_world::region(khaoz_nav_vector anchor, float extent) const noexcept {
    const auto [x0, x1, z0, z1] = goal_bounds(grid_, anchor, extent);
    return {x0 + first_.x, x1 + first_.x, z0 + first_.z, z1 + first_.z};
}

std::size_t path_world::storage_bytes() const noexcept {
    return sizeof(*this) + blocks_.capacity() * sizeof(loaded_block) + table_.capacity() * sizeof(uint32_t);
}

} // namespace khaoz::worlddata::nav
