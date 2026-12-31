#include "path_world.hpp"
#include "piece_refusal.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {
namespace {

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
    [[nodiscard]] uint8_t label(uint32_t body, stand_place at, std::optional<float> landing = {}) {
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
        const auto surface = other.surface_of({x, z, at.rank});
        if (landing && !same_bits(other.resting(surface), *landing))
            refuse(body, place, {x, z, at.rank});
        return other.component(surface);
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

joined_block join_block(const path_world& world, const block& facts) {
    way_out out(world, facts.place());
    joined_block result;
    const auto bodies = facts.bodies();
    result.joins.resize(bodies.size());
    for (uint32_t body = 0; body < bodies.size(); ++body) {
        check_border(out, bodies[body], body);
        for (const auto& landing : bodies[body].outer_landings())
            static_cast<void>(out.label(body, landing.target, landing.height));
        auto& joins = result.joins[body];
        for (const auto& to : bodies[body].outer_stands()) {
            const stand_place at{to.x, to.z, to.rank};
            const area_join next{to.component, out.place_of(at), out.label(body, at)};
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

} // namespace khaoz::worlddata::nav
