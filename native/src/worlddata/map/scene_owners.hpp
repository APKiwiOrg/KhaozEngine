#pragma once

#include "effective_authored.hpp"
#include "ground_lattice.hpp"
#include "map_tile_content.hpp"
#include "scene_bounds.hpp"
#include "scene_dependencies.hpp"
#include "scene_roofs.hpp"

#include <array>
#include <map>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct scene_observer;

struct scene_key_less {
    bool operator()(scene_dependency_key left, scene_dependency_key right) const noexcept;
};

struct scene_resource {
    scene_dependency_key key;
    map_tile_coord storage;
    /// Empty for a group that a window finds only through its links and rooms.
    std::optional<scene_box> bounds;
    std::string digest;
    std::vector<scene_dependency_key> dependencies;
    std::optional<std::string_view> owner;
};

struct scene_marker_seat {
    std::string_view id;
    prefab_vector position;
    std::optional<effective_transform> pose;
};

/// A footprint of a placed building whose floor or ceiling is ground of the map.
struct scene_built_footprint {
    std::string_view id;
    patch_key_view lattice;
    std::vector<std::int32_t> cells;
    /// The floor and the ceiling. One that is no ground of the map is empty. From a part of a map also those that no
    /// object of the part has.
    std::array<std::string_view, 2> bounds{};
    /// The place of a lattice that the map does not have.
    ground_frame frame = imported_metre_centimetre;
    std::optional<effective_transform> pose{};
};

struct scene_owner {
    map_tile_coord storage;
    std::optional<prefab_placement> placement;
    std::vector<prefab_attachment_transfer> attachments;
    std::vector<standalone_transform> transforms;
    const prefab_instance* instance = nullptr;
    const prefab_light* light = nullptr;
    const prefab_marker* marker = nullptr;
    const prefab_roof_link* roof_link = nullptr;
    const prefab_roof_group* roof_group = nullptr;
    const water_body* water = nullptr;
    std::span<const water_medium> media;
    std::vector<scene_dependency_key> resources;
    std::vector<std::string_view> owner_edges;
    std::vector<std::pair<double, double>> placement_seats;
    std::vector<scene_marker_seat> marker_seats;
    /// The storeys that its rooms name, when only a part of the map was there.
    std::vector<std::string_view> storeys;
    /// The floors without cells, when only a part of the map was there, and the box of everything in the owner that has
    /// one of its own. Such a floor looks there for the floor that it paints, as in a scene of the whole map.
    std::vector<std::string_view> bare_floors;
    std::optional<scene_box> bare_area;
    std::vector<scene_built_footprint> footprints;

    [[nodiscard]] effective_authored_rows input() const noexcept;
};

[[nodiscard]] effective_authored_rows empty_scene_input() noexcept;

class scene_owners {
  public:
    using owner_map = std::map<std::string, scene_owner, ordinal_less>;
    using row_map = std::map<scene_dependency_key, scene_resource, scene_key_less>;
    using pose_map = std::map<scene_dependency_key, effective_transform, scene_key_less>;
    /// The patch of each record on the map's own surfaces.
    using record_places = std::map<std::string_view, patch_key_view, ordinal_less>;

    [[nodiscard]] std::string_view text(std::string_view value);
    [[nodiscard]] scene_dependency_key key(scene_dependency_key value);
    [[nodiscard]] std::pair<std::string_view, scene_owner&> start(scene_dependency_key name, map_tile_coord storage);
    void add_native(scene_dependency_key key, map_tile_coord storage, scene_box bounds, std::string_view digest);
    void add_owned(scene_owner& owner, std::string_view id, scene_dependency_key key, std::optional<scene_box> bounds,
                   std::span<const scene_dependency_key> dependencies, std::string digest);
    void complete_edges(const record_places& records, const scene_observer& observer);

    owner_map owners;
    row_map rows;
    pose_map poses;
    std::vector<scene_dependency_key> encounter;
    std::set<std::string_view, ordinal_less> required_assets;
    std::set<scene_dependency_key, scene_key_less> globals;
    std::map<std::string_view, std::pair<const foliage::layer*, foliage::coord>, ordinal_less> foliage_chunks;
    std::map<scene_dependency_key, std::vector<const prefab_reference*>, scene_key_less> roof_annotations;
    scene_roofs roofs;

  private:
    std::set<std::string, ordinal_less> strings_;
};

} // namespace khaoz::worlddata::map
