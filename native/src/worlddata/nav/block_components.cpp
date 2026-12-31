#include "block.hpp"
#include "block_walk.hpp"

#include <algorithm>
#include <tuple>

namespace khaoz::worlddata::nav {
namespace {

class surface_unions {
  public:
    explicit surface_unions(std::size_t count) : parents_(count) {
        for (uint32_t i = 0; i < count; ++i)
            parents_[i] = i;
    }
    uint32_t root(uint32_t id) noexcept {
        while (parents_[id] != id) {
            parents_[id] = parents_[parents_[id]];
            id = parents_[id];
        }
        return id;
    }
    // The lower number stays the root, so the labels follow the order of the surfaces.
    void join(uint32_t a, uint32_t b) noexcept {
        if (parents_[a] == parents_[b])
            return;
        a = root(a);
        b = root(b);
        parents_[std::max(a, b)] = std::min(a, b);
    }

  private:
    std::vector<uint32_t> parents_;
};

} // namespace

// Every step and link joins its two ends whatever its direction, as in the search over a whole map.
connected_areas connect_stands(const block_body& body) {
    const auto& columns = body.columns();
    surface_unions joined(columns.size());
    // The stands of the block in one row, with the first one of each column.
    std::vector<uint32_t> stands;
    std::vector<uint32_t> first(block_columns + 1);
    stands.reserve(columns.size());
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const auto [surface, count] = columns.column(x, z);
            for (uint32_t i = surface; i < surface + count; ++i)
                if (body.stands(i))
                    stands.push_back(i);
            first[column_index(x, z) + 1] = static_cast<uint32_t>(stands.size());
        }

    struct way_out {
        uint32_t surface;
        outer_stand to;
        std::optional<float> landing;
    };
    std::vector<way_out> out;
    const auto lead = [&](uint32_t surface, int x, int z, uint8_t rank, std::optional<float> landing) {
        if (in_block(x, z))
            joined.join(surface, stands[first[column_index(x, z)] + rank]);
        else
            out.push_back({surface, {static_cast<int16_t>(x), static_cast<int16_t>(z), rank, 0}, landing});
    };
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const auto column = column_index(x, z);
            for (uint32_t stand = first[column]; stand < first[column + 1]; ++stand) {
                const auto surface = stands[stand];
                const auto rank = static_cast<uint8_t>(stand - first[column]);
                const bool noted = body.noted(surface);
                for (unsigned steps = body.steps(surface); steps != 0; steps &= steps - 1) {
                    const auto to = static_cast<std::size_t>(std::countr_zero(steps));
                    // A step says that its layer goes on there, so without a note the rank is the same.
                    lead(surface, x + directions[to].x, z + directions[to].z,
                         noted ? body.same_layer(surface, {x, z, rank}, to) : rank, std::nullopt);
                }
                for (const auto& link : body.links(surface))
                    lead(surface, x + link.dx, z + link.dz, link.rank, link.landing);
            }
        }

    connected_areas areas;
    areas.labels.resize(columns.size());
    for (uint32_t surface = 0; surface < areas.labels.size(); ++surface) {
        if (!body.stands(surface))
            continue;
        const auto root = joined.root(surface);
        areas.labels[surface] = root == surface
                                    ? static_cast<uint8_t>(std::min<uint32_t>(areas.count++, block_body::crowded))
                                    : areas.labels[root];
    }
    areas.sizes.resize(std::min<std::size_t>(areas.count, std::size_t{block_body::crowded} + 1));
    for (const auto surface : stands)
        ++areas.sizes[areas.labels[surface]];
    for (auto& way : out)
        way.to.component = areas.labels[way.surface];
    const auto order = [](const way_out& way) {
        return std::tuple(way.to.z, way.to.x, way.to.rank, way.to.component, way.landing);
    };
    std::ranges::sort(out, {}, order);
    const auto twice = std::ranges::unique(out, {}, order);
    out.erase(twice.begin(), twice.end());
    areas.outer.reserve(out.size());
    for (const auto& way : out) {
        const auto& to = way.to;
        if (way.landing)
            areas.landings.push_back({{to.x, to.z, to.rank}, *way.landing});
        if (areas.outer.empty() || areas.outer.back() != to)
            areas.outer.push_back(way.to);
    }
    areas.outer.shrink_to_fit();
    return areas;
}

} // namespace khaoz::worlddata::nav
