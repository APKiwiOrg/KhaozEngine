#include "interior_volumes.hpp"

#include "../json/dotnet_number_text.hpp"
#include "channel_text.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "placement.hpp"
#include "row_tally.hpp"

#include <algorithm>
#include <array>
#include <bitset>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

#include <fast_float/fast_float.h>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::size_t region_tiles = std::size_t{region_edge} * region_edge;

/// The order of the rows: by z, then x.
struct row_order {
    bool operator()(region_coord left, region_coord right) const noexcept {
        return std::pair(left.rz, left.rx) < std::pair(right.rz, right.rx);
    }
};
template <class Value> using by_region = std::map<region_coord, Value, row_order>;

/// The indoor tiles of the world, as bits by region and plane.
class indoor_tiles {
  public:
    explicit indoor_tiles(std::int32_t planes) : planes_(static_cast<std::size_t>(std::max(planes, 0))) {}

    void add(region_coord region, std::int32_t plane, std::size_t index) {
        layers_of(region).at(static_cast<std::size_t>(plane)).set(index);
    }
    void remove(tile_coord tile) {
        layers_of(region_of(tile.x, tile.z)).at(static_cast<std::size_t>(tile.plane)).reset(index_of(tile));
    }

    [[nodiscard]] bool contains(tile_coord tile) const {
        const auto found = regions_.find(region_of(tile.x, tile.z));
        const auto plane = static_cast<std::size_t>(static_cast<std::uint32_t>(tile.plane));
        return found != regions_.end() && plane < planes_ && found->second[plane].test(index_of(tile));
    }

    using layers = std::vector<std::bitset<region_tiles>>;
    [[nodiscard]] const by_region<layers>& regions() const noexcept { return regions_; }

  private:
    static std::size_t index_of(tile_coord tile) noexcept { return static_cast<std::size_t>(local_index(tile)); }
    layers& layers_of(region_coord region) { return regions_.try_emplace(region, planes_).first->second; }

    std::size_t planes_;
    by_region<layers> regions_;
};

indoor_tiles read_indoor_tiles(const product_view& view, product_outcome& outcome) {
    indoor_tiles indoor(view.geometry.plane_count);
    for (const auto region : view.order) {
        const auto* body = view.resident(region);
        // The origin of a key past the tile range wraps, so its tiles lie in another region.
        const auto origin = region_origin(view, region);
        const auto home = region_of(origin.x, origin.z);
        for (std::int32_t plane = 0; body && plane < view.geometry.plane_count; ++plane) {
            const auto* data = plane_at(*body, plane, outcome);
            if (!data)
                return indoor;
            if (!data->settings)
                continue;
            const auto& settings = *data->settings;
            if (settings.size() != region_tiles) {
                fail(outcome, {KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE,
                               KHAOZ_TILES_OUTCOME_FIELD_SETTINGS, region, plane,
                               static_cast<std::uint32_t>(std::min(settings.size(), region_tiles))});
                return indoor;
            }
            for (std::size_t index = 0; index < region_tiles; ++index)
                if ((settings[index] & tile_setting::Indoors) != 0)
                    indoor.add(home, plane, index);
        }
    }
    return indoor;
}

/// Every object of the world whose key resolves, by id and then in the order of the document.
std::vector<attached_object> resolved_objects(const product_view& view, product_outcome& outcome) {
    std::vector<attached_object> found;
    for (const auto region : view.order) {
        const auto* body = view.resident(region);
        for (std::size_t slot = 0; body && slot < object_count(*body); ++slot) {
            const auto held = object_at(*body, slot, outcome);
            if (!held)
                return {};
            if (const auto* archetype = find_archetype(*view.catalog, borrowed(held).archetype_id))
                found.push_back({held, archetype});
        }
    }
    std::ranges::stable_sort(found, {}, [](const attached_object& placed) { return borrowed(placed.object).id; });
    return found;
}

/// The edges of a tile in the order in which a quarter turn moves a wall: west, north, east, south.
struct edge_step {
    std::int32_t dx, dz;
};
constexpr std::array<edge_step, 4> edge_steps{{{-1, 0}, {0, 1}, {1, 0}, {0, -1}}};
constexpr std::size_t opposite(std::size_t edge) noexcept { return (edge + 2) % edge_steps.size(); }

/// The tile behind an edge, or nothing past the last tile of the world.
std::optional<tile_coord> tile_behind(tile_coord tile, std::size_t edge) {
    const auto [dx, dz] = edge_steps.at(edge);
    const auto x = far_edge(tile.x, dx), z = far_edge(tile.z, dz);
    return x && z ? std::optional(tile_coord{*x, *z, tile.plane}) : std::nullopt;
}

using edge_set = std::bitset<edge_steps.size()>;

/// Empty for a diagonal wall, which stands on no edge.
edge_set edges_of(const attached_object& wall) {
    const auto turn = static_cast<std::uint32_t>(borrowed(wall.object).rotation) % edge_steps.size();
    edge_set edges;
    if (wall.archetype->collision == collision_kind::diagonal)
        return edges;
    edges.set(turn);
    if (wall.archetype->collision == collision_kind::wall_corner)
        edges.set((turn + 1) % edge_steps.size());
    return edges;
}

tile_coord tile_of(const object_ref& object) noexcept { return {object.x, object.z, object.plane}; }

/// Finds the walls that make their tile unsafe.
class wall_check {
  public:
    wall_check(const indoor_tiles& indoor, const std::vector<attached_object>& walls) : indoor_(indoor) {
        for (const auto& wall : walls)
            edges_[place_of(tile_of(borrowed(wall.object)))] |= edges_of(wall);
    }

    /// A wall is unsafe when the ground behind it is outside and no wall closes that side. A diagonal one needs indoor
    /// ground on all four sides.
    [[nodiscard]] std::optional<unsafe_wall_reason> fault_of(const attached_object& wall) const {
        const auto tile = tile_of(borrowed(wall.object));
        if (!indoor_.contains(tile))
            return std::nullopt;
        const bool diagonal = wall.archetype->collision == collision_kind::diagonal;
        const auto own = edges_of(wall);
        for (std::size_t edge = 0; edge < edge_steps.size(); ++edge) {
            if (!diagonal && !own.test(edge))
                continue;
            const auto behind = tile_behind(tile, opposite(edge));
            if (behind && indoor_.contains(*behind))
                continue;
            if (diagonal)
                return unsafe_wall_reason::DiagonalWall;
            if (!is_walled(tile, opposite(edge)))
                return unsafe_wall_reason::InnerEdge;
        }
        return std::nullopt;
    }

  private:
    using place = std::tuple<std::int32_t, std::int32_t, std::int32_t>;
    static place place_of(tile_coord tile) noexcept { return {tile.plane, tile.z, tile.x}; }

    [[nodiscard]] bool holds(tile_coord tile, std::size_t edge) const {
        const auto found = edges_.find(place_of(tile));
        return found != edges_.end() && found->second.test(edge);
    }
    /// Both tiles at an edge own a wall on it.
    [[nodiscard]] bool is_walled(tile_coord tile, std::size_t edge) const {
        const auto behind = tile_behind(tile, edge);
        return holds(tile, edge) || (behind && holds(*behind, opposite(edge)));
    }

    const indoor_tiles& indoor_;
    std::map<place, edge_set> edges_;
};

/// The double that the shortest decimal text of a float stands for, so 1.2F gives 1.2.
double decimal_value(const fp::FpScope& scope, float value) {
    std::string text;
    json::append_number(scope, text, value);
    double parsed = 0.0;
    static_cast<void>(fast_float::from_chars(text.data(), text.data() + text.size(), parsed));
    return parsed;
}

/// The cells of an interior window, which divide a tile evenly. The tile size is finite and positive.
class cell_lattice {
  public:
    cell_lattice(const fp::FpScope& scope, float tile_size) {
        constexpr double widest_cell = 0.25;
        const double size = decimal_value(scope, tile_size);
        cell_metres_ = static_cast<float>(size / std::ceil(size / widest_cell));
        cells_per_tile_ = std::nearbyint(double{tile_size} / double{cell_metres_});
    }

    [[nodiscard]] float cell_metres() const noexcept { return cell_metres_; }

    [[nodiscard]] tile_sides sides_of(const tile_rectangle& tiles) const noexcept {
        return {metres_at(tiles.x), metres_at(std::int64_t{tiles.x} + tiles.width),
                metres_at(-(std::int64_t{tiles.z} + tiles.height)), metres_at(-std::int64_t{tiles.z})};
    }

  private:
    /// The index of the cell rounds once, and its product with the cell size once more.
    [[nodiscard]] float metres_at(std::int64_t tile) const noexcept {
        const double index = static_cast<double>(tile) * cells_per_tile_;
        return static_cast<float>(index * double{cell_metres_});
    }

    float cell_metres_;
    double cells_per_tile_;
};

/// The storeys of one tile from its lowest indoor plane to the last before a gap.
struct storeys {
    std::int32_t lowest = 0, top = 0;
    bool indoor = false, takes_roofs = false;
    bool operator==(const storeys&) const = default;
};

/// One rectangle of tiles with equal storeys.
struct room {
    tile_rectangle tiles;
    storeys planes;
};

/// Divides the indoor tiles into rooms.
class room_plan {
  public:
    room_plan(const product_view& view, const indoor_tiles& indoor, product_outcome& outcome) {
        for (const auto& [region, layers] : indoor.regions()) {
            auto& columns = regions_[region];
            for (std::size_t index = 0; index < region_tiles; ++index)
                columns.set(index, storeys_at(view, layers, region, index, outcome));
        }
    }

    /// Takes the rooms by z, then x of their first tile. Each one grows east and then north.
    [[nodiscard]] std::vector<room> take_rooms() {
        std::vector<room> rooms;
        for (auto band = regions_.begin(); band != regions_.end();) {
            const auto end =
                std::find_if(band, regions_.end(), [&](const auto& entry) { return entry.first.rz != band->first.rz; });
            for (std::int32_t z = 0; z < region_edge; ++z)
                for (auto region = band; region != end; ++region)
                    for (std::int32_t x = 0; x < region_edge; ++x)
                        if (region->second.at(static_cast<std::size_t>(local_index({x, z, 0}))).indoor)
                            rooms.push_back(
                                take(region->first.rx * region_edge + x, region->first.rz * region_edge + z));
            band = end;
        }
        return rooms;
    }

  private:
    /// The storeys of each tile of one region. Few kinds occur, so a tile holds the number of its kind.
    class region_columns {
      public:
        [[nodiscard]] const storeys& at(std::size_t index) const { return kinds_[numbers_[index]]; }
        void set(std::size_t index, const storeys& value) {
            const auto known = std::ranges::find(kinds_, value);
            numbers_[index] = static_cast<std::uint16_t>(known - kinds_.begin());
            if (known == kinds_.end())
                kinds_.push_back(value);
        }
        void clear(std::size_t index) { numbers_[index] = 0; }

      private:
        std::vector<std::uint16_t> numbers_ = std::vector<std::uint16_t>(region_tiles);
        std::vector<storeys> kinds_{storeys{}};
    };

    static storeys storeys_at(const product_view& view, const indoor_tiles::layers& layers, region_coord region,
                              std::size_t index, product_outcome& outcome) {
        const auto lowest = std::ranges::find_if(layers, [&](const auto& layer) { return layer.test(index); });
        if (lowest == layers.end())
            return {};
        const auto gap = std::find_if(lowest, layers.end(), [&](const auto& layer) { return !layer.test(index); });
        storeys found{static_cast<std::int32_t>(lowest - layers.begin()),
                      static_cast<std::int32_t>(gap - layers.begin()) - 1, true, true};
        const auto local = static_cast<std::int32_t>(index);
        const auto x = region.rx * region_edge + local % region_edge, z = region.rz * region_edge + local / region_edge;
        // The stored settings decide here, so a tile that a wall excludes still keeps the roofs of a lower room away.
        for (auto plane = found.top + 1; plane < view.geometry.plane_count && found.takes_roofs; ++plane)
            found.takes_roofs = (tile_value(view, {x, z, plane}, settings_layer, outcome) & tile_setting::Indoors) == 0;
        return found;
    }

    /// None outside the regions with indoor tiles and past the last tile of the world.
    [[nodiscard]] storeys planes_at(std::int64_t x, std::int64_t z) const {
        if (!std::in_range<std::int32_t>(x) || !std::in_range<std::int32_t>(z))
            return {};
        const tile_coord tile{static_cast<std::int32_t>(x), static_cast<std::int32_t>(z), 0};
        const auto found = regions_.find(region_of(tile.x, tile.z));
        return found == regions_.end() ? storeys{} : found->second.at(static_cast<std::size_t>(local_index(tile)));
    }

    room take(std::int32_t x, std::int32_t z) {
        const auto planes = planes_at(x, z);
        const auto matches = [&](std::int64_t at_x, std::int64_t at_z) { return planes_at(at_x, at_z) == planes; };
        std::int32_t width = 1, height = 1;
        while (matches(std::int64_t{x} + width, z))
            ++width;
        const auto row_matches = [&](std::int64_t row) {
            for (std::int64_t column = x; column < std::int64_t{x} + width; ++column)
                if (!matches(column, row))
                    return false;
            return true;
        };
        while (row_matches(std::int64_t{z} + height))
            ++height;
        for (std::int64_t row = z; row < std::int64_t{z} + height; ++row)
            for (std::int64_t column = x; column < std::int64_t{x} + width; ++column) {
                const tile_coord tile{static_cast<std::int32_t>(column), static_cast<std::int32_t>(row), 0};
                regions_.at(region_of(tile.x, tile.z)).clear(static_cast<std::size_t>(local_index(tile)));
            }
        return {{x, z, width, height}, planes};
    }

    by_region<region_columns> regions_;
};

/// The lowest corner of the tiles, far edges included. A corner past the last tile is the first one at the other end,
/// as in the Height channel.
float lowest_metres(const fp::FpScope& scope, const product_view& view, const tile_rectangle& tiles, std::int32_t plane,
                    product_outcome& outcome) {
    auto lowest = std::numeric_limits<float>::infinity();
    for (std::int32_t z = 0; z <= tiles.height; ++z)
        for (std::int32_t x = 0; x <= tiles.width; ++x) {
            const auto corner =
                legacy_corner(scope, view, {wrap_add(tiles.x, x), wrap_add(tiles.z, z), plane}, outcome);
            if (outcome.failed())
                return 0.0F;
            lowest = minimum_f32(lowest, corner.height_metres);
        }
    return lowest;
}

/// Whether two rectangles share a tile. One with a size of zero or below has none.
bool share_a_tile(const tile_rectangle& left, const tile_rectangle& right) noexcept {
    const auto overlap = [](std::int64_t a, std::int32_t a_size, std::int64_t b, std::int32_t b_size) {
        return std::min(a + a_size, b + b_size) > std::max(a, b);
    };
    return overlap(left.x, left.width, right.x, right.width) && overlap(left.z, left.height, right.z, right.height);
}

/// Owns the tables of the product and fills them.
class interior_tables {
  public:
    explicit interior_tables(std::uint64_t generation) noexcept { interiors.generation = generation; }
    interior_tables(const interior_tables&) = delete;
    interior_tables& operator=(const interior_tables&) = delete;

    /// Stops at the first failure.
    void fill(const fp::FpScope& scope, const product_view& view, product_outcome& outcome) {
        auto indoor = read_indoor_tiles(view, outcome);
        const auto objects = resolved_objects(view, outcome);
        if (outcome.failed())
            return;
        const cell_lattice lattice(scope, view.geometry.tile_size);
        interiors.cell_metres = lattice.cell_metres();
        // The table keeps the units of every key, so it goes before the product is held.
        key_texts texts(text_);
        exclude_walls(objects, lattice, indoor, texts);
        add_roofs(scope, view, objects, lattice, texts, outcome);
        if (!outcome.failed())
            add_volumes(scope, view, room_plan(view, indoor, outcome).take_rooms(), lattice, outcome);
        interiors.volumes = volumes_;
        interiors.roof_references = references_;
        interiors.roofs = roofs_;
        interiors.unsafe_walls = walls_;
        interiors.text_utf16le = text_;
    }

    world_interiors interiors{};

  private:
    /// Judges every wall against the stored tiles and only then takes the unsafe ones out.
    void exclude_walls(const std::vector<attached_object>& objects, const cell_lattice& lattice, indoor_tiles& indoor,
                       key_texts& texts) {
        std::vector<attached_object> walls;
        std::ranges::copy_if(objects, std::back_inserter(walls), [](const attached_object& placed) {
            const auto kind = placed.archetype->collision;
            return kind == collision_kind::wall || kind == collision_kind::wall_corner ||
                   kind == collision_kind::diagonal;
        });
        const wall_check check(indoor, walls);
        for (const auto& wall : walls)
            if (const auto reason = check.fault_of(wall)) {
                const auto object = borrowed(wall.object);
                walls_.push_back({object.id, texts.range_of(object.archetype_id), tile_of(object),
                                  lattice.sides_of({object.x, object.z, 1, 1}), *reason});
            }
        for (const auto& wall : walls_)
            indoor.remove(wall.tile);
    }

    void add_roofs(const fp::FpScope& scope, const product_view& view, const std::vector<attached_object>& objects,
                   const cell_lattice& lattice, key_texts& texts, product_outcome& outcome) {
        struct archetype_texts {
            text_range id, mesh;
        };
        std::map<const catalog_archetype*, archetype_texts> named;
        for (const auto& [held, archetype] : objects) {
            if (!archetype->is_roof)
                continue;
            const auto object = borrowed(held);
            const auto [names, is_new] = named.try_emplace(archetype);
            if (is_new)
                names->second = {texts.range_of(archetype->id), texts.range_of(archetype->mesh_ref)};
            const auto size = rotated_dimensions(*archetype, object.rotation);
            const auto placed = placement_matrix(scope, view, {*archetype, object}, outcome);
            if (outcome.failed())
                return;
            roofs_.push_back({object.id, texts.range_of(object.archetype_id), names->second.id, names->second.mesh,
                              tile_of(object), size.x, size.z,
                              lattice.sides_of({object.x, object.z, size.x, size.z}), placed});
        }
    }

    void add_volumes(const fp::FpScope& scope, const product_view& view, const std::vector<room>& rooms,
                     const cell_lattice& lattice, product_outcome& outcome) {
        for (const auto& [tiles, planes] : rooms) {
            const auto above = planes.top + 1;
            interior_volume row{};
            row.tiles = tiles;
            row.sides = lattice.sides_of(tiles);
            row.lowest_plane = planes.lowest;
            row.top_plane = planes.top;
            row.floor_y_metres = lowest_metres(scope, view, tiles, planes.lowest, outcome);
            row.ceiling_y_metres =
                above < view.geometry.plane_count
                    ? lowest_metres(scope, view, tiles, above, outcome)
                    : lowest_metres(scope, view, tiles, planes.top, outcome) + view.geometry.plane_height;
            if (outcome.failed())
                return;
            row.roof_offset = narrow_count(references_.size());
            for (std::size_t i = 0; planes.takes_roofs && i < roofs_.size(); ++i) {
                const auto& roof = roofs_[i];
                const auto& anchor = roof.anchor_tile;
                if (anchor.plane == above &&
                    share_a_tile({anchor.x, anchor.z, roof.rotated_size_x, roof.rotated_size_z}, tiles))
                    references_.push_back(narrow_count(i));
            }
            row.roof_count = narrow_count(references_.size()) - row.roof_offset;
            volumes_.push_back(row);
        }
    }

    std::vector<interior_volume> volumes_;
    std::vector<std::uint32_t> references_;
    std::vector<interior_roof> roofs_;
    std::vector<unsafe_wall> walls_;
    std::vector<std::uint8_t> text_;
};

} // namespace

std::shared_ptr<const world_interiors> build_world_interiors(const fp::FpScope& scope, const product_view& view,
                                                             std::uint64_t generation, product_outcome& outcome) {
    const auto built = std::make_shared<interior_tables>(generation);
    built->fill(scope, view, outcome);
    if (outcome.failed())
        return nullptr;
    return {built, &built->interiors};
}

} // namespace khaoz::worlddata::tiles
