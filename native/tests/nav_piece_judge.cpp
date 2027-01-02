#include "nav_piece_judge.hpp"
#include "worlddata/nav/block_digest.hpp"
#include "worlddata/nav/exclusions.hpp"
#include "worlddata/nav/search_topology.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <numeric>
#include <tuple>

namespace nav_test {
namespace {

using nav::directions;

bool same(float a, float b) noexcept { return std::bit_cast<uint32_t>(a) == std::bit_cast<uint32_t>(b); }

int32_t down(int32_t value, int32_t by) noexcept { return value / by - static_cast<int32_t>(value % by < 0); }

/// A column of the path world in the block that holds it.
struct place_in_block {
    const nav::block* block{};
    int x{}, z{};
};

class judge {
  public:
    judge(const whole_map& map, const cut_pieces& pieces) : map_(map), pieces_(pieces) {}

    difference run() {
        for (uint32_t body = 0; body < map_.bodies.size(); ++body) {
            body_ = body;
            check_columns();
            check_cells();
            check_areas();
        }
        check_ground();
        check_digests();
        return result_;
    }

  private:
    [[nodiscard]] place_in_block at(int x, int z) const {
        const nav::block_place place{down(x + map_.first.x, 64), down(z + map_.first.z, 64)};
        const auto found = pieces_.blocks.find(place);
        if (found == pieces_.blocks.end())
            return {};
        return {found->second.get(), x + map_.first.x - place.x * 64, z + map_.first.z - place.z * 64};
    }
    [[nodiscard]] const nav::map& owner() const { return *map_.bodies[body_]->owner; }

    // The surface that a cell stands on, from its height alone.
    struct stand {
        const nav::block_body* body{};
        place_in_block at;
        uint32_t surface{};
        uint8_t rank{};
    };
    [[nodiscard]] stand find(nav::node cell) const {
        stand result{nullptr, at(cell.x, cell.z), 0, 0};
        const auto state = owner().cell(cell);
        if (!result.at.block || !state.accepted)
            return result;
        const auto& body = result.at.block->bodies()[body_];
        const auto [first, count] = body.columns().column(result.at.x, result.at.z);
        for (uint32_t i = first; i < first + count; ++i) {
            if (!body.stands(i))
                continue;
            if (same(body.columns().height(i), state.surface)) {
                result.body = &body;
                result.surface = i;
                return result;
            }
            ++result.rank;
        }
        return result;
    }

    void check_columns() {
        const auto& capture = owner().columns;
        for (int z = 0; z < capture.height; ++z)
            for (int x = 0; x < capture.width; ++x) {
                const auto here = at(x, z);
                if (!here.block) {
                    ++result_.columns;
                    continue;
                }
                const auto& body = here.block->bodies()[body_];
                const auto& columns = body.own() == nav::own_columns::ground ? body.columns() : here.block->ground();
                result_.columns += !same_column(columns, here, capture.column(x, z));
            }
    }
    static bool same_column(const nav::surface_columns& columns, const place_in_block& here,
                            std::span<const khaoz_nav_surface> whole) {
        const auto [first, count] = columns.column(here.x, here.z);
        if (count != whole.size())
            return false;
        for (uint32_t i = 0; i < count; ++i) {
            const auto surface = columns.surface(first + i);
            if (!same(surface.height, whole[i].height) || !same(surface.headroom, whole[i].headroom) ||
                surface.areas != whole[i].areas)
                return false;
        }
        return true;
    }

    void check_ground() {
        const auto capture = map_.capture();
        std::map<std::pair<int, int>, khaoz_nav_water> wet;
        for (const auto& [place, block] : pieces_.blocks)
            for (const auto& water : block->water())
                wet[{place.x * 64 + water.column % 64 - map_.first.x,
                     place.z * 64 + water.column / 64 - map_.first.z}] = {0, water.height, water.areas};
        result_.water += wet.size() != map_.water.size();
        for (const auto& water : map_.water) {
            const auto width = static_cast<uint32_t>(capture.rows.width);
            const auto found =
                wet.find({static_cast<int>(water.column % width), static_cast<int>(water.column / width)});
            result_.water +=
                found == wet.end() || !same(found->second.height, water.height) || found->second.areas != water.areas;
        }
        for (int z = 0; z < capture.rows.height; ++z)
            for (int x = 0; x < capture.rows.width; ++x)
                if (const auto here = at(x, z); here.block)
                    result_.columns += !same_column(here.block->ground(), here, capture.column(x, z));
    }

    void check_cells() {
        std::size_t cells = 0, links = 0;
        const auto known = owner().known_areas;
        std::vector<nav::view> views{{map_.bodies[body_]->owner, known}, {map_.bodies[body_]->owner, ~known}};
        for (auto bits = known; bits != 0; bits &= bits - 1)
            views.push_back({map_.bodies[body_]->owner, bits & (0U - bits)});
        owner().exclusions->prepare(owner(), ~uint32_t{0});
        for (std::size_t layer = 0; layer < owner().layers.size(); ++layer) {
            const auto& grid = owner().layers[layer];
            for (int z = 0; z < grid.grid.height; ++z)
                for (int x = 0; x < grid.grid.width; ++x) {
                    const nav::node cell{static_cast<int32_t>(layer), x, z};
                    if (!grid.cell(x, z).accepted)
                        continue;
                    ++cells;
                    links += owner().links(cell).size();
                    check_cell(cell, views);
                }
        }
        std::size_t stands = 0, linked = 0;
        for (const auto& [place, block] : pieces_.blocks) {
            const auto& body = block->bodies()[body_];
            for (uint32_t i = 0; i < body.columns().size(); ++i) {
                stands += static_cast<std::size_t>(body.stands(i));
                linked += body.links(i).size();
            }
        }
        result_.cells += stands != cells;
        result_.links += linked != links;
        result_.compared_cells += cells;
        result_.compared_links += links;
    }

    void check_cell(nav::node cell, const std::vector<nav::view>& views) {
        const auto state = owner().cell(cell);
        const auto here = find(cell);
        if (!here.body) {
            ++result_.cells;
            return;
        }
        result_.steps += here.body->steps(here.surface) != state.exits;
        result_.resting += !same(here.body->resting(here.surface), state.resting);
        for (std::size_t to = 0; to < directions.size(); ++to) {
            const nav::node next{cell.layer, cell.x + directions[to].x, cell.z + directions[to].z};
            const auto answer = here.body->same_layer(here.surface, {here.at.x, here.at.z, here.rank}, to);
            const auto there = find(next);
            result_.notes += answer != (there.body ? there.rank : nav::no_rank);
        }
        const auto links = owner().links(cell);
        const auto pieces = here.body->links(here.surface);
        const auto& page = *owner().layer_at(cell.layer)->page_at(cell.x, cell.z);
        const auto offset = nav::page::offset(cell.x, cell.z);
        for (const auto& view : views) {
            const auto whole = view.refused(page, offset);
            const auto cut = here.body->refused(here.surface, view.areas);
            result_.refusals += whole.cell != cut.cell || whole.exits != cut.exits;
            // A search trusts that no open step or link ends on a refused cell.
            const auto closed = [&](nav::node to) {
                return view.refused(*owner().layer_at(to.layer)->page_at(to.x, to.z), nav::page::offset(to.x, to.z))
                    .cell;
            };
            for (std::size_t to = 0; to < directions.size(); ++to)
                if ((state.exits & ~unsigned{whole.exits} & 1U << to) != 0)
                    result_.refusals += closed({cell.layer, cell.x + directions[to].x, cell.z + directions[to].z});
            for (const auto& link : links)
                if (!view.refuses_link(page, static_cast<std::size_t>(&link - page.links.data())))
                    result_.refusals += closed({link.to_layer, link.to_x, link.to_z});
        }
        if (links.size() != pieces.size()) {
            ++result_.links;
            return;
        }
        for (std::size_t i = 0; i < links.size(); ++i) {
            const auto& whole = links[i];
            const auto& cut = pieces[i];
            const nav::node target{whole.to_layer, whole.to_x, whole.to_z};
            const auto there = find(target);
            result_.links += !there.body || cut.rank != there.rank || cut.dx != whole.to_x - cell.x ||
                             cut.dz != whole.to_z - cell.z || cut.kind != whole.kind ||
                             cut.terrain != (whole.terrain != 0) || cut.areas != whole.areas ||
                             !same(cut.price, whole.cost) || !same(cut.landing, owner().cell(target).resting);
            for (const auto& view : views)
                result_.refusals += view.refuses_link(page, static_cast<std::size_t>(&whole - page.links.data())) !=
                                    here.body->refuses_link(cut, view.areas);
        }
    }

    // The areas of all blocks, joined over the stands that they lead to, are the components of the whole map.
    void check_areas() {
        std::map<std::pair<const nav::block_body*, uint8_t>, std::size_t> ids;
        std::vector<std::size_t> parents;
        const auto id = [&](const nav::block_body* body, uint8_t component) {
            const auto [entry, added] = ids.try_emplace({body, component}, parents.size());
            if (added)
                parents.push_back(parents.size());
            return entry->second;
        };
        const auto root = [&](std::size_t at) {
            while (parents[at] != at)
                at = parents[at] = parents[parents[at]];
            return at;
        };
        for (const auto& [place, block] : pieces_.blocks) {
            const auto& body = block->bodies()[body_];
            result_.components += body.component_count();
            std::map<uint8_t, uint32_t> sizes;
            for (uint32_t i = 0; i < body.columns().size(); ++i)
                if (body.stands(i))
                    ++sizes[body.component(i)];
            for (const auto& [label, size] : sizes)
                result_.areas += body.component_size(label) != size;
            for (const auto& to : body.outer_stands()) {
                const auto there = at(place.x * 64 + to.x - map_.first.x, place.z * 64 + to.z - map_.first.z);
                if (!there.block || to.rank >= there.block->bodies()[body_].stand_count(there.x, there.z)) {
                    ++result_.areas;
                    continue;
                }
                const auto& other = there.block->bodies()[body_];
                const auto label = other.component(other.surface_of({there.x, there.z, to.rank}));
                const auto first = root(id(&body, to.component));
                parents[root(id(&other, label))] = first;
            }
        }
        std::map<uint32_t, std::size_t> whole_to_cut;
        std::map<std::size_t, uint32_t> cut_to_whole;
        for (std::size_t layer = 0; layer < owner().layers.size(); ++layer) {
            const auto& grid = owner().layers[layer];
            for (int z = 0; z < grid.grid.height; ++z)
                for (int x = 0; x < grid.grid.width; ++x) {
                    const auto here = find({static_cast<int32_t>(layer), x, z});
                    if (!here.body || here.body->component(here.surface) >= nav::block_body::crowded)
                        continue;
                    const auto whole = owner().topology->component(grid, {static_cast<int32_t>(layer), x, z});
                    const auto cut = root(id(here.body, here.body->component(here.surface)));
                    result_.areas += whole_to_cut.try_emplace(whole, cut).first->second != cut;
                    result_.areas += cut_to_whole.try_emplace(cut, whole).first->second != whole;
                }
        }
    }

    // What a square relied on is what the square that owns it says.
    void check_digests() {
        for (const auto& [place, facts] : pieces_.squares) {
            for (std::size_t i = 0; i < facts.blocks.size(); ++i)
                result_.digests += facts.digests[i] != nav::block_digest(facts.blocks[i], facts.place(i));
            for (const auto& relied : facts.relied) {
                const auto found = pieces_.blocks.find(relied.place);
                const auto there =
                    found == pieces_.blocks.end() ? khaoz::worlddata::digest256{} : found->second->digest();
                result_.digests += relied.digest != there;
            }
            for (const auto& block : facts.blocks)
                for (const auto& body : block.bodies)
                    result_.notes_written += body.notes.size();
        }
    }

    const whole_map& map_;
    const cut_pieces& pieces_;
    uint32_t body_{};
    difference result_;
};

} // namespace

nav::ground_columns whole_map::capture() const {
    if (ground.starts)
        return {ground};
    const auto& own = bodies.front()->owner->columns;
    return {{own.starts.data(), own.surfaces.data(), own.width, own.height, own.min_x, own.min_z, own.max_x, own.max_z,
             own.cell_size, 0}};
}

nav::map_cut whole_map::cut() const {
    for (auto i = slopes.size(); i < bodies.size(); ++i)
        slopes.push_back(std::make_shared<const slope_records>(make_up_records(*bodies[i]->owner, i == 1)));
    std::vector<nav::cut_body> cut;
    for (std::size_t i = 0; i < bodies.size(); ++i) {
        const auto number = static_cast<uint32_t>(i);
        cut.push_back({bodies[i]->owner, {}, {0.05F, 240 + number, 4096 + number}, slopes[i]->rows()});
        cut.back().source.fill(static_cast<uint8_t>(i + 1));
    }
    const auto rows = capture().rows;
    return {capture(), water, std::move(cut), first,
            edge.value_or(nav::world_edge{rows.min_x, rows.min_z, rows.max_x, rows.max_z})};
}

nav::square_expected expected_of(const nav::square_facts& facts) {
    return {facts.x, facts.z, facts.frame, facts.rules, facts.bodies};
}

cut_pieces cut_and_read(const whole_map& map) {
    cut_pieces pieces;
    const auto cut = map.cut();
    const auto rows = map.capture().rows;
    for (int32_t z = down(map.first.z, 256); z <= down(map.first.z + rows.height - 1, 256); ++z)
        for (int32_t x = down(map.first.x, 256); x <= down(map.first.x + rows.width - 1, 256); ++x) {
            const auto facts = cut.square({x, z}, 7);
            const auto& file = pieces.files[{x, z}] = nav::write_square(facts);
            auto read = nav::read_square(file, expected_of(facts));
            for (auto& block : nav::make_blocks(read, 0xffffU))
                pieces.blocks[block->place()] = std::move(block);
            pieces.squares[{x, z}] = std::move(read);
        }
    return pieces;
}

difference compare(const whole_map& map, const cut_pieces& pieces) { return judge(map, pieces).run(); }

} // namespace nav_test
