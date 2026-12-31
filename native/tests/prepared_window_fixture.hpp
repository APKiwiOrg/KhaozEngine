#pragma once

#include "abi/map_window_tokens.hpp"
#include "khaoz/worlddata/prepared_window.hpp"
#include "map_prefab_inventory_trace.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <memory>
#include <string>
#include <variant>
#include <vector>

/// The public map shore, with a second kind of tree among the plants of its first layer.
inline std::string shore_with_two_trees() {
    auto text = map_prefab_inventory_trace::file("fixtures/map/placement-cell-roof-union.json");
    const auto end = text.find('}', text.find("\"weight\": 1"));
    REQUIRE(end != std::string::npos);
    text.insert(end + 1, R"(, {"assetId": "ordinary-tree", "weight": 1})");
    return text;
}

/// That map with its assets and a window over its plants. Needs the map fixtures below the working folder.
struct planted_map {
    planted_map() {
        auto opened = khaoz::worlddata::map::open_map::from_memory(shore_with_two_trees());
        REQUIRE(std::holds_alternative<std::unique_ptr<khaoz::worlddata::map::open_map>>(opened));
        document = std::get<std::unique_ptr<khaoz::worlddata::map::open_map>>(std::move(opened));
        auto graph = map_prefab_inventory_trace::placement_union_graph(*document->lease().picture().root);
        const auto assets = khaoz::worlddata::map::verify_assets(std::move(graph));
        REQUIRE(std::holds_alternative<std::shared_ptr<const khaoz::worlddata::map::verified_assets>>(assets));
        const auto captured = khaoz::worlddata::map::scene_generation::capture(
            *document, std::get<std::shared_ptr<const khaoz::worlddata::map::verified_assets>>(assets));
        REQUIRE(std::holds_alternative<std::shared_ptr<const khaoz::worlddata::map::scene_generation>>(captured));
        generation = std::get<std::shared_ptr<const khaoz::worlddata::map::scene_generation>>(captured);
    }

    std::unique_ptr<khaoz::worlddata::map::open_map> document;
    std::shared_ptr<const khaoz::worlddata::map::scene_generation> generation;
    std::array<khaoz::worlddata::map::surface_role, 3> roles{khaoz::worlddata::map::surface_role::support_floor,
                                                             khaoz::worlddata::map::surface_role::ceiling,
                                                             khaoz::worlddata::map::surface_role::paint_override};
    khaoz::worlddata::map::scene_scope scope{{{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {}},
                                             {-2, -64, -2, 4, 32, 4},
                                             khaoz::worlddata::map::scene_channels::all};
};

/// The plants of one window over a planted_map, made to the end. The ledger stays readable.
struct planted_window {
    explicit planted_window(const planted_map& source)
        : preparation(*source.document, source.generation, source.scope, {}, products) {
        while (preparation.advance() == khaoz::worlddata::map::window_state::working) {
        }
        REQUIRE(preparation.state() == khaoz::worlddata::map::window_state::whole);
    }

    [[nodiscard]] std::uint64_t held() const {
        const auto counts = preparation.admitted();
        return counts.retained_bytes + counts.transient_bytes;
    }

    khaoz::worlddata::map::window_plants plants;
    std::array<khaoz::worlddata::map::window_product*, 1> products{&plants};
    khaoz::worlddata::map::window_preparation preparation;
};

/// A whole window with plants behind a token. The token ends with the object, the shares of its chunks do not.
class prepared_window_fixture {
  public:
    explicit prepared_window_fixture(planted_window&& window) : prepared_window_fixture(window) {}
    explicit prepared_window_fixture(planted_window& window) {
        REQUIRE(khaoz::worlddata::map::publish_window(window.plants.take(), token) == KHAOZ_OK);
        const auto made = owner();
        chunk_count = static_cast<std::uint32_t>(made->chunk_count());
        models.assign(made->models().begin(), made->models().end());
    }
    prepared_window_fixture() : prepared_window_fixture(planted_window(planted_map())) {}
    prepared_window_fixture(const prepared_window_fixture&) = delete;
    prepared_window_fixture& operator=(const prepared_window_fixture&) = delete;
    ~prepared_window_fixture() { release(); }

    [[nodiscard]] std::shared_ptr<khaoz::worlddata::map::window_owner> owner() const {
        std::shared_ptr<khaoz::worlddata::map::window_owner> found;
        REQUIRE(khaoz::worlddata::map::find_window(token, found) == KHAOZ_OK);
        return found;
    }

    void release() noexcept {
        if (token != 0)
            static_cast<void>(khaoz::worlddata::map::release_window(token));
        token = 0;
    }

    std::uint64_t token = 0;
    std::uint32_t chunk_count = 0;
    /// The model table of the window, in ordinal order.
    std::vector<std::string> models;
};
