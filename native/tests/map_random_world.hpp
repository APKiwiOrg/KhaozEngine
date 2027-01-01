#pragma once

#include "map_random_assets.hpp"
#include "map_random_edits.hpp"
#include "map_random_rows.hpp"

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_random {

struct square {
    int x;
    int z;

    bool operator==(const square&) const = default;
};

class world {
  public:
    world(const row& sample, std::uint64_t seed, const prefab_variant* models = nullptr);

    [[nodiscard]] std::string document() const { return document_.json(); }
    [[nodiscard]] const row& rows() const { return document_; }
    [[nodiscard]] std::string permuted_document(std::uint64_t seed) const;
    [[nodiscard]] std::size_t edit_count() const { return edit_count_; }
    [[nodiscard]] const std::vector<square>& squares() const { return squares_; }
    /// Makes the next edit. Rows that it adds name the outdoor room where it stands.
    [[nodiscard]] map_edit edit();
    [[nodiscard]] bool plant_edits() const noexcept { return seed_ % 8 == 3; }

  private:
    [[nodiscard]] map_edit next_edit();
    void add_buildings();
    void spread_roof_group();
    void use_models(const prefab_variant& models);
    [[nodiscard]] edit_kind move_occupied_building();
    void reserve_transferred_names();
    void put_building_in_place();
    void unpack();
    void retire_marker();
    void retire_light();
    void place_cover();
    void add_plant_links();
    void place_ground_seat(row& placement, square target);

    [[nodiscard]] row& prefabs() { return document_.get("prefabs"); }

    row document_;
    const row& unpacked_;
    random_bits random_;
    std::vector<square> squares_;
    std::vector<std::string> added_;
    std::uint64_t seed_;
    std::size_t edit_count_;
    std::size_t random_edits_ = 0;
    std::size_t edits_applied_ = 0;
    int occupied_border_;
    bool beam_ = false;
    bool packed_ = true;
    bool can_remove_ = true;
    bool can_retire_marker_ = true;
    bool can_retire_light_ = true;
};

} // namespace map_random
