#pragma once

#include "map_folder_copy.hpp"
#include "map_prefab_inventory_trace.hpp"

#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

inline folder_bytes folder_bytes_of(std::string_view text) {
    const auto bytes = std::as_bytes(std::span(text));
    return {{bytes.begin(), bytes.end()}};
}

/// The pieces of a map, found by their names in the folder and read without a single page.
class loose_pieces {
  public:
    explicit loose_pieces(const std::filesystem::path& folder)
        : settings_bytes_(folder_bytes_of(read_bytes(folder / "map.json"))),
          id_(value_of(canonical_line(settings_bytes_.text()), "id")), settings_(settings_bytes_, id_, budget_),
          form_(settings_.members()) {
        const auto less = [](square_place a, square_place b) { return place_order(a, b) < 0; };
        std::map<square_place, square_pieces, decltype(less)> squares(less);
        for (const auto& entry : std::filesystem::directory_iterator(folder / "pieces")) {
            const auto name = entry.path().filename().string();
            const auto parts = split(std::string_view(name).substr(2, name.find('.') - 2), '_');
            const square_place at{number(parts[0]), number(parts[1])};
            auto file = folder_bytes_of(read_bytes(entry.path()));
            if (name.ends_with(".plants.jsonl")) {
                const auto n = number(split(name, '.')[1].substr(1));
                const auto layers = std::span(settings_.layers());
                const auto layer = std::ranges::find(layers, n, &settings_layer::number);
                REQUIRE(layer != layers.end());
                plants_.push_back({at, n, read_plants_piece(std::move(file), at, id_, *layer, budget_)});
                continue;
            }
            auto& square = squares[at];
            square.place = at;
            if (name.ends_with(".things.jsonl"))
                square.things = read_things_piece(std::move(file), at, id_, form_, budget_);
            else
                square.ground = read_ground_piece(std::move(file), at, id_, budget_);
        }
        for (auto& [at, square] : squares)
            squares_.push_back(std::move(square));
        std::ranges::sort(plants_, [](const region_plants& a, const region_plants& b) {
            return a.region != b.region ? place_order(a.region, b.region) < 0 : a.layer < b.layer;
        });
    }

    [[nodiscard]] map_pieces pieces() const {
        return {settings_, {sha256(settings_bytes_.bytes), settings_bytes_.bytes.size()}, squares_, plants_};
    }

  private:
    folder_budget budget_;
    folder_bytes settings_bytes_;
    std::string id_;
    folder_settings settings_;
    row_form form_;
    std::vector<square_pieces> squares_;
    std::vector<region_plants> plants_;
};

/// The checked models of a public map.
inline std::shared_ptr<const verified_assets> models_of(std::string_view name) {
    const auto opened = open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
    auto verified = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    return std::get<std::shared_ptr<const verified_assets>>(std::move(verified));
}

} // namespace khaoz::worlddata::map::test_folder
