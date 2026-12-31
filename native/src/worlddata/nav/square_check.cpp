#include "block_digest.hpp"
#include "block_walk.hpp"
#include "piece_refusal.hpp"
#include "relied_blocks.hpp"
#include "search_bound.hpp"
#include "square_file.hpp"

#include <cmath>
#include <cstdlib>
#include <limits>
#include <optional>
#include <tuple>

namespace khaoz::worlddata::nav {
namespace {

constexpr std::array<uint8_t, 8> opposite{1, 0, 3, 2, 7, 6, 5, 4};

/// The stands of one body over the whole square, found by column and rank.
class square_stands {
  public:
    struct found {
        const body_facts* body;
        stand_at at;
    };

    square_stands(const square_facts& facts, std::size_t body) {
        for (const auto& block : facts.blocks) {
            auto& own = blocks_.emplace_back();
            own.body = &block.bodies[body];
            own.first.assign(block_columns + 1, 0);
            for_stands(block.columns(body), *own.body, [&](const stand_at& at) {
                ++own.first[column_index(at.x, at.z) + 1];
                own.stands.push_back(at);
            });
            for (std::size_t column = 0; column < block_columns; ++column)
                own.first[column + 1] += own.first[column];
        }
    }

    [[nodiscard]] static bool inside(int x, int z) noexcept {
        return x >= 0 && x < square_side && z >= 0 && z < square_side;
    }
    [[nodiscard]] unsigned count(int x, int z) const noexcept {
        const auto& block = at(x, z);
        const auto column = column_index(x % block_side, z % block_side);
        return block.first[column + 1] - block.first[column];
    }
    [[nodiscard]] found find(int x, int z, uint8_t rank) const noexcept {
        const auto& block = at(x, z);
        return {block.body, block.stands[block.first[column_index(x % block_side, z % block_side)] + rank]};
    }

  private:
    struct block_stands {
        const body_facts* body{};
        std::vector<uint32_t> first;
        std::vector<stand_at> stands;
    };

    [[nodiscard]] const block_stands& at(int x, int z) const noexcept {
        return blocks_[static_cast<std::size_t>(z / block_side) * square_side_blocks +
                       static_cast<std::size_t>(x / block_side)];
    }

    std::vector<block_stands> blocks_;
};

/// One stand with its column in the square and its place for a refusal.
struct stand_check {
    const square_stands& stands;
    const body_facts& body;
    const stand_at& at;
    int x, z;
    piece_position place;

    [[noreturn]] void refuse(uint32_t reason) const { refuse_piece(reason, place); }

    /// The rank of the same layer in a neighbour column of the square.
    [[nodiscard]] uint8_t answer(std::size_t to) const noexcept {
        const int nx = x + directions[to].x;
        const int nz = z + directions[to].z;
        const bool same_block = in_block(at.x + directions[to].x, at.z + directions[to].z);
        return noted_rank(unnoted_rank(at.rank, same_block, stands.count(nx, nz)), body, at, to);
    }

    void check_direction(std::size_t to) const {
        const bool noted = (unsigned{body.noted[at.stand]} >> to & 1u) != 0;
        const bool step = (unsigned{body.steps[at.stand]} >> to & 1u) != 0;
        const int nx = x + directions[to].x;
        const int nz = z + directions[to].z;
        if (!square_stands::inside(nx, nz)) {
            const auto there = noted_rank(at.rank, body, at, to);
            if (noted && there == at.rank)
                refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
            if (step && there == no_rank)
                refuse(KHAOZ_NAV_PIECE_REASON_REACH);
            return;
        }
        const auto there = answer(to);
        const auto count = stands.count(nx, nz);
        const bool same_block = in_block(at.x + directions[to].x, at.z + directions[to].z);
        if (noted && there == unnoted_rank(at.rank, same_block, count))
            refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        if (there == no_rank) {
            if (step)
                refuse(KHAOZ_NAV_PIECE_REASON_REACH);
            return;
        }
        if (there >= count)
            refuse(KHAOZ_NAV_PIECE_REASON_REACH);
        const auto target = stands.find(nx, nz, there);
        if (!noted && target.body->noted[target.at.stand] == 0)
            return;
        if (stand_check{stands, *target.body, target.at, nx, nz, place}.answer(opposite[to]) != at.rank)
            refuse(KHAOZ_NAV_PIECE_REASON_LAYER);
    }

    /// A layer that goes on from this stand to a second and from there to a third goes on to the third at once. Three
    /// stands without a note always agree, so only noted ones ask.
    void check_corner(direction corner) const {
        if (!square_stands::inside(x + corner.x, z + corner.z))
            return;
        const std::array<direction, 3> others{{{corner.x, 0}, {0, corner.z}, corner}};
        for (const auto via : others) {
            const auto there = answer(direction_to(via));
            if (there == no_rank)
                continue;
            const auto target = stands.find(x + via.x, z + via.z, there);
            const stand_check next{stands, *target.body, target.at, x + via.x, z + via.z, place};
            for (const auto to : others)
                if ((to.x != via.x || to.z != via.z) &&
                    next.answer(direction_to({to.x - via.x, to.z - via.z})) != answer(direction_to(to)))
                    refuse(KHAOZ_NAV_PIECE_REASON_LAYER);
        }
    }

  private:
    static std::size_t direction_to(direction step) noexcept {
        std::size_t to = 0;
        while (directions[to].x != step.x || directions[to].z != step.z)
            ++to;
        return to;
    }
};

void settle_link(const stand_check& from, link_facts& link, const link_facts* before, walking_price price) {
    const int reach = std::max(std::abs(int{link.dx}), std::abs(int{link.dz}));
    if (link.kind > KHAOZ_NAV_LINK_DROP)
        from.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    if (reach == 0 || reach > (link.kind == KHAOZ_NAV_LINK_STAIR ? 1 : farthest_landing) || link.rank == no_rank)
        from.refuse(KHAOZ_NAV_PIECE_REASON_REACH);
    const auto order = [](const link_facts& row) { return std::tuple(row.kind, row.dz, row.dx, row.rank); };
    if (before && !(order(*before) < order(link)))
        from.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
    const int x = from.x + link.dx;
    const int z = from.z + link.dz;
    if (square_stands::inside(x, z)) {
        if (link.rank >= from.stands.count(x, z))
            from.refuse(KHAOZ_NAV_PIECE_REASON_REACH);
        const auto target = from.stands.find(x, z, link.rank);
        link.landing = target.body->resting[target.at.stand];
    }
    if (!std::isfinite(link.landing))
        from.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    if (!std::isfinite(link.price) || static_cast<double>(link.price) < walked_span(price, link.dx, link.dz) ||
        (link.kind == KHAOZ_NAV_LINK_DROP && !(link.landing < from.body.resting[from.at.stand])))
        from.refuse(KHAOZ_NAV_PIECE_REASON_PRICE);
}

// The view of every question comes last and holds what the others leave out.
void check_refusals(const stand_check& from) {
    unsigned steps = 0;
    bool cell = false;
    const auto& planes = from.body.refusals;
    for (auto plane = planes.rbegin(); plane != planes.rend(); ++plane) {
        const auto refused = plane->steps[from.at.stand];
        const bool stand = plane->cells[from.at.stand] != 0;
        if ((refused & ~unsigned{from.body.steps[from.at.stand]}) != 0 || (refused & steps) != 0 || (stand && cell))
            from.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        if (plane->view == every_view) {
            steps = refused;
            cell = stand;
        }
    }
}

void settle_body(square_facts& facts, uint32_t body, walking_price price) {
    const square_stands stands(facts, body);
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        auto& block = facts.blocks[i];
        auto& own = block.bodies[body];
        const auto place = facts.place(i);
        const int first_x = static_cast<int>(i % square_side_blocks) * block_side;
        const int first_z = static_cast<int>(i / square_side_blocks) * block_side;
        std::size_t next = 0;
        for_stands(block.columns(body), own, [&](const stand_at& at) {
            const stand_check from{
                stands,
                own,
                at,
                first_x + at.x,
                first_z + at.z,
                {KHAOZ_NAV_PIECE_BODY, body, place.x * block_side + at.x, place.z * block_side + at.z}};
            for (std::size_t to = 0; to < directions.size(); ++to)
                from.check_direction(to);
            for (std::size_t corner = 4; corner < directions.size() && own.noted[at.stand] != 0; ++corner)
                from.check_corner(directions[corner]);
            const auto first = next;
            for (; next < own.links.size() && own.links[next].stand == at.stand; ++next)
                settle_link(from, own.links[next], next == first ? nullptr : &own.links[next - 1], price);
            check_refusals(from);
        });
        const auto every = std::ranges::find(own.refusals, every_view, &refusal_facts::view);
        if (every == own.refusals.end())
            continue;
        for (const auto& plane : own.refusals)
            for (std::size_t link = 0; link < own.links.size() && plane.view != every_view; ++link)
                if ((plane.links[link] & every->links[link]) != 0)
                    refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER,
                                 {KHAOZ_NAV_PIECE_BODY, body, place.x * block_side, place.z * block_side});
    }
}

int32_t first_column(int32_t block) noexcept {
    return static_cast<int32_t>(static_cast<uint32_t>(block) * uint32_t{block_side});
}

// The list has one form, so a place too many is refused as one too few is.
void check_relied(const square_facts& facts) {
    const auto reach = footprint_reach(facts.bodies, facts.frame.cell_size);
    if (!reach)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_BODY, {KHAOZ_NAV_PIECE_BODY});
    const auto needed = relied_places(facts, *reach);
    const auto [named, wanted] = std::ranges::mismatch(facts.relied, needed, {}, &relied_block::place);
    if (named == facts.relied.end() && wanted == needed.end())
        return;
    const bool left_out = named == facts.relied.end() || (wanted != needed.end() && *wanted < named->place);
    const auto place = left_out ? *wanted : named->place;
    refuse_piece(KHAOZ_NAV_PIECE_REASON_RELIED,
                 {KHAOZ_NAV_PIECE_BLOCKS, 0, first_column(place.x), first_column(place.z)});
}

void check_digests(const square_facts& facts) {
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto place = facts.place(i);
        if (block_digest(facts.blocks[i], place) != facts.digests[i])
            refuse_piece(KHAOZ_NAV_PIECE_REASON_DIGEST,
                         {KHAOZ_NAV_PIECE_BLOCKS, 0, first_column(place.x), first_column(place.z)});
    }
}

} // namespace

void settle_square(square_facts& facts) {
    const auto price = walking_prices(facts.frame.cell_size);
    for (uint32_t body = 0; body < facts.bodies.size(); ++body)
        settle_body(facts, body, price);
    check_relied(facts);
    check_digests(facts);
}

} // namespace khaoz::worlddata::nav
