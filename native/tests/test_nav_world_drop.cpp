#include "nav_level_world.hpp"
#include "worlddata/nav/footprint_geometry.hpp"

#include <array>
#include <functional>

using nav_test::level_map;
using nav_test::nav::direction;
using nav_test::nav::node;

namespace {

namespace nav = nav_test::nav;

/// What the call says about one drop, with room for its columns and its record.
struct read_drop {
    std::vector<uint32_t> starts;
    std::vector<khaoz_nav_surface> surfaces;
    std::vector<khaoz_nav_descent_face> faces;
    std::vector<khaoz_nav_shape_point> points;
    std::vector<khaoz_nav_shape_owner> owners;
    std::vector<uint8_t> names, fringe;
    khaoz_nav_drop_rows rows{};

    read_drop(khaoz_worldstore_token view, khaoz_nav_stand from, khaoz_nav_stand to, uint32_t close_missing = 0) {
        rows.byte_size = sizeof(rows);
        rows.abi_version = khaoz_native_abi_version();
        rows.from = from;
        rows.to = to;
        rows.close_missing = close_missing;
        REQUIRE(khaoz_nav_world_read_drop(view, &rows) == KHAOZ_OK);
        starts.resize(rows.starts_needed);
        surfaces.resize(rows.surfaces_needed);
        if (starts.empty())
            return;
        rows.starts = starts.data();
        rows.surfaces = surfaces.data();
        rows.start_capacity = rows.starts_needed;
        rows.surface_capacity = rows.surfaces_needed;
        auto& record = rows.descent;
        const auto room = [](auto& rows_of, auto*& first, uint32_t& capacity, uint32_t needed) {
            rows_of.resize(needed);
            first = needed == 0 ? nullptr : rows_of.data();
            capacity = needed;
        };
        room(faces, record.faces, record.face_capacity, record.faces_needed);
        room(points, record.points, record.point_capacity, record.points_needed);
        room(owners, record.owners, record.owner_capacity, record.owners_needed);
        room(names, record.names, record.name_capacity, record.names_needed);
        room(fringe, record.fringe, record.fringe_capacity, record.fringe_needed);
        REQUIRE(khaoz_nav_world_read_drop(view, &rows) == KHAOZ_OK);
    }
    [[nodiscard]] uint8_t verdict() const noexcept { return rows.verdict.verdict; }
    /// Whether it says nothing beside its verdict.
    [[nodiscard]] bool empty() const noexcept {
        return rows.kind == KHAOZ_NAV_DROP_NONE && rows.starts_needed == 0 && rows.surfaces_needed == 0 &&
               rows.trial.slices == 0 && rows.from_ground.width == 0 && rows.to_ground.width == 0 &&
               rows.descent.faces_needed == 0 && rows.descent.fringe_needed == 0 && rows.descent.way.width == 0;
    }
};

/// The box of columns that a body at rest in the middle of one can touch from half a cell beside it.
int reach_of(const level_map& map) { return static_cast<int>(map.radius / map.cell) + 1; }

using block_filter = std::function<bool(nav::block_place)>;

/// Compares the columns with those that the map was made from, where a route holds them.
void check_columns(
    const read_drop& read, const level_map& map, std::span<const node> ends, direction first,
    const block_filter& there = [](nav::block_place) { return true; }) {
    const int reach = reach_of(map);
    const std::array boxes{read.rows.from_ground, read.rows.to_ground};
    std::size_t column = 0;
    std::size_t empty = 0;
    for (std::size_t end = 0; end < ends.size(); ++end) {
        const auto [x, z, width, height] = boxes.at(end);
        CHECK(x == ends[end].x + first.x - reach);
        CHECK(z == ends[end].z + first.z - reach);
        CHECK(width == 2 * reach + 1);
        CHECK(height == width);
        const auto middle = [&](int at) { return (static_cast<float>(at) + 0.5F) * map.cell; };
        const khaoz_nav_vector feet{middle(ends[end].x), 0.0F, middle(ends[end].z)};
        for (int at_z = z - first.z; at_z < z - first.z + height; ++at_z)
            for (int at_x = x - first.x; at_x < x - first.x + width; ++at_x) {
                const double cell = map.cell;
                const bool held =
                    nav::touches({feet, feet}, {(at_x - 0.5) * cell, (at_z - 0.5) * cell, 2.0 * cell}, map.radius) &&
                    there(nav::block_of(at_x + first.x, at_z + first.z));
                const auto wanted = held ? map.captured(at_x, at_z) : std::vector<khaoz_nav_surface>{};
                empty += wanted.empty();
                const auto begin = read.starts.at(column++);
                REQUIRE(read.starts.at(column) == begin + wanted.size());
                for (std::size_t i = 0; i < wanted.size(); ++i) {
                    CHECK(read.surfaces.at(begin + i).height == wanted[i].height);
                    CHECK(read.surfaces.at(begin + i).headroom == wanted[i].headroom);
                    CHECK(read.surfaces.at(begin + i).areas == wanted[i].areas);
                }
            }
    }
    CHECK(read.starts.size() == column + 1);
    CHECK(read.starts.back() == read.surfaces.size());
    // The corners of the boxes at least.
    CHECK(empty >= 8);
}

/// Ground three metres under a ledge, with an edge at column 20 and one drop.
level_map cliff(double radius) {
    level_map map(40, 9);
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x)
            map.at({0, x, z}) = x < 20 ? 3.0F : 0.0F;
    map.radius = radius;
    map.link(KHAOZ_NAV_LINK_DROP, {0, 17, 4}, {0, 22, 4});
    return map;
}

khaoz_nav_stand on(node cell, direction first) { return {cell.x + first.x, cell.z + first.z, 0}; }

} // namespace

TEST_SUITE("nav_world_drop") {
    TEST_CASE("a drop says both ends at rest, its kind, the numbers of its body and the ground under both feet") {
        auto narrow = cliff(0.3);
        narrow.areas[{22, 5}] = 4;
        narrow.lift = 0.05F;
        auto wide = narrow;
        wide.radius = 0.7;
        // Only the wide body leaves the ledge over a slope.
        wide.links.back().terrain = 1;
        for (auto* map : {&narrow, &wide})
            map->link(KHAOZ_NAV_LINK_HOP, {0, 25, 4}, {0, 28, 4});
        const std::array ends{node{0, 17, 4}, node{0, 22, 4}};
        // Within a block, over a border and over a corner of squares.
        for (const auto first : {direction{0, 0}, direction{44, 58}, direction{-20, 252}}) {
            CAPTURE(first.x);
            const nav_test::held_map one(narrow);
            const nav_test::held_map two(wide);
            const auto pieces = nav_test::cut_and_read({{one.whole.bodies[0], two.whole.bodies[0]}, {}, {}, first, {}});
            const nav_test::world_token world(pieces);
            for (const uint32_t body : {0U, 1U}) {
                CAPTURE(body);
                const auto& map = body == 0 ? narrow : wide;
                khaoz_worldstore_token view = 0;
                REQUIRE(khaoz_nav_world_view(world.value(), body, 0, &view) == KHAOZ_OK);
                const read_drop read(view, on(ends[0], first), on(ends[1], first));
                REQUIRE(read.verdict() == nav_test::yes);
                CHECK(read.rows.kind == (body == 0 ? KHAOZ_NAV_DROP_EDGE : KHAOZ_NAV_DROP_SLOPE));
                CHECK(read.rows.trial.slice_seconds == 0.05F);
                CHECK(read.rows.trial.slices == 240 + body);
                CHECK(read.rows.trial.live_faces == 4096 + body);
                const auto& layer = one.whole.bodies[0]->owner->layers[0];
                const std::array feet{read.rows.from_feet, read.rows.to_feet};
                for (std::size_t end = 0; end < 2; ++end) {
                    const auto resting = layer.feet(ends[end].x, ends[end].z);
                    CHECK(feet[end].x == resting.x);
                    CHECK(feet[end].y == resting.y);
                    CHECK(feet[end].z == resting.z);
                }
                check_columns(read, map, ends, first);
                // The other way round, a hop, beside it and for a rank that is not there.
                CHECK(read_drop(view, on(ends[1], first), on(ends[0], first)).verdict() == nav_test::no);
                CHECK(read_drop(view, on({0, 25, 4}, first), on({0, 28, 4}, first)).verdict() == nav_test::no);
                const read_drop beside(view, on({0, 17, 3}, first), on(ends[1], first));
                CHECK(beside.verdict() == nav_test::no);
                CHECK(beside.empty());
                auto above = on(ends[0], first);
                above.rank = 1;
                CHECK(read_drop(view, above, on(ends[1], first)).verdict() == nav_test::no);
                above.rank = KHAOZ_NAV_NO_RANK;
                CHECK(read_drop(view, above, on(ends[1], first)).verdict() == nav_test::no);
                CHECK(khaoz_nav_world_release(view) == KHAOZ_OK);
            }
        }
    }

    TEST_CASE("a view without the area of a landing has no drop to it") {
        auto map = cliff(0.2);
        map.areas[{22, 4}] = 4;
        const nav_test::level_world world(map, {44, 20});
        khaoz_worldstore_token without = 0;
        REQUIRE(khaoz_nav_world_view(world.token(), 0, 4, &without) == KHAOZ_OK);
        const auto from = on({0, 17, 4}, {44, 20});
        const auto to = on({0, 22, 4}, {44, 20});
        CHECK(read_drop(world.token(), from, to).verdict() == nav_test::yes);
        CHECK(read_drop(without, from, to).verdict() == nav_test::no);
        CHECK(khaoz_nav_world_release(without) == KHAOZ_OK);
    }

    TEST_CASE("a drop is read over the blocks that its route holds and names one of them that lacks") {
        level_map map(20, 20);
        for (int z = 0; z < 20; ++z)
            for (int x = 0; x < 20; ++x)
                map.at({0, x, z}) = x < 10 ? 0.0F : 3.0F;
        map.radius = 0.3;
        const std::array ends{node{0, 12, 12}, node{0, 7, 12}};
        map.link(KHAOZ_NAV_LINK_DROP, {0, 12, 12}, {0, 7, 12});
        // Two columns from a corner of four blocks, so that only the corner of a box lies in the last one.
        const direction first{50, 50};
        const auto from = on(ends[0], first);
        const auto to = on(ends[1], first);
        const auto rests = [&](const nav_test::level_world& world, node cell) { return world.loaded().feet(cell); };
        const auto is = [](khaoz_nav_block_place a, nav::block_place b) { return a.x == b.x && a.z == b.z; };

        const nav_test::level_world world(map, first);
        const nav_test::kept_route route(world.token(), rests(world, ends[0]), rests(world, ends[1]), map.radius);
        REQUIRE(route.count() == 2);
        REQUIRE(route.waypoints[1].kind == KHAOZ_NAV_WAYPOINT_DROP);
        world.change(std::array{khaoz_nav_block_place{1, 1}});
        CHECK(route.current());
        check_columns(read_drop(world.token(), from, to), map, ends, first);

        for (const khaoz_nav_block_place gone : {khaoz_nav_block_place{1, 0}, khaoz_nav_block_place{0, 1}}) {
            CAPTURE(gone.x);
            const nav_test::level_world other(map, first);
            const nav_test::kept_route held(other.token(), rests(other, ends[0]), rests(other, ends[1]), map.radius);
            other.change(std::array{gone});
            CHECK_FALSE(held.current());
            const read_drop lacking(other.token(), from, to);
            REQUIRE(lacking.verdict() == nav_test::lacks);
            CHECK(lacking.rows.verdict.need.present == 1);
            CHECK(is(lacking.rows.verdict.need.block, {gone.x, gone.z}));
            CHECK(lacking.empty());
            const read_drop closed(other.token(), from, to, 1);
            REQUIRE(closed.verdict() == nav_test::yes);
            CHECK(closed.rows.verdict.need.present == 0);
            check_columns(closed, map, ends, first, [&](nav::block_place place) { return !is(gone, place); });
        }

        const nav_test::level_world bare(map, first);
        bare.change(std::array{khaoz_nav_block_place{0, 0}});
        const read_drop nowhere(bare.token(), from, to);
        CHECK(nowhere.verdict() == nav_test::lacks);
        CHECK(is(nowhere.rows.verdict.need.block, {0, 0}));
        const read_drop closed(bare.token(), from, to, 1);
        CHECK(closed.verdict() == nav_test::no);
        CHECK(closed.empty());
    }

    TEST_CASE("the end of the world is no block that lacks") {
        const auto map = cliff(0.3);
        // The box of the landing reaches beyond the last row of a world that ends within a block.
        auto low = map;
        low.links.clear();
        low.link(KHAOZ_NAV_LINK_DROP, {0, 17, 7}, {0, 22, 8});
        const nav_test::level_world world(low);
        const read_drop read(world.token(), on({0, 17, 7}, {0, 0}), on({0, 22, 8}, {0, 0}));
        REQUIRE(read.verdict() == nav_test::yes);
        // Two rows of five columns lie beyond it.
        const auto below = read.starts.size() - 1 - 10;
        CHECK(read.starts.at(below) == read.starts.back());
        CHECK(read.starts.at(below - 1) < read.starts.back());
    }

    TEST_CASE("a wrong call for a drop writes nothing, and too little room says how much it takes") {
        const nav_test::level_world world(cliff(0.3), {44, 20});
        const auto from = on({0, 17, 4}, {44, 20});
        const auto to = on({0, 22, 4}, {44, 20});
        read_drop good(world.token(), from, to);
        auto rows = good.rows;
        rows.surface_capacity = rows.surfaces_needed - 1;
        rows.from_feet = {};
        rows.starts_needed = rows.surfaces_needed = 0;
        good.surfaces[0].height = 77.0F;
        CHECK(khaoz_nav_world_read_drop(world.token(), &rows) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(rows.starts_needed == good.rows.starts_needed);
        CHECK(rows.surfaces_needed == good.rows.surfaces_needed);
        CHECK(rows.from_feet.y == good.rows.from_feet.y);
        CHECK(rows.verdict.verdict == nav_test::yes);
        CHECK(good.surfaces[0].height == 77.0F);

        const auto refused = [&](khaoz_nav_drop_rows wrong, khaoz_status status) {
            wrong.kind = 9;
            CHECK(khaoz_nav_world_read_drop(world.token(), &wrong) == status);
            CHECK(wrong.kind == 9);
        };
        auto wrong = good.rows;
        wrong.close_missing = 2;
        refused(wrong, KHAOZ_ERROR_INVALID_ARGUMENT);
        wrong = good.rows;
        wrong.starts = nullptr;
        refused(wrong, KHAOZ_ERROR_INVALID_ARGUMENT);
        union shared_rows {
            std::array<uint32_t, 64> starts;
            std::array<khaoz_nav_surface, 64> surfaces;
            shared_rows() : starts{} {}
        } shared;
        wrong = good.rows;
        wrong.starts = shared.starts.data();
        wrong.surfaces = shared.surfaces.data();
        refused(wrong, KHAOZ_ERROR_INVALID_ARGUMENT);
        wrong = good.rows;
        wrong.byte_size -= 8;
        refused(wrong, KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_nav_world_read_drop(world.token(), nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        rows = good.rows;
        CHECK(khaoz_nav_world_read_drop(world.loaded().held.token.value, &rows) == KHAOZ_ERROR_WRONG_KIND);
    }
}
