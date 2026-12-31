#include "physics_rows.hpp"

#include "common/fp_scope.hpp"
#include "row_tally.hpp"
#include "walk_extents.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <optional>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::tiles {
std::vector<listed_physics_object> list_physics_objects(const product_view& view, const region_block& body,
                                                        std::int32_t plane, product_outcome& outcome) {
    std::vector<listed_physics_object> listed;
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held)
            return {};
        const auto object = borrowed(held);
        const auto* archetype = object.plane == plane ? find_archetype(*view.catalog, object.archetype_id) : nullptr;
        if (archetype && !archetype->is_roof)
            listed.push_back({static_cast<std::uint32_t>(slot), held, archetype});
    }
    std::ranges::sort(listed, {}, [](const listed_physics_object& row) {
        const auto object = borrowed(row.object);
        return std::tuple(object.z, object.x, object.id, row.slot);
    });
    return listed;
}

namespace {

/// The decks of one object after another, all of one thickness.
class deck_pass {
  public:
    deck_pass(const fp::FpScope& scope, const product_view& view, float thickness)
        : scope_(scope), view_(view), thickness_(thickness) {}

    /// The ground is read before any slot, so an object without a usable one can fail too.
    void add(const placement& placed, surface_source source, row_tally<sourced_deck>& decks,
             product_outcome& outcome) const {
        const auto& [archetype, object] = placed;
        const auto at = anchor(scope_, view_, placed, outcome);
        if (outcome.failed())
            return;
        const auto turn = planar_basis(scope_, placed);
        const auto facing =
            orientation(scope_, yaw_radians(scope_, object.rotation, archetype.yaw_offset_degrees), is_cardinal(turn));
        for (const auto& surface : slots_of(archetype)) {
            if (surface) {
                const auto extents = extents_of(scope_, archetype, *surface, view_.geometry.tile_size);
                if (const auto deck = hang({at, turn, facing}, extents, surface->height))
                    decks.add({source, object.id, deck->centre, deck->half_extents, deck->orientation});
            }
            if (decks.overflowed())
                return;
            ++source.surface_slot;
        }
    }

  private:
    struct frame {
        vec3 anchor;
        basis turn;
        quat facing;
    };

    /// Each float step rounds where the managed one does. Only a centre that overflows takes the double sum instead,
    /// for its own axis.
    [[nodiscard]] std::optional<placed_box> hang(const frame& from, const mesh_extents& extents,
                                                 float height) const noexcept {
        const auto& [min_x, max_x, min_z, max_z] = extents;
        if (!(min_x < max_x && min_z < max_z))
            return std::nullopt;
        const auto& [at, turn, facing] = from;
        const double local_x = midpoint(scope_, min_x, max_x), local_z = midpoint(scope_, min_z, max_z);
        const float near_x = static_cast<float>(local_x), near_z = static_cast<float>(local_z);
        float centre_x = at.x + near_x * turn.cos + near_z * turn.sin;
        float centre_z = at.z + near_z * turn.cos - near_x * turn.sin;
        if (!std::isfinite(centre_x))
            centre_x = static_cast<float>(double{at.x} + local_x * double{turn.cos} + local_z * double{turn.sin});
        if (!std::isfinite(centre_z))
            centre_z = static_cast<float>(double{at.z} + local_z * double{turn.cos} - local_x * double{turn.sin});

        float half_x = static_cast<float>(half_length(scope_, min_x, max_x));
        float half_z = static_cast<float>(half_length(scope_, min_z, max_z));
        if (is_cardinal(turn) && turn.sin != 0.0F)
            std::swap(half_x, half_z);
        const float top = static_cast<float>(double{at.y} + double{height}), half_y = thickness_ * 0.5F;
        const placed_box deck{{centre_x, static_cast<float>(double{top} - double{half_y}), centre_z},
                              {half_x, half_y, half_z},
                              static_cast<float>(double{top} - double{thickness_}),
                              top,
                              0.0F,
                              facing};
        return holds(scope_, deck) ? std::optional(deck) : std::nullopt;
    }

    const fp::FpScope& scope_;
    const product_view& view_;
    float thickness_;
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the plane before the thickness, as in the export.
void list_physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                       float thickness, row_tally<sourced_box> boxes, row_tally<sourced_deck> decks,
                       product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    const auto* body = view.resident(region);
    if (!body)
        return;
    const auto listed = list_physics_objects(view, *body, plane, outcome);

    const loaded_corners loaded(view);
    for (const auto& [slot, held, archetype] : listed) {
        const auto object = borrowed(held);
        if (collides_by_boxes(*archetype))
            add_placed_boxes(scope, view, loaded, {*archetype, object}, {region, plane, slot, 0, object.id}, boxes,
                             outcome);
        if (outcome.failed() || boxes.overflowed())
            return;
    }
    for (const auto& [slot, held, archetype] : listed) {
        add_physics_decks(scope, view, {*archetype, borrowed(held)}, {region, plane, slot, 0}, thickness, decks,
                          outcome);
        if (outcome.failed() || decks.overflowed())
            return;
    }
}

} // namespace

void add_physics_decks(const fp::FpScope& scope, const product_view& view, const placement& placed,
                       surface_source source, float thickness, row_tally<sourced_deck>& decks,
                       product_outcome& outcome) {
    if (!slots_of(placed.archetype).empty())
        deck_pass(scope, view, thickness).add(placed, source, decks, outcome);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the plane before the thickness, as in the export.
authored_rows physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                           float thickness, product_outcome& outcome) {
    authored_rows rows;
    list_physics_rows(scope, snapshot, region, plane, thickness, row_tally(rows.boxes), row_tally(rows.decks), outcome);
    if (outcome.failed())
        return {};
    return rows;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the plane before the thickness, as in the export.
void count_physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                        float thickness, authored_sizes& sizes, product_outcome& outcome) {
    list_physics_rows(scope, snapshot, region, plane, thickness, row_tally<sourced_box>(sizes.boxes),
                      row_tally<sourced_deck>(sizes.decks), outcome);
}

} // namespace khaoz::worlddata::tiles
