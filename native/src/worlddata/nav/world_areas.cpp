#include "path_world.hpp"
#include "piece_refusal.hpp"
#include "search_topology.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {
namespace {

/// More cells than a question goes through, so nothing that joins such an area gets fewer.
constexpr uint32_t open_area = certificate_node_limit + 1;

/// Finds the stands of other blocks that one block leads to.
class way_out {
  public:
    way_out(const path_world& world, block_place from) : world_(world), from_(from) {
        for (std::size_t i = 0; i < near_.size(); ++i) {
            const auto [x, z] = directions[i];
            near_[i].place = {from.x + x, from.z + z};
            near_[i].block = world.find(near_[i].place);
        }
    }

    /// The label of a stand, by its column from the first one of the block. Refuses one that is not there.
    [[nodiscard]] uint8_t label(uint32_t body, stand_place at) {
        const auto place = block_at(from_, at.x, at.z);
        const auto* there = find(place);
        const int x = in_block_of(at.x);
        const int z = in_block_of(at.z);
        if (!there) {
            if (!world_.exists(place))
                refuse(body, place, {x, z, at.rank});
            return not_loaded;
        }
        const auto& other = there->bodies[body];
        if (at.rank >= other.stand_count(x, z))
            refuse(body, place, {x, z, at.rank});
        return other.component(other.surface_of({x, z, at.rank}));
    }
    [[nodiscard]] block_place place_of(stand_place at) const noexcept { return block_at(from_, at.x, at.z); }
    [[nodiscard]] std::vector<block_place> visited() && {
        for (const auto& row : near_)
            if (row.asked)
                far_.push_back(row.place);
        std::ranges::sort(far_);
        const auto twice = std::ranges::unique(far_);
        far_.erase(twice.begin(), twice.end());
        return std::move(far_);
    }

  private:
    struct neighbour {
        block_place place;
        const loaded_block* block;
        bool asked;
    };

    [[nodiscard]] const loaded_block* find(block_place place) {
        for (auto& row : near_)
            if (row.place == place) {
                row.asked = true;
                return row.block;
            }
        if (far_.empty() || far_.back() != place)
            far_.push_back(place);
        return world_.find(place);
    }
    [[noreturn]] static void refuse(uint32_t body, block_place place, stand_place at) {
        refuse_piece(KHAOZ_NAV_PIECE_REASON_REACH,
                     {KHAOZ_NAV_PIECE_BODY, body, place.x * block_side + at.x, place.z * block_side + at.z});
    }

    const path_world& world_;
    block_place from_;
    std::array<neighbour, directions.size()> near_{};
    std::vector<block_place> far_;
};

/// Checks the stands of the same layer beside the border, also where no step leads there.
void check_border(way_out& out, const block_body& facts, uint32_t body) {
    for (int z = 0; z < block_side; ++z) {
        const bool row = z == 0 || z == block_side - 1;
        for (int x = 0; x < block_side; x += row ? 1 : block_side - 1) {
            const auto [first, count] = facts.columns().column(x, z);
            uint8_t rank = 0;
            for (uint32_t surface = first; surface < first + count; ++surface) {
                if (!facts.stands(surface))
                    continue;
                for (std::size_t to = 0; to < directions.size(); ++to) {
                    const int nx = x + directions[to].x;
                    const int nz = z + directions[to].z;
                    if (in_block(nx, nz))
                        continue;
                    if (const auto there = facts.same_layer(surface, {x, z, rank}, to); there != no_rank)
                        static_cast<void>(out.label(body, {nx, nz, there}));
                }
                ++rank;
            }
        }
    }
}

} // namespace

joined_block join_block(const path_world& world, std::shared_ptr<const block> facts) {
    way_out out(world, facts->place());
    joined_block result{std::move(facts), {}, {}};
    const auto bodies = result.facts->bodies();
    result.joins.resize(bodies.size());
    for (uint32_t body = 0; body < bodies.size(); ++body) {
        check_border(out, bodies[body], body);
        auto& joins = result.joins[body];
        for (const auto& to : bodies[body].outer_stands()) {
            const stand_place at{to.x, to.z, to.rank};
            const area_join next{out.place_of(at), to.component, out.label(body, at)};
            if (joins.empty() || joins.back() != next)
                joins.push_back(next);
        }
        std::ranges::sort(joins);
        const auto twice = std::ranges::unique(joins);
        joins.erase(twice.begin(), twice.end());
        joins.shrink_to_fit();
    }
    result.leads_to = std::move(out).visited();
    return result;
}

void joined_areas::build(const path_world& world, uint32_t body) {
    const auto blocks = world.blocks();
    first_.clear();
    parts_.clear();
    first_.reserve(blocks.size());
    for (uint32_t i = 0; i < blocks.size(); ++i) {
        const auto& facts = blocks[i].bodies[body];
        first_.push_back(static_cast<uint32_t>(parts_.size()));
        for (std::size_t label = 0; label < facts.label_count(); ++label) {
            const auto id = static_cast<uint32_t>(parts_.size());
            const auto name = static_cast<uint8_t>(label);
            const auto cells = name == block_body::crowded ? open_area : facts.component_size(name);
            parts_.push_back({id, id, i, std::min(cells, open_area), 1, name});
        }
    }
    for (uint32_t i = 0; i < blocks.size(); ++i) {
        const loaded_block* to = nullptr;
        for (const auto& join : blocks[i].joined->joins[body]) {
            const auto own = first_[i] + join.own;
            if (join.other == not_loaded) {
                parts_[root(own)].cells = open_area;
                continue;
            }
            if (!to || to->place != join.to)
                to = world.find(join.to);
            this->join(own, first_[static_cast<std::size_t>(to - blocks.data())] + join.other);
        }
    }
    for (uint32_t id = 0; id < parts_.size(); ++id)
        parts_[id].area = root(id);
}

uint32_t joined_areas::root(uint32_t part) noexcept {
    while (parts_[part].area != part) {
        parts_[part].area = parts_[parts_[part].area].area;
        part = parts_[part].area;
    }
    return part;
}

void joined_areas::join(uint32_t a, uint32_t b) noexcept {
    a = root(a);
    b = root(b);
    if (a == b)
        return;
    if (a > b)
        std::swap(a, b);
    auto& kept = parts_[a];
    auto& gone = parts_[b];
    gone.area = a;
    kept.cells = std::min(kept.cells + gone.cells, open_area);
    kept.parts += gone.parts;
    std::swap(kept.next, gone.next);
}

std::size_t joined_areas::small_area(uint32_t area) const noexcept {
    const auto& own = parts_[area];
    // Its cells are found by a look at each column of its blocks.
    const bool wide = own.parts > certificate_comparison_limit / block_columns;
    return own.cells == open_area || wide ? 0 : own.cells;
}

std::size_t joined_areas::storage_bytes() const noexcept {
    return first_.capacity() * sizeof(uint32_t) + parts_.capacity() * sizeof(part);
}

} // namespace khaoz::worlddata::nav
