#pragma once

#include "scene_owners.hpp"
#include "scene_plants.hpp"
#include "scene_spatial_index.hpp"
#include "stored_ground.hpp"
#include "verified_assets.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

namespace foliage {
class density_source;
}

class map_root;
class open_map;
enum class scene_channels : std::uint8_t;
struct scene_refused;
struct scene_painter;
class scene_ground_search;

/// A patch of the map under the name that a scene gives it.
struct scene_patch {
    std::string_view id;
    patch_key_view key;
    surface_slot_rect cells;
};

struct scene_chunk {
    const foliage::layer* layer;
    foliage::coord key;
};

/// How many things the whole map has.
struct scene_whole_counts {
    std::size_t owners;
    std::size_t chunks;
    std::size_t patches;
};

/// What a window may ask of its map. Every answer points into the source, and an empty one means that the map has
/// nothing there.
class scene_source {
  public:
    scene_source() = default;
    scene_source(const scene_source&) = delete;
    scene_source& operator=(const scene_source&) = delete;
    virtual ~scene_source() = default;

    /// What map.json says.
    [[nodiscard]] virtual const std::shared_ptr<const map_root>& root() const noexcept = 0;
    [[nodiscard]] virtual const std::shared_ptr<const stored_ground>& ground() const noexcept = 0;
    /// Ends the window when the map has another revision than the one that this source was made from. A map of format 9
    /// is compared through its open map, a map folder by itself.
    virtual void compare_manifest(const open_map* map) const = 0;
    [[nodiscard]] virtual const verified_assets& assets() const noexcept = 0;
    [[nodiscard]] virtual std::shared_ptr<const verified_assets> assets_owner() const noexcept = 0;
    [[nodiscard]] virtual std::string_view digest() const noexcept = 0;
    [[nodiscard]] virtual std::string_view root_digest() const noexcept = 0;
    /// Why this source could not read on, or null. Format 9 reads everything that a scene needs before it is made.
    [[nodiscard]] virtual const scene_refused* ended() const noexcept { return nullptr; }
    /// Nothing from a source that never counts the whole map.
    [[nodiscard]] virtual std::optional<scene_whole_counts> whole_counts() const noexcept = 0;

    [[nodiscard]] virtual const scene_resource* row(scene_dependency_key key) const = 0;
    [[nodiscard]] virtual const scene_owner* owner(std::string_view id) const = 0;
    [[nodiscard]] virtual std::optional<scene_patch> patch(std::string_view id) const = 0;
    [[nodiscard]] virtual std::vector<patch_key_view> patches_of(std::string_view surface) const = 0;
    /// The patches of a floor whose slots lie in one of these and that the source can read, in the order of their keys.
    [[nodiscard]] virtual std::vector<patch_key_view> patches_in(std::string_view surface,
                                                                 std::span<const surface_slot_rect> slots) const = 0;
    /// Null for a floor that is not the map's own.
    [[nodiscard]] virtual const map_surface* surface(std::string_view id) const = 0;
    /// The patch in which a record stands.
    [[nodiscard]] virtual std::optional<patch_key_view> record(std::string_view id) const = 0;
    /// The transform that the map gives a floor or a record.
    [[nodiscard]] virtual const standalone_transform* pose(scene_dependency_key key) const = 0;
    /// Every storey of the map. Nothing from a source that finds them by the names in the records of a window.
    [[nodiscard]] virtual std::optional<std::span<const prefab_storey>> storeys() const noexcept = 0;
    /// The storey of the map with this name, or null.
    [[nodiscard]] virtual const prefab_storey* storey(std::string_view id) const = 0;
    /// Whether the name belongs to the whole map and to no owner.
    [[nodiscard]] virtual bool is_global(scene_dependency_key key) const = 0;
    /// The rows that touch a box, in the order of their keys. The channels are those of every kind of row that the
    /// filter can accept. Visits grows by the work of the question.
    [[nodiscard]] virtual std::vector<scene_dependency_key> touching(scene_box box, scene_channels channels,
                                                                     scene_row_filter filter, std::size_t maximum,
                                                                     std::uint64_t& visits) const = 0;
    /// The floors, patches and records that a window finds by the rule of the last search, in the order of their keys.
    [[nodiscard]] virtual std::vector<scene_dependency_key>
    found_by(const scene_ground_search& window, std::size_t maximum, std::uint64_t& visits) const = 0;
    /// The paint that can lie on a painted cell near this window, the same floor more than once too. Whoever asks
    /// compares the cells and leaves the rest.
    [[nodiscard]] virtual std::vector<scene_painter> painters_near(const membership_rect& window) const = 0;

    /// The rows by which the map itself says that this is a roof.
    [[nodiscard]] virtual std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const = 0;
    [[nodiscard]] virtual const scene_roofs& map_roofs() const = 0;

    /// What plants make room for.
    [[nodiscard]] virtual const scene_plants& foliage_metadata() const = 0;
    [[nodiscard]] virtual std::optional<scene_chunk> chunk(std::string_view id) const = 0;
    /// The density of the plants, or null for a map without plants.
    [[nodiscard]] virtual const foliage::density_source* foliage_source() const noexcept = 0;
};

} // namespace khaoz::worlddata::map
