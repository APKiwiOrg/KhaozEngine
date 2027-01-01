#include "map_cut.hpp"
#include "block_digest.hpp"
#include "block_walk.hpp"
#include "descent_cut.hpp"
#include "exclusions.hpp"
#include "piece_refusal.hpp"
#include "relied_blocks.hpp"
#include "search_bound.hpp"
#include "square_file.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

constexpr uint32_t map_section = KHAOZ_NAV_PIECE_MAP;
constexpr int near_side = block_side + 2;

struct map_axis {
    float map_low, map_high, world_low, world_high;
    int32_t first, count;
};

// A column that the maps end in is only held where the world ends there too.
held_columns held_along(const map_axis& axis, float cell_size) noexcept {
    const auto columns = [&](float to) {
        constexpr double far_away = 1e12;
        return std::clamp((static_cast<double>(to) - axis.map_low) / cell_size, -far_away, far_away);
    };
    const auto whole = std::min(static_cast<int64_t>(std::floor(columns(axis.map_high))), int64_t{axis.count});
    return {axis.first,
            axis.first + whole - 1,
            axis.first + static_cast<int64_t>(std::round(columns(axis.world_low))),
            axis.first + static_cast<int64_t>(std::ceil(columns(axis.world_high))) - 1,
            same_bits(axis.map_low, axis.world_low),
            same_bits(axis.map_high, axis.world_high)};
}

// Adds up the surfaces of a square as its blocks are read, so that a map beyond the limits is refused where it is.
class surface_limits {
  public:
    explicit surface_limits(std::size_t bodies) : own_(bodies) {}
    void add(const block_facts& facts, block_place place) {
        const auto count = [&](std::size_t& total, const column_facts& columns, uint32_t body) {
            total += columns.surfaces.size();
            if (total > square_surfaces_limit)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT,
                             {map_section, body, place.x * block_side, place.z * block_side});
        };
        count(ground_, facts.ground, 0);
        for (uint32_t body = 0; body < own_.size(); ++body)
            count(own_[body], facts.bodies[body].columns, body);
    }

  private:
    std::size_t ground_{};
    std::vector<std::size_t> own_;
};

} // namespace

bool held_columns::in_world(column_range needed) const noexcept {
    return needed.high >= world_first && needed.low <= world_last;
}

std::optional<int64_t> held_columns::missing(column_range needed) const noexcept {
    if (needed.low < first && !to_low_edge)
        return first_needed(needed);
    if (needed.high > last && !to_high_edge)
        return std::min(last + 1, world_last);
    return std::nullopt;
}

int64_t held_columns::first_needed(column_range needed) const noexcept { return std::max(needed.low, world_first); }

std::span<const khaoz_nav_surface> ground_columns::column(int64_t x, int64_t z) const noexcept {
    if (x < 0 || z < 0 || x >= rows.width || z >= rows.height)
        return {};
    const auto i = static_cast<std::size_t>(z) * static_cast<std::size_t>(rows.width) + static_cast<std::size_t>(x);
    const auto end = rows.starts[static_cast<std::size_t>(rows.width) * static_cast<std::size_t>(rows.height)];
    if (rows.starts[i] > rows.starts[i + 1] || rows.starts[i + 1] > end)
        return {};
    return std::span(rows.surfaces, end).subspan(rows.starts[i], rows.starts[i + 1] - rows.starts[i]);
}

/// The cells that one body may stand on in a block and one column around it, from below in each column.
class map_cut::around {
  public:
    struct cell {
        float height;
        int32_t layer;
    };

    around(const map& owner, uint32_t body, block_place place, direction first) {
        starts_.reserve(std::size_t{near_side} * near_side + 1);
        starts_.push_back(0);
        for (int z = -1; z <= block_side; ++z)
            for (int x = -1; x <= block_side; ++x) {
                add_column(owner, first.x + x, first.z + z,
                           {map_section, body, place.x * block_side + x, place.z * block_side + z});
                starts_.push_back(static_cast<uint32_t>(cells_.size()));
            }
    }

    [[nodiscard]] std::span<const cell> column(int x, int z) const noexcept {
        const auto i = static_cast<std::size_t>(z + 1) * near_side + static_cast<std::size_t>(x + 1);
        return std::span(cells_).subspan(starts_[i], starts_[i + 1] - starts_[i]);
    }

    /// The rank of a layer in a column, which counts from the block's first one.
    [[nodiscard]] uint8_t rank(node at_column) const noexcept {
        const auto stands = column(at_column.x, at_column.z);
        const auto at = std::ranges::find(stands, at_column.layer, &cell::layer);
        return at == stands.end() ? no_rank : static_cast<uint8_t>(at - stands.begin());
    }

  private:
    void add_column(const map& owner, int x, int z, piece_position at) {
        const auto first = cells_.size();
        for (std::size_t layer = 0; layer < owner.layers.size(); ++layer) {
            const auto state = owner.layers[layer].cell(x, z);
            if (state.accepted != (state.clearance != 0) || (state.accepted && !std::isfinite(state.surface)))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL, at);
            if (state.accepted)
                cells_.push_back({state.surface, static_cast<int32_t>(layer)});
        }
        const auto stands = std::span(cells_).subspan(first);
        std::ranges::sort(stands, {}, &cell::height);
        if (stands.size() >= no_rank)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at);
        if (std::ranges::adjacent_find(stands, {}, &cell::height) != stands.end())
            refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL, at);
    }

    std::vector<uint32_t> starts_;
    std::vector<cell> cells_;
};

map_cut::map_cut(const ground_columns& ground, std::span<const khaoz_nav_water> water, std::vector<cut_body> bodies,
                 direction first, const world_edge& edge)
    : ground_(ground), water_(water), bodies_(std::move(bodies)), first_(first), edge_(edge) {
    const auto& rows = ground_.rows;
    for (uint32_t i = 0; i < bodies_.size(); ++i) {
        const auto& owner = *bodies_[i].owner;
        const auto& own = owner.columns;
        const auto fits = [&](const layer& grid) {
            const auto& frame = grid.grid;
            return frame.width == rows.width && frame.height == rows.height && same_bits(frame.origin_x, rows.min_x) &&
                   same_bits(frame.origin_z, rows.min_z) && same_bits(frame.cell_size, rows.cell_size);
        };
        if (owner.kind != map_kind::baked || own.width != rows.width || own.height != rows.height ||
            !same_bits(own.min_x, rows.min_x) || !same_bits(own.min_z, rows.min_z) ||
            !same_bits(own.max_x, rows.max_x) || !same_bits(own.max_z, rows.max_z) ||
            !same_bits(own.cell_size, rows.cell_size) || !std::ranges::all_of(owner.layers, fits))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {map_section, i});
    }
    if (rows.min_x < edge.min_x || rows.min_z < edge.min_z || rows.max_x > edge.max_x || rows.max_z > edge.max_z)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {map_section, 0, first.x, first.z});
    along_x_ = held_along({rows.min_x, rows.max_x, edge.min_x, edge.max_x, first.x, rows.width}, rows.cell_size);
    along_z_ = held_along({rows.min_z, rows.max_z, edge.min_z, edge.max_z, first.z, rows.height}, rows.cell_size);
}

direction map_cut::in_map(block_place place, int x, int z) const noexcept {
    const auto along = [](int32_t block, int column, int32_t first) {
        const auto value = int64_t{block} * block_side + column - first;
        return static_cast<int32_t>(std::clamp<int64_t>(value, std::numeric_limits<int32_t>::lowest() / 2,
                                                        std::numeric_limits<int32_t>::max() / 2));
    };
    return {along(place.x, x, first_.x), along(place.z, z, first_.z)};
}

column_facts map_cut::read_ground(block_place place) const {
    column_facts facts;
    facts.counts.reserve(block_columns);
    const auto first = in_map(place, 0, 0);
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const auto column = ground_.column(first.x + x, first.z + z);
            const piece_position at{map_section, 0, place.x * block_side + x, place.z * block_side + z};
            if (column.size() > std::numeric_limits<uint8_t>::max())
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at);
            float below = -std::numeric_limits<float>::infinity();
            for (const auto& surface : column) {
                if (!std::isfinite(surface.height) || !(surface.height > below))
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, at);
                if (!(surface.headroom >= 0.0F))
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, at);
                below = surface.height;
            }
            facts.counts.push_back(static_cast<uint8_t>(column.size()));
            facts.surfaces.insert(facts.surfaces.end(), column.begin(), column.end());
        }
    return facts;
}

std::vector<water_facts> map_cut::read_water(block_place place) const {
    std::vector<water_facts> facts;
    const auto first = in_map(place, 0, 0);
    const auto width = ground_.rows.width;
    const int from = std::max(0, -first.x);
    const int to = std::min(block_side, width - first.x);
    for (int z = 0; z < block_side && from < to; ++z) {
        if (first.z + z < 0 || first.z + z >= ground_.rows.height)
            continue;
        const auto row = static_cast<uint32_t>(first.z + z) * static_cast<uint32_t>(width);
        const auto begin = row + static_cast<uint32_t>(first.x + from);
        const auto end = row + static_cast<uint32_t>(first.x + to);
        for (auto at = std::ranges::lower_bound(water_, begin, {}, &khaoz_nav_water::column);
             at != water_.end() && at->column < end; ++at) {
            const int x = from + static_cast<int>(at->column - begin);
            if (!std::isfinite(at->height))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE,
                             {map_section, 0, place.x * block_side + x, place.z * block_side + z});
            facts.push_back({static_cast<uint16_t>(column_index(x, z)), at->height, at->areas});
        }
    }
    return facts;
}

void map_cut::read_columns(uint32_t body, block_place place, const around& near, const column_facts& ground,
                           body_facts& facts) const {
    const auto first = in_map(place, 0, 0);
    const auto& owner = *bodies_[body].owner;
    column_facts own;
    own.counts.reserve(block_columns);
    std::size_t next = 0;
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const piece_position at{map_section, body, place.x * block_side + x, place.z * block_side + z};
            const auto captured = std::span(ground.surfaces).subspan(next, ground.counts[column_index(x, z)]);
            next += captured.size();
            auto column = owner.columns.column(first.x + x, first.z + z);
            const auto stands = near.column(x, z);
            auto kind = same_columns(column, captured) ? own_columns::none : own_columns::ground;
            const auto marked = facts.stands.size();
            std::size_t stood = 0;
            for (const auto& surface : column) {
                const bool stand = stood < stands.size() && same_bits(surface.height, stands[stood].height);
                stood += static_cast<std::size_t>(stand);
                facts.stands.push_back(static_cast<uint8_t>(stand));
            }
            std::vector<khaoz_nav_surface> heights;
            if (stood != stands.size()) {
                if (kind != own_columns::none)
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL, at);
                kind = own_columns::stands;
                for (const auto& stand : stands)
                    heights.push_back({stand.height, std::numeric_limits<float>::infinity(), 0});
                column = heights;
                facts.stands.resize(marked);
                facts.stands.resize(marked + stands.size(), 1);
            }
            if (kind != own_columns::none) {
                if (facts.own != own_columns::none && facts.own != kind)
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL, at);
                facts.own = kind;
            }
            float below = -std::numeric_limits<float>::infinity();
            for (const auto& surface : column) {
                if (!(surface.height > below))
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, at);
                below = surface.height;
            }
            if (column.size() > std::numeric_limits<uint8_t>::max())
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at);
            own.counts.push_back(static_cast<uint8_t>(column.size()));
            own.surfaces.insert(own.surfaces.end(), column.begin(), column.end());
        }
    if (facts.own != own_columns::none)
        facts.columns = std::move(own);
}

void map_cut::read_links(uint32_t body, node cell, body_facts& facts) const {
    const auto& owner = *bodies_[body].owner;
    const piece_position at{map_section, body, cell.x + first_.x, cell.z + first_.z};
    const auto stand = static_cast<uint32_t>(facts.resting.size() - 1);
    const auto known = facts.links.size();
    for (const auto& link : owner.links(cell)) {
        const node target{link.to_layer, link.to_x, link.to_z};
        const int dx = target.x - cell.x;
        const int dz = target.z - cell.z;
        const int reach = std::max(std::abs(dx), std::abs(dz));
        if (reach == 0 || reach > (link.kind == KHAOZ_NAV_LINK_STAIR ? 1 : farthest_landing))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_REACH, at);
        const auto state = owner.cell(target);
        if (!std::isfinite(state.resting))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL, at);
        unsigned rank = 0;
        for (const auto& grid : owner.layers) {
            const auto other = grid.cell(target.x, target.z);
            rank += static_cast<unsigned>(other.accepted && other.surface < state.surface);
        }
        if (rank >= no_rank)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at);
        const link_facts next{
            stand,     static_cast<int16_t>(dx),   static_cast<int16_t>(dz), state.resting, link.cost, link.areas,
            link.kind, static_cast<uint8_t>(rank), link.terrain != 0};
        if (static_cast<double>(link.cost) < walked_span(owner.bound->walking(cell.layer), dx, dz) ||
            (link.kind == KHAOZ_NAV_LINK_DROP && !(state.resting < facts.resting.back())))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_PRICE, at);
        if (facts.links.size() > known) {
            const auto& last = facts.links.back();
            if (last.kind == next.kind && last.dx == next.dx && last.dz == next.dz && last.rank == next.rank)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, at);
        }
        facts.links.push_back(next);
    }
    if (facts.links.size() - known > std::numeric_limits<uint8_t>::max())
        refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at);
}

void map_cut::read_refusals(uint32_t body, std::span<const node> cells, body_facts& facts) const {
    const auto& owner = *bodies_[body].owner;
    owner.exclusions->prepare(owner, std::numeric_limits<uint32_t>::max());
    for (unsigned view = 0; view <= every_view; ++view) {
        const auto mask = uint64_t{1} << view;
        if (view != every_view && (owner.known_areas & mask) == 0)
            continue;
        refusal_facts refused{static_cast<uint8_t>(view), {}, {}, {}};
        bool any = false;
        for (const auto cell : cells) {
            const auto& source = *owner.layer_at(cell.layer)->page_at(cell.x, cell.z);
            const page_exclusions plane{source.exclusions.load(std::memory_order_acquire), mask};
            const auto offset = page::offset(cell.x, cell.z);
            const auto [stand, steps] = plane.at(offset);
            refused.cells.push_back(static_cast<uint8_t>(stand));
            refused.steps.push_back(steps);
            any |= stand || steps != 0;
            for (const auto& link : source.links_at(offset)) {
                const bool denied = plane.refuses_link(static_cast<std::size_t>(&link - source.links.data()));
                refused.links.push_back(static_cast<uint8_t>(denied));
                any |= denied;
            }
        }
        if (any)
            facts.refusals.push_back(std::move(refused));
    }
}

body_facts map_cut::read_body(uint32_t body, block_place place, const column_facts& ground, bool with_refusals) const {
    const auto& owner = *bodies_[body].owner;
    const auto first = in_map(place, 0, 0);
    const around near(owner, body, place, first);
    body_facts facts;
    read_columns(body, place, near, ground, facts);
    std::vector<node> cells;
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const auto stands = near.column(x, z);
            for (std::size_t i = 0; i < stands.size(); ++i) {
                const auto rank = static_cast<uint8_t>(i);
                const node cell{stands[i].layer, first.x + x, first.z + z};
                const auto state = owner.cell(cell);
                if (!std::isfinite(state.resting))
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_CELL,
                                 {map_section, body, place.x * block_side + x, place.z * block_side + z});
                unsigned noted = 0;
                for (std::size_t d = 0; d < directions.size(); ++d) {
                    const int nx = x + directions[d].x;
                    const int nz = z + directions[d].z;
                    const auto there = near.rank({cell.layer, nx, nz});
                    const auto unnoted =
                        unnoted_rank(rank, in_block(nx, nz), static_cast<unsigned>(near.column(nx, nz).size()));
                    if (there == unnoted)
                        continue;
                    noted |= 1u << d;
                    facts.notes.push_back(there);
                }
                facts.noted.push_back(static_cast<uint8_t>(noted));
                facts.steps.push_back(state.exits);
                facts.resting.push_back(state.resting);
                read_links(body, cell, facts);
                cells.push_back(cell);
            }
        }
    if (with_refusals)
        read_refusals(body, cells, facts);
    return facts;
}

block_facts map_cut::block(block_place place, bool with_refusals) const {
    block_facts facts;
    facts.ground = read_ground(place);
    facts.water = read_water(place);
    for (uint32_t body = 0; body < bodies_.size(); ++body)
        facts.bodies.push_back(read_body(body, place, facts.ground, with_refusals));
    return facts;
}

// A cell that rounds to another place than its column of the path world would give other routes.
void map_cut::check_frame(direction square, column_frame frame) const {
    struct axis {
        float minimum, origin;
        int64_t first, columns, square;
    };
    const auto agrees = [&](const axis& along) {
        const auto start = std::max(along.square * square_side, along.first);
        const auto end = std::min((along.square + 1) * square_side, along.first + along.columns);
        for (auto column = start; column < end; ++column) {
            const float here = along.minimum + (static_cast<float>(column - along.first) + 0.5F) * frame.cell_size;
            const float there = along.origin + (static_cast<float>(column) + 0.5F) * frame.cell_size;
            if (!same_bits(here, there))
                return false;
        }
        return true;
    };
    const auto& rows = ground_.rows;
    if (!agrees({rows.min_x, frame.origin_x, first_.x, rows.width, square.x}) ||
        !agrees({rows.min_z, frame.origin_z, first_.z, rows.height, square.z}))
        refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME, {map_section});
}

square_facts map_cut::square(direction place, uint32_t rules) const {
    square_facts facts;
    facts.x = place.x;
    facts.z = place.z;
    facts.rules = rules;
    const auto& rows = ground_.rows;
    // Adding zero gives an origin on a cell border one form.
    facts.frame = {rows.cell_size, rows.min_x - static_cast<float>(first_.x) * rows.cell_size + 0.0F,
                   rows.min_z - static_cast<float>(first_.z) * rows.cell_size + 0.0F, edge_};
    check_frame(place, facts.frame);
    for (const auto& body : bodies_) {
        facts.bodies.push_back({body.owner->body, body.source});
        facts.trials.push_back(body.trial);
    }
    const auto reach = footprint_reach(facts.bodies, rows.cell_size);
    if (!reach)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_BODY, {map_section});
    surface_limits limits(bodies_.size());
    for (std::size_t i = 0; i < square_blocks; ++i) {
        const auto at = facts.place(i);
        const auto& here = facts.blocks.emplace_back(block(at, true));
        limits.add(here, at);
        facts.digests[i] = block_digest(here, at);
    }
    for (const auto at : relied_places(facts, *reach))
        facts.relied.push_back({at, {}});
    check_held(facts, *reach);
    for (auto& relied : facts.relied)
        relied.digest = block_digest(block(relied.place, false), relied.place);
    for (uint32_t body = 0; body < bodies_.size(); ++body)
        given_descents(bodies_[body].descents, *bodies_[body].owner, first_).add_to(facts, body);
    return facts;
}

// The bake looked as far around each stand as a footprint reaches, so a block needs those columns for its own facts.
void map_cut::check_held(const square_facts& facts, int reach) const {
    std::optional<std::pair<int64_t, int64_t>> first;
    const auto check = [&](block_place place) {
        const auto around = [&](int32_t block) {
            const int64_t low = int64_t{block} * block_side;
            return column_range{low - reach, low + block_side - 1 + reach};
        };
        const auto x = around(place.x);
        const auto z = around(place.z);
        if (!along_x_.in_world(x) || !along_z_.in_world(z))
            return;
        const auto lacks = [&](std::pair<int64_t, int64_t> column) {
            if (!first || column < *first)
                first = column;
        };
        if (const auto column = along_z_.missing(z))
            lacks({*column, along_x_.first_needed(x)});
        if (const auto column = along_x_.missing(x))
            lacks({along_z_.first_needed(z), *column});
    };
    for (std::size_t i = 0; i < square_blocks; ++i)
        check(facts.place(i));
    for (const auto& relied : facts.relied)
        check(relied.place);
    if (first)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_FRAME,
                     {map_section, 0, static_cast<int32_t>(first->second), static_cast<int32_t>(first->first)});
}

} // namespace khaoz::worlddata::nav
