#include "map_window_oracle_hidden_roofs.hpp"

#include "map_window_oracle_content.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_records.hpp"

#include "worlddata/map/membership_prism.hpp"
#include "worlddata/map/membership_prism_piece.hpp"
#include "worlddata/map/placement_cell_scene.hpp"
#include "worlddata/map/placement_roofs.hpp"
#include "worlddata/map/posed_surface.hpp"
#include "worlddata/map/roof_evaluation.hpp"
#include "worlddata/map/space_geometry.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ostream>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

/// Colour, shadow, camera and sky of a roof.
constexpr std::array roof_shown{true, true, true, true};
constexpr std::array roof_hidden{false, true, false, true};

constexpr auto unlimited = std::numeric_limits<std::uint64_t>::max();

struct asked_point {
    std::string_view place;
    double x;
    double z;
    float middle_y;
};

struct linked_room {
    roof_link_view link;
    std::string_view room;
};

std::vector<linked_room> linked_rooms(const roof_intent_view& intent) {
    std::vector<linked_room> result;
    for (const auto link : intent.links) {
        for (const auto room : link.rooms)
            result.push_back({link, room.id});
        for (const auto named : link.groups)
            for (const auto group : intent.groups)
                if (group.id == named.id)
                    for (const auto room : group.rooms)
                        result.push_back({link, room.id});
    }
    return result;
}

void add_points(std::span<const std::array<double, 2>> ring, float middle_y, std::vector<asked_point>& points) {
    constexpr double beside = .25;
    double x = 0, z = 0;
    for (const auto& corner : ring) {
        x += corner[0] / static_cast<double>(ring.size());
        z += corner[1] / static_cast<double>(ring.size());
    }
    points.push_back({"inside", x, z, middle_y});
    for (std::size_t i = 0; i < ring.size(); ++i) {
        const auto& next = ring[(i + 1) % ring.size()];
        const auto door_x = (ring[i][0] + next[0]) / 2;
        const auto door_z = (ring[i][1] + next[1]) / 2;
        const auto away = std::hypot(door_x - x, door_z - z);
        points.push_back({"at the edge", door_x, door_z, middle_y});
        if (away > 0)
            points.push_back(
                {"outside", door_x + (door_x - x) / away * beside, door_z + (door_z - z) / away * beside, middle_y});
    }
}

std::vector<asked_point> points_of(const map_effective_view& view, std::string_view room) {
    const khaoz::fp::FpScope fp;
    std::vector<asked_point> result;
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference).record;
        const auto* prism = found ? std::get_if<prism_domain>(&found->value) : nullptr;
        if (!prism || prism->space.id != room)
            continue;
        const ground_frame frame{prism->footprint.frame, 0};
        const auto pose = pose_for(row.pose);
        const auto heights = placed_prism_heights(fp, *prism, pose_ptr(pose));
        const auto* pair = std::get_if<prism_height_pair>(&heights);
        if (!pair) {
            FAIL("The heights of room " << room << " have no exact value");
            return {};
        }
        const auto middle_y = (pair->first.to_double(fp) + pair->second.to_double(fp)) / 2;
        for (std::size_t rank = 0; rank < prism->footprint.rects.size() + prism->footprint.rings.size(); ++rank) {
            const membership_prism_piece piece{prism->footprint, rank};
            std::vector<std::array<double, 2>> ring;
            for (std::size_t corner = 0; corner < piece.size(); ++corner) {
                const auto placed = surface_vertex(fp, frame, pose_ptr(pose), piece.address(corner));
                if (const auto* point = std::get_if<exact_xz>(&placed))
                    ring.push_back({point->x.to_double(fp), point->z.to_double(fp)});
            }
            if (ring.size() == piece.size())
                add_points(ring, static_cast<float>(middle_y), result);
        }
    }
    return result;
}

membership_frame_point observer(const asked_point& point, float y) {
    constexpr double grid = 128;
    const membership_frame frame{static_cast<std::int16_t>(std::nearbyint(point.x / grid)),
                                 static_cast<std::int16_t>(std::nearbyint(point.z / grid))};
    return {frame, static_cast<float>(point.x - frame.x * grid), y, static_cast<float>(point.z - frame.z * grid)};
}

/// One set of prepared rooms and roofs.
class roof_source {
  public:
    explicit roof_source(roof_evaluation_buffer prepared) : buffer_(std::move(prepared)), scratch_(buffer_) {}

    struct answer {
        membership_status status;
        std::string room;
        std::optional<std::array<bool, 4>> channels;

        bool operator==(const answer&) const = default;
    };

    answer ask(const membership_frame_point& point, std::string_view roof) {
        const auto said = buffer_.evaluate(point, roof_mode::automatic, scratch_);
        answer result{said.status, std::string(said.space.value_or("")), {}};
        if (const auto row = std::ranges::find(said.rows, roof, &roof_intent_row::roof); row != said.rows.end())
            result.channels = {row->colour_visible, row->cast_shadows, row->camera_boom_blocks,
                               row->sky_picking_blocks};
        return result;
    }

  private:
    roof_evaluation_buffer buffer_;
    roof_evaluation_scratch scratch_;
};

std::ostream& operator<<(std::ostream& text, const roof_source::answer& said) {
    text << "status " << static_cast<unsigned>(said.status) << " room " << (said.room.empty() ? "<none>" : said.room);
    if (!said.channels)
        return text << " no roof";
    text << " channels ";
    for (const auto channel : *said.channels)
        text << channel;
    return text;
}

/// What the links of the map say: the roof hides while the room of the observer is one of its rooms, below the height
/// of that link.
bool links_hide(std::span<const linked_room> links, std::string_view roof, const roof_source::answer& said, float y) {
    return said.status == membership_status::resolved && std::ranges::any_of(links, [&](const linked_room& linked) {
               return linked.link.roof.id == roof && linked.room == said.room && y < linked.link.above_y;
           });
}

/// A window knows no room beyond its rectangle and keeps the roof visible there.
bool keeps_visible(const roof_source::answer& said) {
    return said.status == membership_status::missing_geometry && said.room.empty() && said.channels == roof_shown;
}

/// The cell that a roof with merged distant models asks. It is a kilometre wide and can meet the normal patch limit, as
/// it does in C#, so its window comes with raised ones.
scene_acquisition_result cell_of(const open_map& map, const scoped_scene& window,
                                 const effective_resolved_placement& roof) {
    const auto& position = roof.presentation.position;
    const auto tile = window.generation().lease().picture().root->tile_size();
    const auto key = placement_cell_for("oracle", {position.x, position.z}, tile, true);
    REQUIRE(std::holds_alternative<placement_cell_key>(key));
    return acquire_placement_cell(map, window, std::get<placement_cell_key>(key)).acquired;
}

struct held_roof {
    linked_room linked;
    const effective_resolved_placement* roof;
};

std::vector<held_roof> held_roofs(const effective_product& product, std::span<const linked_room> links,
                                  const scene_box& draw) {
    std::vector<held_roof> result;
    for (const auto& linked : links)
        for (const auto& placement : product.seating().placements) {
            const auto& at = placement.presentation.position;
            if (placement.id == linked.link.roof.id && at.x >= draw.min_x && at.x <= draw.max_x && at.z >= draw.min_z &&
                at.z <= draw.max_z)
                result.push_back({linked, &placement});
        }
    return result;
}

struct roof_sources {
    roof_source& whole;
    roof_source& window;
    roof_source& cell;
};

std::optional<std::string> compare_roof(const held_roof& held, std::span<const linked_room> links,
                                        std::span<const asked_point> points, const membership_rect& rectangle,
                                        roof_sources sources, hidden_roofs_seen& seen) {
    const auto above = held.linked.link.above_y;
    const auto below = std::nextafter(above, -std::numeric_limits<float>::infinity());
    for (const auto& point : points)
        for (const float y : {point.middle_y, above - 1, below, above}) {
            const auto at = observer(point, y);
            const auto wanted = sources.whole.ask(at, held.roof->id);
            const auto by_window = sources.window.ask(at, held.roof->id);
            const auto by_cell = sources.cell.ask(at, held.roof->id);
            const auto within = window_contains(rectangle, static_cast<float>(point.x), static_cast<float>(point.z));
            const auto unknown = !within && by_window != wanted && keeps_visible(by_window);
            const auto hides = links_hide(links, held.roof->id, wanted, y);
            if (wanted.channels != (hides ? roof_hidden : roof_shown) || by_cell != wanted ||
                (by_window != wanted && !unknown)) {
                std::ostringstream text;
                text << "linked roof " << held.roof->id << ' ' << point.place << ' ' << held.linked.room << " at "
                     << point.x << ',' << y << ',' << point.z << " its links " << (hides ? "hide" : "show")
                     << " it, whole " << wanted << " window " << by_window << " cell " << by_cell;
                return text.str();
            }
            if (!hides)
                continue;
            ++(within ? seen.in_window : seen.from_beside);
            if (unknown)
                seen.visible_from_beside.insert(std::string(held.roof->id) + " for somebody in " + wanted.room);
        }
    return std::nullopt;
}

/// A cell is drawn only when every room lies on the ground of its parent and no two rooms share a place.
bool accepts_undrawn(const roof_prepare_result& failure) {
    return failure.status() == roof_prepare_status::invalid && failure.reason() &&
           (failure.reason()->detail.reason == refusal_reason::space_prism_outside_parent ||
            failure.reason()->detail.reason == refusal_reason::space_occupied_overlap);
}

std::string undrawn_cell(std::string_view roof, const roof_prepare_result& failure) {
    const auto past_ground = failure.reason()->detail.reason == refusal_reason::space_prism_outside_parent;
    return std::string(roof) + (past_ground ? " with a room past its ground" : " with rooms over each other");
}

} // namespace

std::optional<comparison> compare_hidden_roofs(const open_map& map, const scoped_scene& narrow,
                                               const scoped_scene& whole, const scene_scope& scope,
                                               hidden_roofs_seen& seen) {
    constexpr auto needed = static_cast<unsigned>(scene_channels::placements) |
                            static_cast<unsigned>(scene_channels::rooms) |
                            static_cast<unsigned>(scene_channels::annotations);
    if ((static_cast<unsigned>(scope.channels) & needed) != needed)
        return std::nullopt;
    const auto& product = whole.product();
    const auto links = linked_rooms(product.roofs().intent);
    const auto held = held_roofs(product, links, scope.draw);
    if (held.empty())
        return std::nullopt;
    const auto different = [](std::string text) { return comparison{outcome::difference, std::move(text)}; };
    membership_rect rectangle;
    if (scope_rectangle(scope.surfaces, rectangle) != exact_status::ok)
        return different("could not place the physical rectangle");

    constexpr float anywhere = 0x1p22F;
    const authored_topology raw(
        product.context().source(),
        {{}, {-anywhere, -anywhere}, {anywhere, anywhere}, {}, {}, oracle_roles, {}, whole_query()});
    const auto complete = product.bind_building_intent(raw.view());
    const auto expected =
        roof_evaluation_buffer::prepare({complete, product.roofs().intent, {unlimited, unlimited}, true, false});
    if (!expected.buffer)
        return expected.status() == roof_prepare_status::not_representable
                   ? comparison{outcome::whole_refusal, "roofs of the whole map", {}, "linked roofs NotRepresentable"}
                   : different("linked roofs of the whole map were not prepared");
    const auto view = narrow.surface_view();
    const auto own = roof_evaluation_buffer::prepare({view, narrow.product().roofs().intent, {}, true, false});
    if (!own.buffer)
        return different("linked roofs of the window were not prepared");
    auto wide = scope;
    wide.surfaces.limits = whole_query();
    const auto window = acquire_scene(map, narrow.generation_owner(), wide, whole_limits());
    if (!window.scene)
        return different("the window of the roof cells was refused");
    const auto whole_rooms_invalid = [&] {
        constexpr bool strict = true;
        return roof_evaluation_buffer::prepare({complete, product.roofs().intent, {unlimited, unlimited}, true, false},
                                               strict)
                   .status() == roof_prepare_status::invalid;
    };
    std::set<std::string_view> drawn_roofs;
    roof_source by_whole(*expected.buffer);
    roof_source by_window(*own.buffer);
    for (const auto& row : held) {
        const auto scene = cell_of(map, *window.scene, *row.roof);
        const auto drawn = prepare_placement_roofs(scene, {unlimited, unlimited}, true);
        if (const auto* failure = std::get_if<roof_prepare_result>(&drawn)) {
            if (!accepts_undrawn(*failure) || !whole_rooms_invalid())
                return different("linked roof " + std::string(row.roof->id) + " is refused by its cell");
            seen.undrawn_cells.insert(undrawn_cell(row.roof->id, *failure));
        } else {
            drawn_roofs.insert(row.roof->id);
        }
        const auto cell = prepare_placement_roofs(scene, {unlimited, unlimited}, false);
        const auto* ready = std::get_if<placement_roof_product>(&cell);
        if (!ready)
            return different("linked roof " + std::string(row.roof->id) + " has no cell");
        roof_source by_cell(ready->evaluation);
        if (auto difference = compare_roof(row, links, points_of(complete, row.linked.room), rectangle,
                                           {by_whole, by_window, by_cell}, seen))
            return different(std::move(*difference));
    }
    seen.drawn_cells = drawn_roofs.size();
    return std::nullopt;
}

} // namespace map_window_oracle
