#pragma once

#include "worlddata/nav/search.hpp"

#include <doctest/doctest.h>

#include <array>

namespace nav_test {

using namespace khaoz::worlddata::nav;

struct search_map {
    int width, height;
    std::vector<std::vector<float>> surfaces;
    std::vector<std::vector<uint16_t>> clearance;
    std::vector<std::vector<uint8_t>> exits;
    std::vector<khaoz_nav_layer> layers;
    std::vector<khaoz_nav_link> links;
    // A capture without surfaces makes the map a baked one. The search alone never reads it.
    std::array<uint32_t, 2> starts{};
    bool baked{true};

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Width comes first, as in NavGrid.
    search_map(int width, int height, std::size_t count = 1, float size = 1.0F)
        : width(width), height(height), surfaces(count), clearance(count), exits(count), layers(count) {
        const auto cells = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        for (std::size_t i = 0; i < count; ++i) {
            const float y = static_cast<float>(i);
            surfaces[i].assign(cells, y);
            clearance[i].assign(cells, 1);
            exits[i].resize(cells);
            layers[i] = {width,
                         height,
                         size,
                         0.0F,
                         0.0F,
                         0.0F,
                         y,
                         y,
                         1.0F,
                         0.0F,
                         1.0,
                         0.0,
                         clearance[i].data(),
                         surfaces[i].data(),
                         nullptr,
                         nullptr,
                         exits[i].data()};
        }
    }

    [[nodiscard]] std::size_t index(int x, int z) const {
        return static_cast<std::size_t>(z) * static_cast<std::size_t>(width) + static_cast<std::size_t>(x);
    }

    [[nodiscard]] view make() const {
        khaoz_nav_map_desc input{};
        input.layers = layers.data();
        input.links = links.data();
        input.layer_count = static_cast<uint32_t>(layers.size());
        input.link_count = static_cast<uint32_t>(links.size());
        if (baked)
            input.columns = {starts.data(), nullptr, 1, 1, 0.0F, 0.0F, 1.0F, 1.0F, 1.0F, 0};
        std::shared_ptr<const map> owner;
        REQUIRE(make_map(input, owner) == KHAOZ_OK);
        return {std::move(owner), 0};
    }
};

inline search_request question(const view& view, node from, node to, uint32_t limit = 4096) {
    search_goal goal{};
    goal.anchor = view.owner->layer_at(to.layer)->feet(to.x, to.z);
    return {view.owner->layer_at(from.layer)->feet(from.x, from.z), goal, limit, false};
}

inline search_result run(ground_search& search, const view& view, const search_request& request) {
    search.begin(view, request);
    search.run();
    return search.result();
}

} // namespace nav_test
