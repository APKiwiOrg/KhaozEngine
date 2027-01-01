#pragma once

#include "folder_scene_rows.hpp"
#include "foliage.hpp"
#include "scene_owners.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

class asset_graph;

/// One chunk of plants in the types of format 9.
struct folder_chunk {
    std::string id;
    const foliage::layer* layer;
    foliage::chunk chunk;
    /// The base64 text in the file of its layer.
    std::string_view density;
    /// The row that a scene has for it.
    scene_resource resource;
};

/// Which chunks of plants a map folder has, out of the plant files that are loaded. It loads nothing.
class folder_plant_chunks {
  public:
    /// All of them outlive this. The budget keeps the charge for what is made here.
    folder_plant_chunks(const map_folder& map, const map_root& root, const asset_graph& assets, folder_reading& reading,
                        folder_budget& budget);
    folder_plant_chunks(const folder_plant_chunks&) = delete;
    folder_plant_chunks& operator=(const folder_plant_chunks&) = delete;
    ~folder_plant_chunks() { budget_.release(charged_); }

    /// What a layer takes with its lists.
    [[nodiscard]] static std::uint64_t bytes_of(const foliage::layer& layer) noexcept;
    /// A layer of the map with its number. Null when the map has none of this name.
    [[nodiscard]] const foliage::layer* layer(std::string_view id) const noexcept;
    /// The place of a layer in map.json. Nothing for a number that no layer has.
    [[nodiscard]] std::optional<std::size_t> place_of(std::int64_t number) const noexcept;
    /// Null when no plant grows there.
    [[nodiscard]] row_answer<const folder_chunk*> chunk(std::string_view layer, foliage::coord key);
    /// The chunk with the name that a scene gives it, which is layer/x/z.
    [[nodiscard]] row_answer<const folder_chunk*> named(std::string_view id);
    /// The chunks whose plants can touch a box.
    [[nodiscard]] row_answer<std::vector<const folder_chunk*>> touching(const scene_box& box);

  private:
    struct known_layer {
        foliage::layer raster;
        const settings_layer* settings;
        /// How far a plant of the layer reaches from its root.
        std::optional<double> reach;
    };

    [[nodiscard]] known_layer* known(std::string_view id) noexcept;
    /// The plants of a layer in a region. Null when the region has none.
    [[nodiscard]] row_answer<const plants_piece*> piece(const known_layer& layer, square_place region) const;
    [[nodiscard]] const folder_chunk* made(known_layer& layer, const plant_row& row);
    [[nodiscard]] double reach_of(known_layer& layer) const;
    void charge(std::uint64_t bytes);

    const map_folder& map_;
    const asset_graph& assets_;
    folder_reading& reading_;
    folder_budget& budget_;
    std::vector<known_layer> layers_;
    /// By layer number, z and x.
    std::vector<std::unique_ptr<const folder_chunk>> chunks_;
    std::uint64_t charged_ = 0;
    std::uint64_t lists_ = 0;
};

} // namespace khaoz::worlddata::map
