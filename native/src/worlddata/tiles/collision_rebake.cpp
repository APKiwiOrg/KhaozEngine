#include "collision_rebake.hpp"

#include "collision_object_marks.hpp"
#include "product_read.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <iterator>
#include <memory>
#include <optional>
#include <span>
#include <stdexcept>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct region_changes {
    std::vector<region_coord> order;
    std::vector<collision_operation> operations;
};

struct cleared_part {
    const region_block* body;
    std::span<std::uint16_t> flags;
    local_area tiles;
};

bool is_empty(const tile_rect& area) noexcept { return area.width <= 0 || area.height <= 0; }

/// The managed TileRect.Expand, or nothing when it refuses.
std::optional<tile_rect> expanded(const tile_rect& area, std::int64_t by) noexcept {
    return checked_rect(area.x - by, area.z - by, area.width + 2 * by, area.height + 2 * by);
}

/// Both far edges fit, because expanded returned the rectangles.
bool share_a_tile(const tile_rect& left, const tile_rect& right) noexcept {
    return std::max(left.x, right.x) < std::min(left.x + left.width, right.x + right.width) &&
           std::max(left.z, right.z) < std::min(left.z + left.height, right.z + right.height);
}

/// The listed regions that a nonempty rectangle touches, by Z, then X.
std::vector<region_coord> touched(std::span<const region_coord> regions, const tile_rect& area) {
    const auto low = region_of(area.x, area.z);
    const auto high = region_of(area.x + (area.width - 1), area.z + (area.height - 1));
    std::vector<region_coord> found;
    std::ranges::copy_if(regions, std::back_inserter(found), [&](region_coord region) {
        return region.rx >= low.rx && region.rx <= high.rx && region.rz >= low.rz && region.rz <= high.rz;
    });
    std::ranges::sort(found, {}, [](region_coord region) { return std::pair(region.rz, region.rx); });
    return found;
}

/// A new key takes the slot that this call freed last, then the end. Slots freed earlier are not in the prior map.
region_changes change_regions(const product_view& view, const collision_map_view& prior, const tile_rect& cleared) {
    std::vector<std::optional<region_coord>> slots(prior.order.begin(), prior.order.end());
    std::vector<std::size_t> freed;
    region_changes changes;
    for (const auto region : touched(prior.order, cleared)) {
        if (view.resident(region))
            continue;
        const auto slot = std::ranges::find(prior.order, region);
        freed.push_back(static_cast<std::size_t>(std::distance(prior.order.begin(), slot)));
        slots.at(freed.back()).reset();
        changes.operations.push_back({region, KHAOZ_TILES_REMOVE});
    }
    for (const auto region : touched(view.order, cleared)) {
        if (prior.flags(region))
            continue;
        if (freed.empty()) {
            slots.emplace_back(region);
        } else {
            slots.at(freed.back()) = region;
            freed.pop_back();
        }
        changes.operations.push_back({region, KHAOZ_TILES_UPSERT});
    }
    for (const auto& slot : slots)
        if (slot)
            changes.order.push_back(*slot);
    return changes;
}

flag_canvas copied_flags(const collision_map_view& prior, std::span<const region_coord> order) {
    flag_canvas canvas(prior.plane_count, order.size());
    for (const auto region : order) {
        canvas.add(region);
        if (const auto* held = prior.flags(region))
            std::ranges::copy(*held, canvas.planes(region).begin());
    }
    return canvas;
}

/// Goes row by row across the regions of one Z, because the first bad tile decides the failure.
void bake_strip(std::span<const cleared_part> strip, std::int32_t plane, product_outcome& outcome) {
    for (auto z = strip.front().tiles.z0; z < strip.front().tiles.z1; ++z)
        for (const auto& [body, flags, tiles] : strip)
            for (auto x = tiles.x0; x < tiles.x1; ++x) {
                const auto index = z * region_edge + x;
                const bool blocked = ground_blocked(*body, plane, index, outcome);
                if (outcome.failed())
                    return;
                flags[static_cast<std::size_t>(index)] = blocked ? blocked_flags : std::uint16_t{0};
            }
}

/// Every resident region in the rectangle has storage by now, and no other stored one is left in it.
void bake_cleared(const product_view& view, const tile_rect& cleared, std::int32_t plane, flag_canvas& canvas,
                  product_outcome& outcome) {
    const auto regions = touched(view.order, cleared);
    for (auto left = std::span(regions); !left.empty() && !outcome.failed();) {
        std::vector<cleared_part> strip;
        for (const auto rz = left.front().rz; !left.empty() && left.front().rz == rz; left = left.subspan(1)) {
            const auto region = left.front();
            strip.push_back({view.resident(region), canvas.layer(region, plane), part_of(region, cleared)});
        }
        bake_strip(strip, plane, outcome);
    }
}

/// Applies each object of the plane whose footprint, grown by one tile, touches the cleared tiles.
void apply_near(const product_view& view, region_coord region, const tile_rect& cleared, std::int32_t plane,
                flag_canvas& canvas, product_outcome& outcome) {
    const auto& body = *view.resident(region);
    for (std::size_t slot = 0; slot < object_count(body) && !outcome.failed(); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held)
            continue;
        const auto object = borrowed(held);
        if (object.plane != plane)
            continue;
        const auto* archetype = find_archetype(*view.catalog, object.archetype_id);
        if (!archetype)
            continue;
        const auto around = expanded(footprint(*archetype, object), 1);
        if (!around)
            fail(outcome, {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_N,
                           KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, region, std::nullopt, static_cast<std::uint32_t>(slot)});
        else if (share_a_tile(*around, cleared))
            apply_object(*view.catalog, object, region, canvas, outcome);
    }
}

/// How far outside the cleared tiles an anchor can lie, by the largest side in the whole catalog.
std::int32_t anchor_margin(const catalog_data& catalog) noexcept {
    std::int32_t margin = 2;
    for (const auto& archetype : catalog.archetypes)
        margin = std::max({margin, archetype.size_x, archetype.size_z});
    return margin;
}

void fail_growth(product_outcome& outcome, std::int32_t tiles) noexcept {
    fail(outcome, {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_N, KHAOZ_TILES_OUTCOME_FIELD_NONE,
                   std::nullopt, std::nullopt, static_cast<std::uint32_t>(tiles)});
}

void apply_objects_near(const product_view& view, const tile_rect& cleared, std::int32_t plane, flag_canvas& canvas,
                        product_outcome& outcome) {
    const auto margin = anchor_margin(*view.catalog);
    const auto reach = expanded(cleared, margin);
    if (!reach)
        return fail_growth(outcome, margin);
    for (const auto region : touched(view.order, *reach))
        if (!outcome.failed())
            apply_near(view, region, cleared, plane, canvas, outcome);
}

} // namespace

bool can_rebake(const version& snapshot, const collision_map_view& prior, const tile_rect& dirty) {
    auto regions = prior.order.size();
    if (!is_empty(dirty)) {
        const auto view = product_view_of(snapshot, product_need::world);
        if (view.geometry.plane_count != prior.plane_count)
            return false;
        if (const auto cleared = expanded(dirty, 1))
            regions = change_regions(view, prior, *cleared).order.size();
    }
    return copy_sizes(regions, prior.plane_count).has_value();
}

collision_result rebake_collision(const fp::FpScope&, const version& snapshot, const collision_map_view& prior,
                                  tile_rect dirty, std::int32_t plane, product_outcome& outcome) {
    if (is_empty(dirty))
        return copied_flags(prior, prior.order).finish({});
    const auto view = product_view_of(snapshot, product_need::catalog);
    if (view.geometry.plane_count != prior.plane_count)
        throw std::logic_error("A rebake needs one plane count for the world and the map");
    const auto cleared = expanded(dirty, 1);
    if (!cleared) {
        fail_growth(outcome, 1);
        return {};
    }
    auto [order, operations] = change_regions(view, prior, *cleared);
    auto canvas = copied_flags(prior, order);
    for (const auto& [region, action] : operations)
        if (action == KHAOZ_TILES_UPSERT && !outcome.failed())
            bake_region_ground(view, region, canvas, outcome);
    // The managed rebake checks the plane only after the regions have changed.
    if (outcome.failed() || !check_plane(view, plane, outcome))
        return {};
    bake_cleared(view, *cleared, plane, canvas, outcome);
    if (!outcome.failed())
        apply_objects_near(view, *cleared, plane, canvas, outcome);
    if (outcome.failed())
        return {};
    return std::move(canvas).finish(std::move(operations));
}

namespace {

struct region_window {
    region_coord low, high;

    explicit region_window(const tile_rect& rect)
        : low(region_of(rect.x, rect.z)), high(region_of(rect.x + (rect.width - 1), rect.z + (rect.height - 1))) {}

    [[nodiscard]] std::int64_t count() const noexcept {
        return (std::int64_t{high.rx} - low.rx + 1) * (std::int64_t{high.rz} - low.rz + 1);
    }

    [[nodiscard]] bool contains(region_coord region) const noexcept {
        return region.rx >= low.rx && region.rx <= high.rx && region.rz >= low.rz && region.rz <= high.rz;
    }

    bool visit(const auto& action) const {
        for (auto rz = low.rz; rz <= high.rz; ++rz)
            for (auto rx = low.rx; rx <= high.rx; ++rx)
                if (!action(region_coord{rx, rz}))
                    return false;
        return true;
    }
};

struct local_region_hash {
    std::size_t operator()(region_coord region) const noexcept {
        const auto x = static_cast<std::uint32_t>(region.rx), z = static_cast<std::uint32_t>(region.rz);
        return std::rotl(x * 0x9e3779b9U, 16) ^ (z * 0x85ebca6bU);
    }
};

struct dirty_plane {
    region_coord region;
    std::int32_t plane;
    bool operator==(const dirty_plane&) const = default;
};

struct dirty_plane_hash {
    std::size_t operator()(dirty_plane tile) const noexcept {
        const auto salt = static_cast<std::uint32_t>(tile.plane) * 0x85ebca6bU;
        return local_region_hash{}(tile.region) ^ static_cast<std::size_t>(salt);
    }
};

using row_masks = std::array<std::uint64_t, region_edge>;
using dirty_masks = std::unordered_map<dirty_plane, row_masks, dirty_plane_hash>;

std::uint64_t columns(const local_area& area) noexcept {
    const auto shift = static_cast<std::uint32_t>(region_edge - (area.x1 - area.x0));
    return (UINT64_MAX >> shift) << static_cast<std::uint32_t>(area.x0);
}

void join_mask(row_masks& rows, const local_area& area) noexcept {
    const auto mask = columns(area);
    for (auto z = area.z0; z < area.z1; ++z)
        rows[static_cast<std::size_t>(z)] |= mask;
}

bool mask_touches(const row_masks& rows, const local_area& area) noexcept {
    if (area.x1 <= area.x0 || area.z1 <= area.z0)
        return false;
    const auto mask = columns(area);
    for (auto z = area.z0; z < area.z1; ++z)
        if ((rows[static_cast<std::size_t>(z)] & mask) != 0)
            return true;
    return false;
}

bool touches_dirty(const dirty_masks& masks, const tile_rect& reach, std::int32_t plane) {
    if (is_empty(reach))
        return false;
    const region_window window(reach);
    if (std::cmp_greater(window.count(), masks.size()))
        return std::ranges::any_of(masks, [&](const auto& item) {
            const auto& [key, rows] = item;
            return key.plane == plane && window.contains(key.region) && mask_touches(rows, part_of(key.region, reach));
        });
    return !window.visit([&](region_coord region) {
        const auto found = masks.find({region, plane});
        return found == masks.end() || !mask_touches(found->second, part_of(region, reach));
    });
}

/// The flags of one region and plane that will differ from the live ones. Only a cell with a set bit has a value.
class pending_plane {
  public:
    [[nodiscard]] bool holds(std::size_t cell) const noexcept { return (rows_[cell / region_edge] & bit(cell)) != 0; }
    [[nodiscard]] std::uint16_t at(std::size_t cell) const noexcept { return flags_[cell]; }

    void set(std::size_t cell, std::uint16_t bits) noexcept {
        flags_[cell] = bits;
        rows_[cell / region_edge] |= bit(cell);
    }

    void drop(std::size_t cell) noexcept { rows_[cell / region_edge] &= ~bit(cell); }

    [[nodiscard]] std::size_t count() const noexcept {
        std::size_t cells = 0;
        for (const auto row : rows_)
            cells += static_cast<std::size_t>(std::popcount(row));
        return cells;
    }

    void append_to(std::vector<live_flag_change>& changes, std::uint16_t* live) const {
        for (std::size_t z = 0; z < rows_.size(); ++z)
            for (auto bits = rows_[z]; bits != 0; bits &= bits - 1) {
                const auto cell = z * region_edge + static_cast<std::size_t>(std::countr_zero(bits));
                changes.push_back({live + cell, flags_[cell]});
            }
    }

  private:
    static std::uint64_t bit(std::size_t cell) noexcept { return std::uint64_t{1} << (cell % region_edge); }

    // Not cleared, so that one changed tile does not pay for the whole plane.
    std::array<std::uint16_t, plane_tiles> flags_;
    row_masks rows_{};
};

struct local_region_edit {
    std::shared_ptr<native_block> added;
    /// By plane, and empty until a flag of the region changes.
    std::vector<std::unique_ptr<pending_plane>> pending;
    bool removed = false;
};

class rebake_canvas {
  public:
    explicit rebake_canvas(live_map& map) : map_(map) {}

    [[nodiscard]] std::int32_t plane_count() const noexcept { return map_.plane_count(); }

    [[nodiscard]] bool stored(region_coord region) const noexcept {
        const auto edit = edits_.find(region);
        return edit == edits_.end() ? map_.writable(region) != nullptr : !edit->second.removed;
    }

    void remove(region_coord region) {
        auto& edit = edits_[region];
        edit.pending.clear();
        edit.removed = true;
        last_.reset();
        regions_.push_back({region, {}});
    }

    void add(region_coord region, const region_block& body, product_outcome& outcome) {
        const tile_rect rect{wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge), region_edge,
                             region_edge};
        static_cast<void>(rect_z1(rect, region, outcome));
        static_cast<void>(rect_x1(rect, region, outcome));
        if (outcome.failed())
            return;
        auto block = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS,
                                                    block_count(plane_tiles * static_cast<std::size_t>(plane_count())));
        bake_ground_block(body, *block, plane_count(), outcome);
        edits_[region].added = block;
        last_.reset();
        regions_.push_back({region, std::move(block)});
    }

    void ground(const region_block& body, std::int32_t plane, const row_masks& rows, product_outcome& outcome) {
        const auto* layer = plane_at(body, plane, outcome);
        if (!layer)
            return;
        auto& target = lookup(body.coord, plane);
        const auto& materials = layer->underlay;
        const auto& settings = layer->settings;
        const auto* const material_values = materials ? materials->data() : nullptr;
        const auto* const setting_values = settings ? settings->data() : nullptr;
        const bool short_layer =
            materials && (materials->size() < plane_tiles || (settings && settings->size() < plane_tiles));
        for (std::size_t z = 0; z < rows.size(); ++z)
            for (auto bits = rows[z]; bits != 0; bits &= bits - 1) {
                const auto cell = z * region_edge + static_cast<std::size_t>(std::countr_zero(bits));
                const bool blocked = short_layer
                                         ? ground_blocked(body, plane, static_cast<std::int32_t>(cell), outcome)
                                         : !material_values || material_values[cell] == 0 ||
                                               (setting_values && (setting_values[cell] & tile_setting::Blocked) != 0);
                if (outcome.failed())
                    return;
                write(target, {cell, blocked ? blocked_flags : std::uint16_t{0}}, false);
            }
    }

    void mark(tile_coord tile, std::uint16_t bits) {
        write(lookup(region_of(tile.x, tile.z), tile.plane), {static_cast<std::size_t>(local_index(tile)), bits}, true);
    }

    void block(const tile_rect& area, std::int32_t plane) {
        region_window(area).visit([&](region_coord region) {
            auto& target = lookup(region, plane);
            if (!target.flags)
                return true;
            const auto tiles = part_of(region, area);
            for (auto z = tiles.z0; z < tiles.z1; ++z) {
                const auto row = static_cast<std::size_t>(z) * region_edge;
                for (auto x = tiles.x0; x < tiles.x1; ++x)
                    write(target, {row + static_cast<std::size_t>(x), blocked_flags}, true);
            }
            return true;
        });
    }

    [[nodiscard]] live_collision_delta finish() && {
        live_collision_delta result;
        result.regions = std::move(regions_);
        std::size_t flags = 0;
        for (const auto& [region, edit] : edits_)
            for (const auto& plane : edit.pending)
                flags += plane ? plane->count() : 0;
        result.flags.reserve(flags);
        for (const auto& [region, edit] : edits_) {
            const auto before = result.flags.size();
            for (std::size_t plane = 0; plane < edit.pending.size(); ++plane)
                if (const auto& pending = edit.pending[plane])
                    pending->append_to(result.flags, map_.writable(region) + plane * plane_tiles);
            if (edit.removed || edit.added || result.flags.size() != before)
                result.changed.push_back({region.rx, region.rz});
        }
        return result;
    }

  private:
    /// One plane of one region, found once for all the tiles that a loop asks of it.
    struct plane_edit {
        region_coord region;
        std::int32_t plane;
        /// Nothing without storage.
        std::uint16_t* flags;
        local_region_edit* edit;
        pending_plane* pending;
    };

    struct cell_flags {
        std::size_t cell;
        std::uint16_t bits;
    };

    /// Valid until the next lookup, removal or addition.
    [[nodiscard]] plane_edit& lookup(region_coord region, std::int32_t plane) {
        if (last_ && last_->region == region && last_->plane == plane)
            return *last_;
        const auto slot = static_cast<std::size_t>(plane);
        const auto found = edits_.find(region);
        auto* const edit = found == edits_.end() ? nullptr : &found->second;
        auto* flags = edit && edit->added ? static_cast<std::uint16_t*>(edit->added->data()) : map_.writable(region);
        if (edit && edit->removed)
            flags = nullptr;
        auto* const pending = edit && slot < edit->pending.size() ? edit->pending[slot].get() : nullptr;
        return last_.emplace(region, plane, flags ? flags + slot * plane_tiles : nullptr, edit, pending);
    }

    pending_plane& begin_pending(plane_edit& target) {
        if (!target.edit)
            target.edit = &edits_[target.region];
        auto& planes = target.edit->pending;
        if (planes.empty())
            planes.resize(static_cast<std::size_t>(plane_count()));
        auto& plane = planes[static_cast<std::size_t>(target.plane)];
        plane = std::make_unique_for_overwrite<pending_plane>();
        target.pending = plane.get();
        return *plane;
    }

    void write(plane_edit& target, cell_flags update, bool combine) {
        if (!target.flags)
            return;
        const auto [cell, given] = update;
        auto& flag = target.flags[cell];
        if (target.edit && target.edit->added) {
            flag = combine ? static_cast<std::uint16_t>(flag | given) : given;
            return;
        }
        auto* pending = target.pending;
        const auto original = read_live_flag(flag);
        const auto standing = pending && pending->holds(cell) ? pending->at(cell) : original;
        const auto bits = combine ? static_cast<std::uint16_t>(standing | given) : given;
        if (bits != original)
            (pending ? *pending : begin_pending(target)).set(cell, bits);
        else if (pending)
            pending->drop(cell);
    }

    live_map& map_;
    std::unordered_map<region_coord, local_region_edit, local_region_hash> edits_;
    std::vector<live_map_change> regions_;
    std::optional<plane_edit> last_;
};

/// The loaded regions of a version, counted once for all areas.
class loaded_bodies {
  public:
    explicit loaded_bodies(const product_view& view)
        : view_(view), entries_(tile_entries(*view.snapshot, region_kind)), size_(entries_.size()) {}

    [[nodiscard]] std::size_t size() const noexcept { return size_; }

    /// Those inside the window by Z, then X, found over the shorter of the window and all of them.
    template <class Action> bool visit(const region_window& window, Action action) const {
        if (std::cmp_less_equal(window.count(), size_))
            return window.visit([&](region_coord region) {
                const auto* body = view_.resident(region);
                return !body || action(region, *body);
            });
        std::vector<region_coord> inside;
        for (const auto& entry : entries_)
            if (const region_coord region{entry.key.x, entry.key.z}; window.contains(region))
                inside.push_back(region);
        std::ranges::sort(inside, {}, [](region_coord region) { return std::pair(region.rz, region.rx); });
        return std::ranges::all_of(inside,
                                   [&](region_coord region) { return action(region, *view_.resident(region)); });
    }

  private:
    const product_view& view_;
    version::entry_range entries_;
    std::size_t size_;
};

tile_rect rect_of(const khaoz_tiles_map_rebake_area& area) noexcept {
    return {area.rect.x, area.rect.z, area.rect.width, area.rect.height};
}

/// How far an object of the catalog can lie from its anchor.
struct object_extent {
    std::int32_t margin;
    /// A game can set one in memory. It lets a footprint end far below its anchor.
    bool negative_side;
};

object_extent extent_of(const catalog_data& catalog) noexcept {
    return {anchor_margin(catalog), std::ranges::any_of(catalog.archetypes, [](const catalog_archetype& archetype) {
                return std::min(archetype.size_x, archetype.size_z) < 0;
            })};
}

/// Whether an object with this anchor cannot matter, whatever it is. One whose tiles may not fit still has to refuse.
bool out_of_reach(const khaoz_tiles_object_slot& row, const tile_rect& reach, const object_extent& objects) noexcept {
    const auto fits = [&](std::int32_t at) {
        return at > INT32_MIN && std::int64_t{at} + objects.margin + 1 <= INT32_MAX;
    };
    return !objects.negative_side && fits(row.x) && fits(row.z) &&
           (row.x < reach.x || row.x >= reach.x + reach.width || row.z < reach.z || row.z >= reach.z + reach.height);
}

bool apply_rebake_objects(const product_view& view, const region_block& body, const auto& ignored, const auto& selected,
                          rebake_canvas& canvas, product_outcome& outcome) {
    for (std::size_t slot = 0; slot < object_count(body) && !outcome.failed(); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held || ignored(held.row()))
            continue;
        const auto object = borrowed(held);
        const auto* archetype = find_archetype(*view.catalog, object.archetype_id);
        if (archetype && !selected(*archetype, object, slot, canvas))
            return false;
    }
    return !outcome.failed();
}

bool rebake_area(const product_view& view, const loaded_bodies& loaded, rebake_canvas& canvas,
                 const khaoz_tiles_map_rebake_area& area, const object_extent& objects, product_outcome& outcome) {
    const auto dirty = rect_of(area);
    if (is_empty(dirty))
        return true;
    const auto clear = expanded(dirty, 1);
    if (!clear) {
        fail_growth(outcome, 1);
        return false;
    }

    const region_window window(*clear);
    window.visit([&](region_coord region) {
        if (canvas.stored(region) && !view.resident(region))
            canvas.remove(region);
        return true;
    });
    if (!loaded.visit(window,
                      [&](region_coord region, const region_block& body) {
                          if (!canvas.stored(region))
                              canvas.add(region, body, outcome);
                          return !outcome.failed();
                      }) ||
        !check_plane(view, area.plane, outcome))
        return false;
    if (!loaded.visit(window, [&](region_coord region, const region_block& body) {
            row_masks rows{};
            join_mask(rows, part_of(region, *clear));
            canvas.ground(body, area.plane, rows, outcome);
            return !outcome.failed();
        }))
        return false;
    const auto reach = expanded(*clear, objects.margin);
    if (!reach) {
        fail_growth(outcome, objects.margin);
        return false;
    }
    return loaded.visit(region_window(*reach), [&](region_coord region, const region_block& body) {
        return apply_rebake_objects(
            view, body,
            [&](const khaoz_tiles_object_slot& row) {
                return row.plane != area.plane || out_of_reach(row, *reach, objects);
            },
            [&](const catalog_archetype& archetype, const object_ref& object, std::size_t slot, auto& target) {
                const auto around = expanded(footprint(archetype, object), 1);
                if (!around)
                    fail(outcome,
                         {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_N,
                          KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, region, std::nullopt, static_cast<std::uint32_t>(slot)});
                else if (share_a_tile(*around, *clear))
                    collision_marks::apply_collision_object(archetype, object, region, target, outcome);
                return !outcome.failed();
            },
            canvas, outcome);
    });
}

bool rebake_union(const product_view& view, const loaded_bodies& loaded, rebake_canvas& canvas,
                  std::span<const khaoz_tiles_map_rebake_area> areas, std::int32_t margin) {
    // A key without a region needs a mask too, so areas over much empty space go one by one.
    const auto most_masks = 64U + 2U * static_cast<std::size_t>(canvas.plane_count()) * loaded.size();
    dirty_masks masks;
    std::unordered_set<region_coord, local_region_hash> objects;
    for (const auto& area : areas) {
        const auto dirty = rect_of(area);
        if (is_empty(dirty))
            continue;
        const auto clear = expanded(dirty, 1);
        if (!clear)
            return false;
        const auto reach = expanded(*clear, margin);
        if (!reach || area.plane < 0 || area.plane >= canvas.plane_count())
            return false;
        const region_window window(*clear);
        if (std::cmp_greater(window.count(), most_masks) || !window.visit([&](region_coord region) {
                const auto* body = view.resident(region);
                if (canvas.stored(region) != (body != nullptr))
                    return false;
                if (body && static_cast<std::size_t>(area.plane) >= body->planes.size())
                    return false;
                join_mask(masks[{region, area.plane}], part_of(region, *clear));
                return masks.size() <= most_masks;
            }))
            return false;
        loaded.visit(region_window(*reach), [&](region_coord region, const region_block&) {
            objects.insert(region);
            return true;
        });
    }
    product_outcome outcome;
    for (const auto& [key, rows] : masks) {
        if (const auto* body = view.resident(key.region))
            canvas.ground(*body, key.plane, rows, outcome);
        if (outcome.failed())
            return false;
    }
    for (const auto region : objects)
        if (!apply_rebake_objects(
                view, *view.resident(region), [](const khaoz_tiles_object_slot&) { return false; },
                [&](const catalog_archetype& archetype, const object_ref& object, std::size_t, auto& target) {
                    const auto shape = footprint(archetype, object);
                    if (is_empty(shape) || region_of(object.x, object.z) != region)
                        return false;
                    const auto around = expanded(shape, 1);
                    if (!around)
                        return false;
                    if (touches_dirty(masks, *around, object.plane))
                        collision_marks::apply_collision_object(archetype, object, region, target, outcome);
                    return !outcome.failed();
                },
                canvas, outcome))
            return false;
    return true;
}

} // namespace

product_view local_bake_view(const version& snapshot) {
    const auto& geometry = *tile_part<manifest>(snapshot, geometry_kind);
    return {&snapshot, {geometry.tile_size, geometry.plane_count, geometry.plane_height},
            {},        &catalog(snapshot)->rows(),
            nullptr,   {}};
}

live_collision_delta stage_rebake(const product_view& view, live_map& map,
                                  std::span<const khaoz_tiles_map_rebake_area> areas, product_outcome& outcome) {
    const auto extent = extent_of(*view.catalog);
    const loaded_bodies loaded(view);
    if (areas.size() > 1) {
        rebake_canvas joined(map);
        if (rebake_union(view, loaded, joined, areas, extent.margin))
            return std::move(joined).finish();
    }
    rebake_canvas canvas(map);
    for (const auto& area : areas)
        if (!rebake_area(view, loaded, canvas, area, extent, outcome))
            return {};
    return std::move(canvas).finish();
}

} // namespace khaoz::worlddata::tiles
