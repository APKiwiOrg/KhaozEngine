#pragma once

#include "folder_scene_owners.hpp"
#include "scene_plants.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// What plants make room for in a map folder, out of the squares that are loaded. It loads nothing.
class folder_plant_rows {
  public:
    /// All of them outlive this. The budget keeps the charge for what is made here.
    folder_plant_rows(folder_scene_rows& ground, folder_scene_owners& owners, const folder_plant_chunks& chunks,
                      folder_reading& reading, folder_budget& budget) noexcept
        : ground_(ground), owners_(owners), chunks_(chunks), reading_(reading), budget_(budget) {}
    folder_plant_rows(const folder_plant_rows&) = delete;
    folder_plant_rows& operator=(const folder_plant_rows&) = delete;
    ~folder_plant_rows() { budget_.release(charged_); }

    [[nodiscard]] row_answer<foliage_floor_window> floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                              foliage::coord chunk);
    [[nodiscard]] row_answer<std::vector<scene_dependency_key>> owners_for(const fp::FpScope& scope,
                                                                           const foliage::layer& layer,
                                                                           membership_rect rectangle,
                                                                           const foliage_owner_queries* queries);
    [[nodiscard]] row_answer<std::optional<space_scope>> seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                                  scene_dependency_key owner,
                                                                  space_query_limits limits);
    [[nodiscard]] const foliage::layer& described(const foliage::layer& layer, const foliage_owner_queries& queries);

  private:
    /// A square with the places of its rows in the lists of a query.
    struct plant_square {
        square_place place;
        const square_owners* part;
        std::size_t first_placement;
        std::size_t first_owner;
    };

    /// The squares with everything that can keep plants of a layer out of a rectangle.
    [[nodiscard]] row_answer<std::vector<const plant_square*>> near(const foliage_bounds& bounds, std::int32_t layer);
    [[nodiscard]] const plant_square* known(square_place square);
    /// The square in which a thing stands. Nothing for a floor of map.json and for a name that the map does not have.
    [[nodiscard]] row_answer<std::optional<square_place>> home_of(scene_dependency_key key);
    [[nodiscard]] const foliage::layer& numbered(const foliage::layer& layer) const;
    void charge(std::uint64_t bytes);
    /// Charges the largest answer of a kind, because nobody says when an answer is gone.
    void charge_answer(std::uint64_t& charged, std::uint64_t bytes);

    folder_scene_rows& ground_;
    folder_scene_owners& owners_;
    const folder_plant_chunks& chunks_;
    folder_reading& reading_;
    folder_budget& budget_;
    /// By z and then x.
    std::vector<std::unique_ptr<const plant_square>> squares_;
    std::size_t placements_ = 0;
    std::size_t layer_owners_ = 0;
    std::map<scene_dependency_key, const scene_foliage_metadata*, scene_key_less> seated_;
    std::vector<std::unique_ptr<const foliage::layer>> described_;
    std::uint64_t charged_ = 0;
    std::uint64_t floor_bytes_ = 0;
    std::uint64_t owner_bytes_ = 0;
};

} // namespace khaoz::worlddata::map
