#pragma once

#include "admission.hpp"
#include "catalog.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "region_things.hpp"
#include "resident_order.hpp"
#include "tile_math.hpp"

#include <array>
#include <atomic>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Each need includes the one before it.
enum class product_need : std::uint8_t { world, catalog, clearance };

/// The first gap that keeps a product from reading a version. `field` names it for every incomplete read.
struct product_check {
    khaoz_tiles_admission_result value{};
    std::optional<khaoz_tiles_admission_reason> reason;
    std::optional<region_coord> region;
    std::optional<std::int32_t> plane;
    std::string_view field;
};

[[nodiscard]] product_check admit_product(const version& snapshot, const khaoz_tiles_read_context& context,
                                          product_need need);

/// Checks the version's family, geometry, resident order and resident bodies.
[[nodiscard]] product_check check_complete(const version& snapshot);

struct tile_geometry {
    float tile_size;
    std::int32_t plane_count;
    float plane_height;
};

/// The lookups of one call. A region and its eight neighbours never share a slot. Regions that do displace each other.
class region_memo {
  public:
    struct entry {
        region_coord region;
        /// Holds null for a region without a body.
        std::optional<const region_block*> body;
        std::optional<std::uint32_t> membership;
    };

    [[nodiscard]] entry& at(region_coord region) noexcept {
        const auto column = static_cast<std::uint32_t>(region.rx) % side;
        const auto row = static_cast<std::uint32_t>(region.rz) % side;
        auto& slot = slots_[row * side + column];
        if (slot.region != region)
            slot = {region, std::nullopt, std::nullopt};
        return slot;
    }

  private:
    static constexpr std::uint32_t side = 4;
    std::array<entry, std::size_t{side} * side> slots_{};
};

/// Caches resident bodies while the owning version is held across concurrent reads.
class resident_read_cache {
  public:
    [[nodiscard]] const region_block* find(const version& snapshot, region_coord coord) const {
        constexpr auto mask = side - 1;
        const auto col = static_cast<unsigned>(coord.rx) & mask, row = static_cast<unsigned>(coord.rz) & mask;
        auto& entry = regions_[row * side + col];
        const auto* body = entry.load(std::memory_order_relaxed);
        if (body && body->coord == coord)
            return body;
        body = find_region(snapshot, coord);
        if (body)
            entry.store(body, std::memory_order_relaxed);
        return body;
    }

  private:
    static constexpr auto side = 4U;
    mutable std::array<std::atomic<const region_block*>, std::size_t{side} * side> regions_{};
};

/// Borrows one admitted version, which must outlive the view. A view belongs to one call on one thread.
struct product_view {
    const version* snapshot;
    tile_geometry geometry;
    resident_order_view order;
    /// Null unless the need includes it.
    const catalog_data* catalog;
    /// Null when the settings are cleared or the need leaves them out.
    const manifest_clearance* clearance;
    mutable region_memo seen;
    const resident_read_cache* resident_cache = nullptr;

    [[nodiscard]] const region_block* resident(region_coord coord) const;
    /// KHAOZ_TILES_RESIDENT, KHAOZ_TILES_UNLOADED or KHAOZ_TILES_ABSENT.
    [[nodiscard]] std::uint32_t membership(region_coord coord) const;
};

[[nodiscard]] product_view product_view_of(const version& snapshot, product_need need);

[[nodiscard]] const catalog_material* find_material(const catalog_data& rows, std::uint16_t key);
/// A null or empty key resolves to nothing, as the managed lookup does.
[[nodiscard]] const catalog_archetype* find_archetype(const catalog_data& rows, const text_ref& key);
[[nodiscard]] const catalog_archetype* find_archetype(const catalog_data& rows, const nullable_manifest_text& key);

/// What the managed read would have thrown once it reached this value.
struct product_outcome {
    khaoz_tiles_outcome_kind kind = KHAOZ_TILES_OUTCOME_NONE;
    khaoz_tiles_outcome_parameter parameter = KHAOZ_TILES_PARAMETER_NONE;
    khaoz_tiles_outcome_field field = KHAOZ_TILES_OUTCOME_FIELD_NONE;
    std::optional<region_coord> region;
    std::optional<std::int32_t> plane;
    /// A layer element, a slot, or the refused growth of a rectangle in tiles.
    std::optional<std::uint32_t> index;

    [[nodiscard]] bool failed() const noexcept { return kind != KHAOZ_TILES_OUTCOME_NONE; }
    bool operator==(const product_outcome&) const = default;
};

/// Records a failure unless an earlier one is already held.
void fail(product_outcome& outcome, const product_outcome& next) noexcept;
void fail_argument(product_outcome& outcome, khaoz_tiles_outcome_parameter parameter,
                   std::optional<std::int32_t> plane = std::nullopt) noexcept;

/// The document plane check, which the managed read makes before it looks for a region.
[[nodiscard]] bool check_plane(const product_view& view, std::int32_t plane, product_outcome& outcome) noexcept;
[[nodiscard]] const region_plane* plane_at(const region_block& body, std::int32_t plane,
                                           product_outcome& outcome) noexcept;
[[nodiscard]] object_handle object_at(const region_block& body, std::size_t slot, product_outcome& outcome) noexcept;

/// Records a failure for an index past the end of a present layer.
[[nodiscard]] bool check_element(const region_block& body, std::int32_t plane, khaoz_tiles_outcome_field layer,
                                 std::int32_t index, std::size_t count, product_outcome& outcome) noexcept;

/// The height a plane stores at a resolved corner. Nothing means an unallocated layer unless a failure is recorded.
[[nodiscard]] std::optional<std::int16_t> stored_height(const region_block& body, std::int32_t plane,
                                                        std::int32_t index, product_outcome& outcome) noexcept;

/// A layer with a plain getter. Heights, the only signed layer, need the corner's owner and the plane lift.
template <std::unsigned_integral T> struct tile_layer {
    std::optional<layer<T>> region_plane::* values;
    khaoz_tiles_outcome_field field;
};

inline constexpr tile_layer<std::uint16_t> underlay_layer{&region_plane::underlay, KHAOZ_TILES_OUTCOME_FIELD_UNDERLAY};
inline constexpr tile_layer<std::uint16_t> overlay_layer{&region_plane::overlay, KHAOZ_TILES_OUTCOME_FIELD_OVERLAY};
inline constexpr tile_layer<std::uint8_t> overlay_shape_layer{&region_plane::overlay_shape,
                                                              KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE};
inline constexpr tile_layer<std::uint8_t> overlay_rotation_layer{&region_plane::overlay_rotation,
                                                                 KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_ROTATION};
inline constexpr tile_layer<std::uint8_t> settings_layer{&region_plane::settings, KHAOZ_TILES_OUTCOME_FIELD_SETTINGS};

/// Row-major tile index within the owning region.
[[nodiscard]] std::int32_t local_index(tile_coord tile) noexcept;

/// An unallocated layer reads as zero. A present one fails only at an index past its end.
template <class T>
[[nodiscard]] T layer_value(const region_block& body, std::int32_t plane, tile_layer<T> layer, std::int32_t index,
                            product_outcome& outcome) noexcept {
    const auto* data = plane_at(body, plane, outcome);
    if (!data)
        return {};
    const auto& values = data->*layer.values;
    if (!values || !check_element(body, plane, layer.field, index, values->size(), outcome))
        return {};
    return (*values)[static_cast<std::size_t>(index)];
}

/// The managed getter of an unsigned layer: document plane, region, region plane, then element.
template <class T>
[[nodiscard]] T tile_value(const product_view& view, tile_coord tile, tile_layer<T> layer, product_outcome& outcome) {
    if (!check_plane(view, tile.plane, outcome))
        return {};
    const auto* body = view.resident(region_of(tile.x, tile.z));
    return body ? layer_value(*body, tile.plane, layer, local_index(tile), outcome) : T{};
}

/// Exclusive far edges. Read them in the order the managed loop does, since the first one out of range is reported.
[[nodiscard]] std::int32_t rect_x1(const tile_rect& rect, std::optional<region_coord> region,
                                   product_outcome& outcome) noexcept;
[[nodiscard]] std::int32_t rect_z1(const tile_rect& rect, std::optional<region_coord> region,
                                   product_outcome& outcome) noexcept;

} // namespace khaoz::worlddata::tiles
