#include "collision_bake.hpp"

#include "collision_map.hpp"
#include "movement.hpp"

#include <algorithm>
#include <array>
#include <memory>
#include <span>
#include <stdexcept>
#include <unordered_map>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using namespace collision_flag;

/// The bit on an object's own tile, the step to the tile behind that wall or corner and the bit there.
struct mirrored_bit {
    std::uint16_t own;
    std::int32_t dx, dz;
    std::uint16_t mirror;
};

/// Indexed by quarter turn. The wall corner of a turn stands between the wall of that turn and the next one.
constexpr std::array walls{mirrored_bit{wall_w, -1, 0, wall_e}, mirrored_bit{wall_n, 0, 1, wall_s},
                           mirrored_bit{wall_e, 1, 0, wall_w}, mirrored_bit{wall_s, 0, -1, wall_n}};
constexpr std::array corners{mirrored_bit{corner_nw, -1, 1, corner_se}, mirrored_bit{corner_ne, 1, 1, corner_sw},
                             mirrored_bit{corner_se, 1, -1, corner_nw}, mirrored_bit{corner_sw, -1, -1, corner_ne}};

void add_bits(std::uint16_t& flags, std::uint16_t bits) noexcept { flags = static_cast<std::uint16_t>(flags | bits); }

class block_canvas {
  public:
    explicit block_canvas(const product_view& view) : plane_count_(view.geometry.plane_count) {
        blocks_.reserve(view.order.size());
        flags_.reserve(view.order.size());
    }

    [[nodiscard]] std::int32_t plane_count() const noexcept { return plane_count_; }

    void add(region_coord region) {
        auto block = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS,
                                                    block_count(static_cast<std::size_t>(plane_count_) * plane_tiles));
        flags_.emplace(key(region), static_cast<std::uint16_t*>(block->data()));
        blocks_.push_back({region, std::move(block)});
    }

    [[nodiscard]] std::span<std::uint16_t> layer(region_coord region, std::int32_t plane) const {
        const auto found = flags_.find(key(region));
        if (found == flags_.end())
            return {};
        return {found->second + static_cast<std::size_t>(plane) * plane_tiles, plane_tiles};
    }

    void mark(tile_coord tile, std::uint16_t bits) const {
        const auto flags = layer(region_of(tile.x, tile.z), tile.plane);
        if (!flags.empty())
            add_bits(flags[static_cast<std::size_t>(local_index(tile))], bits);
    }

    void block(const tile_rect& area, std::int32_t plane);
    [[nodiscard]] std::vector<live_map_change> finish() && { return std::move(blocks_); }

  private:
    [[nodiscard]] static std::uint64_t key(region_coord region) noexcept {
        return (std::uint64_t{static_cast<std::uint32_t>(region.rx)} << 32U) | static_cast<std::uint32_t>(region.rz);
    }

    std::int32_t plane_count_;
    std::unordered_map<std::uint64_t, std::uint16_t*> flags_;
    std::vector<live_map_change> blocks_;
};

void write_full_ground(std::span<std::uint16_t> flags, const region_block& body, std::int32_t plane,
                       product_outcome& outcome) {
    const auto* data = plane_at(body, plane, outcome);
    if (!data)
        return;
    if (!data->underlay) {
        std::ranges::fill(flags, blocked_flags);
        return;
    }
    const auto& materials = *data->underlay;
    const auto& settings = data->settings;
    if (flags.empty() || materials.size() < plane_tiles || (settings && settings->size() < plane_tiles)) {
        for (std::int32_t i = 0; i < region_edge * region_edge && !outcome.failed(); ++i) {
            const bool blocked = ground_blocked(body, plane, i, outcome);
            if (blocked && !flags.empty())
                add_bits(flags[static_cast<std::size_t>(i)], blocked_flags);
        }
        return;
    }
    if (settings)
        for (std::size_t i = 0; i < plane_tiles; ++i)
            add_bits(flags[i],
                     static_cast<std::uint16_t>(materials[i] == 0 || ((*settings)[i] & tile_setting::Blocked) != 0));
    else
        for (std::size_t i = 0; i < plane_tiles; ++i)
            add_bits(flags[i], static_cast<std::uint16_t>(materials[i] == 0));
}

void write_ground_rows(std::span<std::uint16_t> flags, std::span<const std::uint64_t> rows) {
    for (std::size_t z = 0; z < rows.size() && !flags.empty(); ++z)
        for (std::size_t x = 0; x < region_edge; ++x)
            add_bits(flags[z * region_edge + x], static_cast<std::uint16_t>((rows[z] >> x) & 1U));
}

void bake_ground(const product_view& view, region_coord region, std::int32_t plane, auto& canvas,
                 product_outcome& outcome, std::span<const std::uint64_t> rows = {}) {
    const tile_rect area{wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge), region_edge,
                         region_edge};
    static_cast<void>(rect_z1(area, region, outcome));
    static_cast<void>(rect_x1(area, region, outcome));
    if (outcome.failed())
        return;
    const auto home = region_of(area.x, area.z);
    const auto flags = canvas.layer(home, plane);
    if (!rows.empty())
        write_ground_rows(flags, rows);
    else if (const auto* body = view.resident(home))
        write_full_ground(flags, *body, plane, outcome);
}

void mark_both(auto& canvas, tile_coord tile, const mirrored_bit& bit) {
    canvas.mark(tile, bit.own);
    canvas.mark({wrap_add(tile.x, bit.dx), wrap_add(tile.z, bit.dz), tile.plane}, bit.mirror);
}

void block_area(auto& canvas, const tile_rect& area, std::int32_t plane, region_coord region,
                product_outcome& outcome) {
    const auto z1 = rect_z1(area, region, outcome);
    // The managed loop reads the X edge only when it has a row.
    if (outcome.failed() || area.z >= z1)
        return;
    const auto x1 = rect_x1(area, region, outcome);
    if (!outcome.failed() && area.x < x1)
        canvas.block(area, plane);
}

void apply_object_on(const catalog_data& catalog, const object_ref& object, region_coord region, auto& canvas,
                     product_outcome& outcome) {
    const auto* archetype = find_archetype(catalog, object.archetype_id);
    if (!archetype || static_cast<std::uint32_t>(object.plane) >= static_cast<std::uint32_t>(canvas.plane_count()))
        return;
    const tile_coord anchor{object.x, object.z, object.plane};
    const auto turn = static_cast<std::uint32_t>(object.rotation) % walls.size();
    switch (archetype->collision) {
    case collision_kind::none:
        break;
    case collision_kind::solid:
        block_area(canvas, footprint(*archetype, object), object.plane, region, outcome);
        break;
    case collision_kind::diagonal:
        canvas.mark(anchor, blocked_flags);
        break;
    case collision_kind::wall:
        mark_both(canvas, anchor, walls.at(turn));
        break;
    case collision_kind::wall_corner:
        mark_both(canvas, anchor, walls.at(turn));
        mark_both(canvas, anchor, walls.at((turn + 1) % walls.size()));
        mark_both(canvas, anchor, corners.at(turn));
        break;
    }
}

void apply_objects(const product_view& view, region_coord region, auto& canvas, product_outcome& outcome) {
    const auto* body = view.resident(region);
    if (!body)
        throw std::logic_error("A bake needs an admitted version");
    for (std::size_t slot = 0; slot < object_count(*body) && !outcome.failed(); ++slot)
        if (const auto held = object_at(*body, slot, outcome))
            apply_object_on(*view.catalog, borrowed(held), region, canvas, outcome);
}

void block_stored(const tile_rect& area, std::int32_t plane, auto& canvas, const auto& regions) {
    const auto block_part = [&](region_coord region) {
        const auto [x0, z0, x1, z1] = part_of(region, area);
        if (x0 >= x1 || z0 >= z1)
            return;
        const auto flags = canvas.layer(region, plane);
        for (auto z = z0; z < z1 && !flags.empty(); ++z)
            for (auto& tile : flags.subspan(static_cast<std::size_t>(std::int64_t{z} * region_edge + x0),
                                            static_cast<std::size_t>(x1 - x0)))
                add_bits(tile, blocked_flags);
    };
    const auto low = region_of(area.x, area.z);
    const auto high = region_of(area.x + (area.width - 1), area.z + (area.height - 1));
    const auto touched = (std::int64_t{high.rx} - low.rx + 1) * (std::int64_t{high.rz} - low.rz + 1);
    if (std::cmp_less(touched, regions.size())) {
        for (auto rz = low.rz; rz <= high.rz; ++rz)
            for (auto rx = low.rx; rx <= high.rx; ++rx)
                block_part({rx, rz});
        return;
    }
    for (const auto& stored : regions)
        block_part(stored.region);
}

void block_canvas::block(const tile_rect& area, std::int32_t plane) { block_stored(area, plane, *this, blocks_); }

} // namespace

flag_canvas::flag_canvas(std::int32_t plane_count, std::size_t region_count) {
    result_.plane_count = plane_count;
    result_.regions.reserve(region_count);
    result_.flags.reserve(region_count * static_cast<std::size_t>(plane_count) * plane_tiles);
}

void flag_canvas::add(region_coord region) {
    const auto offset = result_.flags.size();
    const auto count = static_cast<std::size_t>(result_.plane_count) * plane_tiles;
    result_.flags.resize(offset + count);
    result_.regions.push_back({region, offset, count});
    offsets_.emplace(tile_key(flags_kind, region), offset);
}

std::span<std::uint16_t> flag_canvas::planes(region_coord region) {
    const auto found = offsets_.find(tile_key(flags_kind, region));
    if (found == offsets_.end())
        return {};
    return std::span(result_.flags).subspan(found->second, static_cast<std::size_t>(result_.plane_count) * plane_tiles);
}

std::span<std::uint16_t> flag_canvas::layer(region_coord region, std::int32_t plane) {
    const auto flags = planes(region);
    return flags.empty() ? flags : flags.subspan(static_cast<std::size_t>(plane) * plane_tiles, plane_tiles);
}

void flag_canvas::mark(tile_coord tile, std::uint16_t bits) {
    const auto flags = layer(region_of(tile.x, tile.z), tile.plane);
    if (!flags.empty())
        add_bits(flags[static_cast<std::size_t>(local_index(tile))], bits);
}

void flag_canvas::block(const tile_rect& area, std::int32_t plane) {
    block_stored(area, plane, *this, result_.regions);
}

collision_result flag_canvas::finish(std::vector<collision_operation> operations) && {
    result_.operations = std::move(operations);
    return std::move(result_);
}

local_area part_of(region_coord region, const tile_rect& area) noexcept {
    const auto inside = [](std::int64_t tile) {
        return static_cast<std::int32_t>(std::clamp(tile, std::int64_t{0}, std::int64_t{region_edge}));
    };
    const auto x = area.x - std::int64_t{region.rx} * region_edge, z = area.z - std::int64_t{region.rz} * region_edge;
    return {inside(x), inside(z), inside(x + area.width), inside(z + area.height)};
}

tile_dimensions rotated_dimensions(const catalog_archetype& archetype, std::int32_t rotation) noexcept {
    if (rotation % 2 == 0)
        return {archetype.size_x, archetype.size_z};
    return {archetype.size_z, archetype.size_x};
}

tile_rect footprint(const catalog_archetype& archetype, const object_ref& object) noexcept {
    const auto size = rotated_dimensions(archetype, object.rotation);
    return {object.x, object.z, size.x, size.z};
}

bool ground_blocked(const region_block& body, std::int32_t plane, std::int32_t index, product_outcome& outcome) {
    return layer_value(body, plane, underlay_layer, index, outcome) == 0 ||
           (layer_value(body, plane, settings_layer, index, outcome) & tile_setting::Blocked) != 0;
}

void bake_region_ground(const product_view& view, region_coord region, flag_canvas& canvas, product_outcome& outcome) {
    for (std::int32_t plane = 0; plane < canvas.plane_count() && !outcome.failed(); ++plane)
        bake_ground(view, region, plane, canvas, outcome);
}

void apply_object(const catalog_data& catalog, const object_ref& object, region_coord region, flag_canvas& canvas,
                  product_outcome& outcome) {
    apply_object_on(catalog, object, region, canvas, outcome);
}

collision_result bake_collision(const fp::FpScope&, const version& snapshot, product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    if (view.geometry.plane_count < 1) {
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_PLANE_COUNT);
        return {};
    }
    flag_canvas canvas(view.geometry.plane_count, view.order.size());
    std::vector<collision_operation> operations;
    operations.reserve(view.order.size());
    for (const auto region : view.order) {
        canvas.add(region);
        operations.push_back({region, KHAOZ_TILES_UPSERT});
        bake_region_ground(view, region, canvas, outcome);
        if (outcome.failed())
            return {};
    }
    for (const auto region : view.order) {
        apply_objects(view, region, canvas, outcome);
        if (outcome.failed())
            return {};
    }
    return std::move(canvas).finish(std::move(operations));
}

std::vector<live_map_change> bake_map_blocks(const product_view& view, std::span<const std::uint64_t> ground_rows,
                                             product_outcome& outcome) {
    if (view.geometry.plane_count < 1) {
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_PLANE_COUNT);
        return {};
    }
    block_canvas canvas(view);
    for (const auto region : view.order) {
        canvas.add(region);
        for (std::int32_t plane = 0; plane < view.geometry.plane_count; ++plane) {
            const auto mask = ground_rows.empty() ? ground_rows : ground_rows.first(region_edge);
            ground_rows = ground_rows.subspan(mask.size());
            bake_ground(view, region, plane, canvas, outcome, mask);
            if (outcome.failed())
                return {};
        }
    }
    for (const auto region : view.order) {
        apply_objects(view, region, canvas, outcome);
        if (outcome.failed())
            return {};
    }
    return std::move(canvas).finish();
}

} // namespace khaoz::worlddata::tiles
