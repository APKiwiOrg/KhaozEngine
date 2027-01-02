#include "relied_blocks.hpp"
#include "block_walk.hpp"
#include "footprint.hpp"

#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

/// Marks boxes of blocks by their corners alone, so that a file full of long links costs no more than its length.
class box_marks {
  public:
    /// The columns count from the first one of the square.
    void add(const cell_box& columns) {
        const auto x0 = index(columns.x0);
        const auto x1 = index(columns.x1) + 1;
        const auto z0 = index(columns.z0);
        const auto z1 = index(columns.z1) + 1;
        ++at(x0, z0);
        --at(x1, z0);
        --at(x0, z1);
        ++at(x1, z1);
    }
    /// Visits each marked block by Z and X, in blocks from the first one of the square.
    template <class Visit> void for_marked(Visit visit) {
        for (std::size_t z = 0; z < side; ++z) {
            int32_t row = 0;
            for (std::size_t x = 0; x < side; ++x) {
                row += at(x, z);
                const auto above = z == 0 ? 0 : sums_[(z - 1) * (side + 1) + x];
                sums_[z * (side + 1) + x] = row + above;
                if (row + above != 0)
                    visit(static_cast<int>(x) - margin, static_cast<int>(z) - margin);
            }
        }
    }

  private:
    // A link reaches as far as a landing may lie, and a footprint beside it no farther again.
    static constexpr int margin = 2 * farthest_landing / block_side;
    static constexpr std::size_t side = std::size_t{square_side_blocks} + 2 * std::size_t{margin};

    static std::size_t index(int column) noexcept {
        const int block = floored<block_side>(column) + margin;
        return static_cast<std::size_t>(block);
    }
    int32_t& at(std::size_t x, std::size_t z) noexcept { return corners_[z * (side + 1) + x]; }

    std::vector<int32_t> corners_ = std::vector<int32_t>((side + 1) * (side + 1));
    std::vector<int32_t> sums_ = std::vector<int32_t>((side + 1) * (side + 1));
};

/// The bake proves the way of a drop over twice the radius of the body that takes it.
double fall_reach(const body_identity& body, float cell_size) noexcept {
    return std::ceil(2.0 * body.numbers.radius / cell_size);
}

} // namespace

std::optional<int> footprint_reach(std::span<const body_identity> bodies, float cell_size) noexcept {
    int farthest = 0;
    for (const auto& body : bodies) {
        const double reach = std::ceil(body.numbers.radius / cell_size) + 2.0;
        if (!(reach >= 0.0 && std::max(reach, fall_reach(body, cell_size)) <= farthest_landing))
            return std::nullopt;
        farthest = std::max(farthest, static_cast<int>(reach));
    }
    return farthest;
}

std::vector<block_place> relied_places(const square_facts& facts, int reach) {
    constexpr int last = square_side - 1;
    const auto inside = [](int column) { return column >= 0 && column <= last; };
    box_marks marks;
    marks.add({-reach, last + reach, -reach, last + reach});
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& block = facts.blocks[i];
        const int first_x = static_cast<int>(i % square_side_blocks) * block_side;
        const int first_z = static_cast<int>(i / square_side_blocks) * block_side;
        for (std::size_t body = 0; body < block.bodies.size(); ++body) {
            if (block.bodies[body].links.empty())
                continue;
            const int beside_drop =
                std::max(reach, static_cast<int>(fall_reach(facts.bodies[body], facts.frame.cell_size)));
            for_links(block.columns(body), block.bodies[body], [&](const stand_at& from, const link_facts& link) {
                const int x = first_x + from.x;
                const int z = first_z + from.z;
                const int to_x = x + link.dx;
                const int to_z = z + link.dz;
                const bool falls = link.kind == KHAOZ_NAV_LINK_DROP;
                if (!falls && inside(to_x) && inside(to_z))
                    return;
                const int beside = falls ? beside_drop : reach;
                marks.add({std::min(x, to_x) - beside, std::max(x, to_x) + beside, std::min(z, to_z) - beside,
                           std::max(z, to_z) + beside});
            });
        }
    }
    std::vector<block_place> places;
    const auto first = facts.place(0);
    marks.for_marked([&](int x, int z) {
        const block_place place{first.x + x, first.z + z};
        if (!same_square(place, first))
            places.push_back(place);
    });
    return places;
}

} // namespace khaoz::worlddata::nav
