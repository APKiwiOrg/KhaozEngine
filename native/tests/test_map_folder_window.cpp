#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"
#include "map_open_folder.hpp"
#include "map_page_trace.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_read_squares.hpp"
#include "map_terrain_mesh_trace.hpp"
#include "map_wide_ground.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_reading.hpp"
#include "worlddata/map/folder_root.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_rows.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/terrain_window.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::array<std::string_view, 6> public_maps{"cave", "river", "rooms", "shore", "stacked", "yard"};
constexpr std::array all_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr std::uint64_t enough = std::uint64_t{1} << 30U;

/// One public map in both formats.
class both_formats {
  public:
    explicit both_formats(std::string_view name)
        : both_formats(open_map::from_folder(path("fixtures/map/maps/", name, "/tiled")),
                       path("fixtures/map/format-10/", name, ""), name) {}
    explicit both_formats(const wide_ground& made)
        : both_formats(open_map::from_file(made.nine()), made.ten(), "river") {}
    both_formats(open_map_result opened, std::string place, std::string_view models)
        : map(map_trace::opened(std::move(opened))), folder(std::move(place)) {
        const auto lease = map->lease();
        auto graph = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, models));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(graph));
        assets = std::get<std::shared_ptr<const verified_assets>>(std::move(graph));
        auto captured = scene_generation::capture(*map, assets);
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
        nine = std::get<std::shared_ptr<const scene_generation>>(std::move(captured));
    }

    /// A source of its own, because a window of a folder has one.
    [[nodiscard]] std::shared_ptr<const folder_scene_source> ten(std::uint64_t limit = enough) const {
        auto opened = folder_scene_source::open(folder, assets, limit);
        if (const auto* failure = std::get_if<folder_failure>(&opened))
            FAIL(describe(*failure));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
    }

    std::unique_ptr<open_map> map;
    std::string folder;
    std::shared_ptr<const verified_assets> assets;
    std::shared_ptr<const scene_generation> nine;

  private:
    static std::string path(std::string_view before, std::string_view name, std::string_view after) {
        return std::string(before).append(name).append(after);
    }
};

struct ground_box {
    double min_x;
    double min_z;
    double max_x;
    double max_z;
};

scene_scope scope_of(const ground_box& box, scene_channels channels = scene_channels::terrain) {
    constexpr double frame = 128;
    const membership_frame middle{static_cast<std::int16_t>(std::floor((box.min_x + box.max_x) / 2 / frame)),
                                  static_cast<std::int16_t>(std::floor((box.min_z + box.max_z) / 2 / frame))};
    const auto x = [&](double metres) { return static_cast<float>(metres - middle.x * frame); };
    const auto z = [&](double metres) { return static_cast<float>(metres - middle.z * frame); };
    return {{middle, {x(box.min_x), z(box.min_z)}, {x(box.max_x), z(box.max_z)}, {}, {}, all_roles, {}, {}},
            {box.min_x, -64, box.min_z, box.max_x, 64, box.max_z},
            channels};
}

void write_pose(std::ostream& out, const std::optional<space_pose>& pose) {
    if (pose)
        out << " at " << pose->x << ' ' << pose->y << ' ' << pose->z << ' ' << pose->yaw_radians << ' ' << pose->scale;
}

/// Everything that a window holds of its ground. A floor without any cell is the one entry that may differ, and the
/// digest over all patches of a floor stands only in format 9.
std::string ground_of(const scoped_scene& scene, const scene_generation& nine) {
    const auto view = scene.surface_view();
    std::ostringstream out;
    for (const auto& patch : scene.patches())
        out << "holds " << scene_patch_id(patch.patch->data().key) << '\n';
    for (const auto& surface : view.surfaces) {
        if (nine.patches_of(surface.ground.id).empty())
            continue;
        out << "floor " << surface.ground.id << ' ' << int{surface.ground.role} << ' ' << int{surface.ground.policy}
            << ' ' << surface.ground.paint_priority << ' ' << surface.paint_target.value_or("-");
        write_pose(out, surface.pose);
        if (surface.indoor)
            out << " in " << surface.indoor->parent_space.id;
        out << '\n';
    }
    for (const auto& read : view.reads)
        out << "patch " << scene_patch_id(read.key) << ' ' << static_cast<int>(read.status) << ' ' << read.digest << ' '
            << (read.payload != nullptr) << (read.aside ? " aside" : "") << '\n';
    for (const auto& empty : view.known_empty)
        if (!nine.patches_of(empty.surface_id).empty())
            out << "empty " << empty.surface_id << ' ' << empty.slots.min_x << ' ' << empty.slots.min_z << ' '
                << empty.slots.max_x << ' ' << empty.slots.max_z << '\n';
    for (const auto& record : view.records) {
        out << "record " << record.reference.id << " on " << scene_patch_id(record.reference.anchor);
        write_pose(out, record.pose);
        out << '\n';
    }
    out << "missing " << view.unavailable.size() << '\n';
    return out.str();
}

std::string told(const refusal& detail) {
    std::string text("refused ");
    return text.append(std::to_string(static_cast<int>(detail.reason)))
        .append(" ")
        .append(detail.budget().view())
        .append(" ")
        .append(detail.field_path().view());
}

/// The terrain of a window, or why both formats have none.
std::string mesh_of(const scoped_scene& scene) {
    auto input = prepare_terrain_window(scene.surface_view(), scene.product().paint_regions());
    if (const auto* refused = std::get_if<refusal>(&input))
        return told(*refused);
    auto meshed = mesh_terrain_window(std::get<terrain_window_input>(input));
    if (const auto* refused = std::get_if<refusal>(&meshed))
        return told(*refused);
    const auto& window = std::get<terrain_window_mesh>(meshed);
    std::ostringstream out;
    for (const auto& part : window.parts) {
        out << part.face_count << ' '
            << map_terrain_mesh_trace::mesh_digest(
                   std::span{window.mesh.vertices}.subspan(part.vertex_first, part.vertex_count),
                   std::span{window.mesh.indices}.subspan(part.vertex_first, part.vertex_count),
                   std::span{window.mesh.triangles}.subspan(part.face_first, part.face_count));
        for (const double bound : part.bounds)
            out << ' ' << bound;
        out << '\n';
    }
    return out.str();
}

refusal reason_of(const std::optional<refusal>& detail) {
    REQUIRE(detail.has_value());
    return detail.value_or(refusal(refusal_reason::out_of_memory));
}

bool of_a_later_step(const std::optional<refusal>& detail) {
    return detail && detail->operation().view() == "FolderScene";
}

bool same_pose(const effective_transform& first, const effective_transform& second) {
    return first.x == second.x && first.y == second.y && first.z == second.z &&
           first.yaw_radians == second.yaw_radians && first.scale == second.scale;
}

struct compared_windows {
    std::size_t equal = 0;
    std::size_t with_ground = 0;
    std::size_t later = 0;
    std::size_t meshes = 0;
    /// Why the last window without a mesh has none.
    std::string why;
    folder_load_counts most{};
};

void compare_window(const both_formats& map, const ground_box& box, compared_windows& counts) {
    CAPTURE(box.min_x);
    CAPTURE(box.min_z);
    const auto scope = scope_of(box);
    const auto ten = map.ten();
    const auto folder = acquire_scene(scene_manifest{}, ten, scope, {});
    if (of_a_later_step(folder.detail)) {
        ++counts.later;
        return;
    }
    const auto pinned = acquire_scene(*map.map, map.nine, scope, {});
    CHECK(static_cast<int>(folder.status) == static_cast<int>(pinned.status));
    CHECK((folder.scene != nullptr) == (pinned.scene != nullptr));
    counts.most.rounds = std::max(counts.most.rounds, ten->loads().rounds);
    counts.most.single = std::max(counts.most.single, ten->loads().single);
    if (!folder.scene || !pinned.scene)
        return;
    const auto expected = ground_of(*pinned.scene, *map.nine);
    CHECK(ground_of(*folder.scene, *map.nine) == expected);
    const auto mesh = mesh_of(*pinned.scene);
    CHECK(mesh_of(*folder.scene) == mesh);
    CAPTURE(mesh);
    if (mesh.starts_with("refused"))
        counts.why = mesh;
    else
        ++counts.meshes;
    ++counts.equal;
    counts.with_ground += expected.find("patch ") != std::string::npos ? 1 : 0;
}

} // namespace

TEST_CASE("a terrain window of a map folder has the ground and the mesh of format 9" *
          doctest::test_suite("map_folder_window")) {
    compared_windows river;
    for (const auto name : public_maps) {
        CAPTURE(name);
        const both_formats map(name);
        compared_windows counts;
        // The boxes of the traced windows: one over four squares, a corner and a border of the world, outside of it,
        // and all of it. Then one that is exactly a square, and its borders.
        for (const auto& box : {ground_box{-8, -8, 16, 12},
                                {-32129, -32129, -32127, -32127},
                                {-32128.25, -4, -32127.75, 4},
                                {32158, 32158, 32159, 32159},
                                {-32129, -32129, 32129, 32129},
                                {0, 0, 64, 64},
                                {-64, -64, 0, 0},
                                {-64, 0, 0, 64},
                                {0, -64, 64, 0},
                                {63, 63, 65, 65}})
            compare_window(map, box, counts);
        for (const auto* row : map.nine->metadata())
            if (const auto& box = row->bounds; box && row->key.kind == "Patch")
                compare_window(map, {box->min_x, box->min_z, box->max_x, box->max_z}, counts);
        CHECK(counts.equal > 0);
        MESSAGE(name << ": " << counts.equal << " equal, " << counts.with_ground << " with ground, " << counts.meshes
                     << " with a mesh, " << counts.later << " for a later step, at most " << counts.most.single
                     << " loads in " << counts.most.rounds << " rounds after the first batch");
        if (name == "river")
            river = counts;
    }
    CHECK(river.later == 0);
    // All that a window of this map needs comes in one go.
    CHECK(river.most.rounds == 0);
    CHECK(river.with_ground >= 4);
}

TEST_CASE("a window over many squares is equal in both formats, with walls that stand on their borders" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    // Squares on both sides of the borders of four regions.
    const both_formats map(wide_ground(made.path, {{-4, -3}, {3, 2}}, wide_form::strips));
    compared_windows counts;
    for (const auto& box : {ground_box{10, 10, 30, 30}, ground_box{60, 20, 62, 40}, ground_box{0, 0, 64, 64},
                            ground_box{-100, -100, 90, 60}, ground_box{-256, -192, -200, -130}})
        compare_window(map, box, counts);
    CHECK(counts.most.rounds == 0);
    for (const auto& box : {ground_box{190, 120, 300, 200}, ground_box{135, 140, 185, 170}})
        compare_window(map, box, counts);
    CHECK(counts.equal == 7);
    CHECK(counts.with_ground == 7);
    CAPTURE(counts.why);
    CHECK(counts.meshes == 7);
    // Only the wide patch of the coarse floor brings squares that no window takes at its start.
    MESSAGE("at most " << counts.most.single << " loads in " << counts.most.rounds << " rounds after the first batch");

    // A wall belongs to one patch and is listed with the other one that it touches.
    const auto scope = scope_of({70, 20, 90, 40});
    const auto nine = acquire_scene(*map.map, map.nine, scope, {}),
               ten = acquire_scene(scene_manifest{}, map.ten(), scope, {});
    REQUIRE((nine.scene && ten.scene));
    const auto has_wall = [](const scene_acquisition_result& answer) {
        return std::ranges::any_of(answer.scene->surface_view().records,
                                   [](const auto& record) { return record.reference.id == "wall_0_0"; });
    };
    CHECK(has_wall(nine));
    CHECK(has_wall(ten));
}

TEST_CASE("a map folder answers about its floors, patches and records as format 9" *
          doctest::test_suite("map_folder_window")) {
    for (const auto name : public_maps) {
        CAPTURE(name);
        const both_formats map(name);
        const auto& nine = *map.nine;
        for (const auto& expected : nine.lease().picture().surfaces) {
            const auto id = expected.ground.id;
            CAPTURE(id);
            const auto ten = map.ten();
            const auto* floor = ten->surface(id);
            REQUIRE(floor != nullptr);
            CHECK(floor->ground.role == expected.ground.role);
            CHECK(floor->ground.policy == expected.ground.policy);
            CHECK(floor->ground.paint_priority == expected.ground.paint_priority);
            CHECK(floor->row->indoor_span.has_value() == expected.row->indoor_span.has_value());
            const auto* moved = nine.pose({"Surface", id});
            const auto* found = ten->pose({"Surface", id});
            REQUIRE((moved == nullptr) == (found == nullptr));
            if (moved != nullptr)
                CHECK(same_pose(moved->pose, found->pose));
        }
        const auto ten = map.ten();
        std::size_t records = 0;
        for (const auto& [id, entry] : nine.native().patches) {
            CAPTURE(id);
            const auto patch = ten->patch(id);
            REQUIRE(patch.has_value());
            CHECK(patch->id == id);
            CHECK(patch->key == entry->key.view());
            const auto* row = ten->row({"Patch", id});
            REQUIRE(row != nullptr);
            if (name != "yard" || entry->key.surface_id != "ledge")
                CHECK(row->digest == entry->semantic_sha256);
            const auto &box = filled(row->bounds), &same = filled(nine.row({"Patch", id})->bounds);
            CHECK(box.min_x == same.min_x);
            CHECK(box.max_z == same.max_z);
            for (const auto& record : entry->record_ids) {
                CAPTURE(record);
                // A source of its own, so that the name has to be looked up.
                const auto fresh = map.ten();
                const auto holder = fresh->record(record);
                REQUIRE(holder.has_value());
                // The outline of a part of the ledge lies in the patch of its cells, and format 9 has it in another
                // one.
                const bool moved = name == "yard" && record == "beside-outline";
                CHECK((*holder == entry->key.view()) != moved);
                ++records;
            }
        }
        CHECK(records == nine.native().records.size());
        CHECK_FALSE(ten->patch("nobody/0/0").has_value());
        CHECK(ten->surface("nobody") == nullptr);
        CHECK_FALSE(ten->record("nobody").has_value());
    }
}

TEST_CASE("a patch of a map folder is touched by the same records as in format 9, on all of its borders" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const both_formats maps[] = {both_formats("river"), both_formats("rooms"), both_formats("stacked"),
                                 both_formats(wide_ground(made.path, {{-4, -3}, {3, 2}}, wide_form::long_wall))};
    for (const auto& map : maps) {
        CAPTURE(map.folder);
        const auto lists = [&](const scene_source& source, const ground_box& box) {
            std::vector<const map_surface*> floors;
            for (const auto& floor : map.nine->lease().picture().surfaces)
                if (!map.nine->patches_of(floor.ground.id).empty())
                    floors.push_back(source.surface(floor.ground.id));
            auto opened = source.ground()->open(scope_of(box).surfaces, {.floors = floors});
            REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
            const auto session = std::get<std::unique_ptr<acquisition_source>>(std::move(opened));
            const auto found = session->find();
            REQUIRE(std::holds_alternative<acquisition_discovery>(found.value));
            std::map<std::string, std::string> touching;
            // The pieces of empty ground are the same. In format 9 they stand in the order of its pages.
            std::set<std::string> nothing;
            for (const auto& empty : std::get<acquisition_discovery>(found.value).found.known_empty)
                nothing.insert(empty.surface_id + " " + std::to_string(empty.slots.min_x) + " " +
                               std::to_string(empty.slots.min_z) + " " + std::to_string(empty.slots.max_x) + " " +
                               std::to_string(empty.slots.max_z) + "\n");
            for (const auto& piece : nothing)
                touching["nothing"].append(piece);
            for (const auto& patch : std::get<acquisition_discovery>(found.value).found.patches) {
                const auto records = session->incidents(patch.key.view());
                const auto* rows = std::get_if<std::optional<std::span<const surface_incident_record>>>(&records);
                REQUIRE((rows != nullptr && rows->has_value()));
                auto& text = touching[scene_patch_id(patch.key.view())];
                for (const auto& row : **rows)
                    text.append(row.id).append(" on ").append(scene_patch_id(row.anchor.view())).append("\n");
            }
            return touching;
        };
        // All patches at once, and each one in a window of its own, so that nothing beside it is loaded already.
        const ground_box whole{-256, -192, 256, 192};
        const auto all = lists(*map.nine, whole);
        CHECK(lists(*map.ten(), whole) == all);
        std::size_t touched = 0;
        for (const auto& [id, records] : all) {
            CAPTURE(id);
            if (id == "nothing")
                continue;
            const auto& box = filled(map.nine->row({"Patch", id})->bounds);
            const auto x = (box.min_x + box.max_x) / 2, z = (box.min_z + box.max_z) / 2;
            const auto alone = lists(*map.ten(), {x - 0.25, z - 0.25, x + 0.25, z + 0.25});
            REQUIRE(alone.contains(id));
            CHECK(alone.at(id) == records);
            touched += records.empty() ? 0 : 1;
        }
        CHECK(touched > 0);
    }
    // The long wall crosses this patch, and neither the wall nor one of its two lines stands in a square beside it.
    CHECK(maps[3].ten()->record("long-wall").has_value());
}

TEST_CASE("a patch beside the window is read for its records, and nobody looks around it until it is asked about" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const both_formats map(wide_ground(made.path, {{-4, -3}, {3, 2}}, wide_form::long_wall));
    const auto ten = map.ten();
    // The window lies over the middle patch, which the long wall crosses. One line of that wall stands in the other.
    const auto scope = scope_of({10, 20, 29, 35}).surfaces;
    const patch_key_view under{"floor", 0, -1}, beside{"floor", -2, -1};
    const auto opened = [&](const scene_source& source) {
        const std::array floors{source.surface("floor")};
        auto session = source.ground()->open(scope, {.floors = floors});
        REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(session));
        return std::get<std::unique_ptr<acquisition_source>>(std::move(session));
    };
    const auto nine = opened(*map.nine), folder = opened(*ten);
    for (auto* session : {nine.get(), folder.get()}) {
        const auto found = session->find();
        REQUIRE(std::holds_alternative<acquisition_discovery>(found.value));
        CHECK(std::get<acquisition_discovery>(found.value).found.patches.size() == 1);
        for (const auto key : {under, beside}) {
            const auto read = session->read(key);
            REQUIRE(std::holds_alternative<patch_answer>(read.value));
            const auto meets = session->meets(*std::get<patch_answer>(read.value).patch);
            REQUIRE(std::holds_alternative<bool>(meets));
            CHECK(std::get<bool>(meets) == (key == under));
        }
    }
    const auto touching = [](acquisition_source& session, patch_key_view key) {
        const auto records = session.incidents(key);
        const auto* rows = std::get_if<std::optional<std::span<const surface_incident_record>>>(&records);
        REQUIRE((rows != nullptr && rows->has_value()));
        std::set<std::string> names;
        for (const auto& row : **rows)
            names.insert(row.id);
        return names;
    };
    const auto near = touching(*folder, under);
    CHECK(near == touching(*nine, under));
    CHECK(near.contains("long-wall"));
    CHECK_FALSE(squares_of(*ten).contains({-3, 0}));
    // The list of the other patch is a whole one as well, with the wall on its border.
    const auto far = touching(*folder, beside);
    CHECK(far == touching(*nine, beside));
    CHECK(far.contains("wall_-3_0"));
    CHECK(squares_of(*ten).contains({-3, 0}));
}

TEST_CASE("a window that starts or ends a hair beside a border finds the same patches as in format 9" *
          doctest::test_suite("map_folder_window")) {
    // The corner in which four squares meet, and at a multiple of 512 m four regions too.
    struct cornered {
        both_formats map;
        double corner;
    };
    const map_trace::scratch_folder folders[4];
    const auto made = [&](std::size_t at, std::int32_t square) {
        const wide_ground wide(folders[at].path, {{square - 1, square - 1}, {square, square}},
                               wide_form::whole_squares);
        return cornered{both_formats(wide), square * 64.0};
    };
    const cornered maps[] = {{both_formats("river"), 0}, made(0, 0), made(1, 1), made(2, 8), made(3, -8)};
    const scene_row_filter patches{
        nullptr, [](const void*, const scene_resource& row) noexcept { return row.key.kind == "Patch"; }};
    const auto found = [&](const scene_source& source, const scene_box& box) {
        std::uint64_t visits = 0;
        std::vector<std::string> ids;
        for (const auto key : source.touching(box, scene_channels::terrain, patches, 100, visits))
            ids.emplace_back(key.id);
        return ids;
    };
    for (const auto& [map, corner] : maps) {
        CAPTURE(map.folder);
        CAPTURE(corner);
        // A scene widens the box of each patch by this and one rounding step.
        constexpr double widened = 1.0 / pose_quantum, far = 100'000;
        std::size_t over_the_border = 0;
        for (const double towards : {-far, far})
            for (const double step : {0.0, widened / 2, widened, 2 * widened}) {
                auto side = corner + std::copysign(step, towards);
                for (int rounding = 0; rounding < 3; ++rounding, side = std::nextafter(side, towards)) {
                    CAPTURE(side - corner);
                    const double in = corner + 20, out = corner + 23;
                    for (const auto& box :
                         {ground_box{side, in, side + 3, out}, ground_box{side - 3, in, side, out},
                          ground_box{in, side, out, side + 3}, ground_box{in, side - 3, out, side},
                          ground_box{side, side, side + 3, side + 3}, ground_box{side - 3, side - 3, side, side}}) {
                        const auto draw = scope_of(box).draw;
                        const auto expected = found(*map.nine, draw);
                        CHECK(found(*map.ten(), draw) == expected);
                        const bool outside = box.min_x > corner || box.max_x < corner;
                        over_the_border += outside && expected.size() == 4 ? 1 : 0;
                    }
                }
            }
        // Past the corner on each side, and still on all four patches.
        CHECK(over_the_border >= 2);
        compared_windows counts;
        for (const double side : {corner - widened / 2, corner + widened / 2}) {
            compare_window(map, {side, side, side + 3, side + 3}, counts);
            compare_window(map, {side - 3, side - 3, side, side}, counts);
        }
        CHECK(counts.equal == 4);
        CHECK(counts.with_ground == 4);
    }
}

TEST_CASE("an answer does not depend on what was read before" * doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const wide_ground wide(made.path, {{-4, -3}, {3, 2}}, wide_form::long_wall);
    const auto models = models_of("river");
    const scene_box box{135, -64, 140, 185, 64, 170};
    const auto names = [](const std::vector<const folder_patch*>& patches) {
        std::set<std::string> ids;
        for (const auto* patch : patches)
            ids.insert(patch->id);
        return ids;
    };
    const auto found_by = [&](bool batch, const scene_box& place) {
        folder_scene_loads loads(wide.ten(), models, enough);
        if (batch)
            loads.prepare_once(place);
        const auto found = loads.settled([&](auto& rows) { return rows.touching(place, scene_channels::terrain); });
        const auto near = loads.settled([&](auto& rows) { return rows.around(found); });
        return std::pair(names(found), names(near));
    };
    const auto slowly = found_by(false, box);
    CHECK(slowly == found_by(true, box));
    // Who has read a square knows the page of its region and not yet what reaches into it.
    folder_scene_loads loads(wide.ten(), models, enough);
    CHECK(loads.settled([](auto& rows) { return rows.patch({"floor", 2, -3}); }) != nullptr);
    CHECK(names(loads.settled([&](auto& rows) { return rows.touching(box, scene_channels::terrain); })) ==
          slowly.first);
    // The coarse floor stands in another square, and its wall touches the strip that stands here.
    CHECK(slowly.first == std::set<std::string>{"coarse/0/-1", "floor/2/-3"});
    // Around the middle there are the patch with the long wall and the two with its lines.
    const auto middle = found_by(false, {10, -64, 29, 20, 64, 35}).second;
    for (const auto* id : {"floor/-4/2", "floor/-2/-1", "floor/2/-1"})
        CHECK(middle.contains(id));
}

TEST_CASE("ground that names a storey is refused and not given without it" * doctest::test_suite("map_folder_window")) {
    const both_formats map("cave");
    const auto ten = map.ten();
    const std::array floors{ten->surface("outer")};
    REQUIRE(floors.front() != nullptr);
    auto opened = ten->ground()->open(scope_of({0, -8, 8, 0}).surfaces, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
    const auto found = std::get<std::unique_ptr<acquisition_source>>(opened)->find();
    const auto* refused = std::get_if<refusal>(&found.value);
    REQUIRE(refused != nullptr);
    CHECK(of_a_later_step(*refused));
    CHECK(refused->field_path().view() == "Storeys");
}

TEST_CASE("a question about ground that nobody has read names what is missing, and never says that nothing is there" *
          doctest::test_suite("map_folder_window")) {
    const auto models = models_of("river");
    folder_budget budget;
    auto opened = map_folder::open("fixtures/map/format-10/river", budget);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    const auto root = root_of_settings(map.settings(), budget);
    folder_squares squares(map, budget);
    folder_reading reading(squares, budget);
    folder_scene_rows rows(map, *root, *models, reading, budget);
    const auto missing = [](const auto& answer) {
        const auto* found = std::get_if<not_loaded>(&answer);
        REQUIRE(found != nullptr);
        CHECK(found->any());
        return *found;
    };
    const scene_box box{-8, -64, -8, 16, 64, 12};
    const patch_key_view corner{"floor", 0, 0};
    CHECK(missing(rows.surface("nobody")).names == std::vector<std::string>{"nobody"});
    CHECK(missing(rows.record("outside")).names == std::vector<std::string>{"outside"});
    CHECK(missing(rows.patch(corner)).squares == std::vector{square_place{0, -1}});
    CHECK_FALSE(missing(rows.touching(box, scene_channels::terrain)).reach.empty());
    CHECK(reading.read().empty());

    // The page of a region says which squares there are, and not yet what stands in them.
    REQUIRE_FALSE(squares.load(square_place{7, -8}).has_value());
    CHECK(missing(rows.present({{0, -1}, {0, -1}}, patch_parts)).squares == std::vector{square_place{0, -1}});
    CHECK(missing(rows.patch(corner)).squares == std::vector{square_place{0, -1}});
    REQUIRE_FALSE(squares.load(square_place{0, -1}).has_value());
    const auto patch = rows.patch(corner);
    REQUIRE(std::holds_alternative<const folder_patch*>(patch));
    REQUIRE(std::get<const folder_patch*>(patch) != nullptr);
    // What reaches into a square stands on a page of its own.
    const std::array asked{std::get<const folder_patch*>(patch)};
    for (std::size_t round = 0;; ++round) {
        REQUIRE(round < 8);
        const auto near = rows.around(asked);
        const auto* more = std::get_if<not_loaded>(&near);
        if (more == nullptr)
            break;
        CHECK(more->any());
        for (const auto place : more->squares)
            REQUIRE_FALSE(squares.load(place).has_value());
        for (const auto place : more->reach) {
            CHECK_FALSE(reading.reach_read(place));
            REQUIRE_FALSE(squares.load_reach(place).has_value());
        }
    }
    CHECK(reading.reach_read({0, -1}));
}

TEST_CASE("a window of a map folder notes every square that it takes something from" *
          doctest::test_suite("map_folder_window")) {
    const both_formats map("river");
    const auto scope = scope_of({-8, -8, 16, 12});
    const auto parts = patch_parts | square_part::reach;
    const auto window = map.ten();
    REQUIRE(acquire_scene(scene_manifest{}, window, scope, {}).scene);
    // The box ends inside of four squares, and river has no other ones.
    const std::vector<square_read> expected{{{-1, -1}, parts}, {{0, -1}, parts}, {{-1, 0}, parts}, {{0, 0}, parts}};
    CHECK((std::vector(window->read_squares().begin(), window->read_squares().end()) == expected));
    CHECK(names_of(parts) == "ground rooms looks paint reach");

    // The search for patches looks at these four and at no others.
    const auto ground = map.ten();
    const std::array floors{ground->surface("floor")};
    auto opened = ground->ground()->open(scope.surfaces, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
    static_cast<void>(std::get<std::unique_ptr<acquisition_source>>(opened)->find());
    squares_of_window searched;
    for (const auto& row : expected)
        searched[{row.place.x, row.place.z}] = patch_parts;
    CHECK(squares_of(*ground) == searched);

    // A place without a square counts as well, because something can be built there later.
    const auto empty = map.ten();
    static_cast<void>(acquire_scene(scene_manifest{}, empty, scope_of({1000, 1000, 1010, 1010}), {}));
    CHECK(empty->read_squares().empty());
    CHECK(squares_of(*empty).contains({15, 15}));
}

TEST_CASE("a window of a map folder ends with the file that is damaged, and reads nothing after its end" *
          doctest::test_suite("map_folder_window")) {
    const both_formats map("river");
    const map_copy copy("river");
    const auto opened = [&] {
        auto source = folder_scene_source::open(copy.place(), map.assets, enough);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(source));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(source));
    };
    const auto scope = scope_of({-8, -8, 16, 12});
    const auto before = opened();
    const auto ended = opened();
    ended->end_reading();
    const auto refused = acquire_scene(scene_manifest{}, ended, scope, {});
    CHECK_FALSE(refused.scene);
    CHECK(reason_of(refused.detail).operation().view() == "FolderLoad");

    const std::string ground = "pieces/s_0_0.ground.jsonl";
    copy.write({ground, "x"});
    const auto damaged = acquire_scene(scene_manifest{}, before, scope_of({-200, -200, 200, 200}), {});
    CHECK_FALSE(damaged.scene);
    CHECK(static_cast<int>(damaged.status) == static_cast<int>(scoped_scene_status::corrupt));
    CHECK(reason_of(damaged.detail).path().view() == ground);
    // Who asks again hears the same, and not that nothing stands there.
    CHECK_THROWS_AS(static_cast<void>(before->patch("floor/0/-1")), scene_refused);

    // The squares around a window come with its first batch. Nobody asks for one of them in a window without ground, so
    // its damage ends only the window that has a patch there.
    const map_trace::scratch_folder made;
    const both_formats wide(wide_ground(made.path, {{-1, -3}, {3, 0}}, wide_form::strips));
    std::ofstream(made.path / "ten/pieces/s_3_-1.ground.jsonl", std::ios::binary) << "x";
    CHECK(acquire_scene(scene_manifest{}, wide.ten(), scope_of({95, -97, 97, -95}), {}).scene);
    CHECK_FALSE(acquire_scene(scene_manifest{}, wide.ten(), scope_of({135, -33, 140, -31}), {}).scene);
}

TEST_CASE("a limit that lets a window of format 9 pass lets the same window of a map folder pass" *
          doctest::test_suite("map_folder_window")) {
    const both_formats map("river");
    struct limited {
        std::string_view name;
        void (*set)(scene_scope& scope, scene_acquisition_limits& limits, std::int32_t limit);
    };
    const std::array rows{
        limited{"MaxSelectedResources",
                [](auto&, auto& limits, std::int32_t limit) { limits.demand.selected_resources = limit; }},
        limited{"MaxPatchScopes", [](auto&, auto& limits, std::int32_t limit) { limits.patch_scopes = limit; }},
        limited{"MaxCandidatePatches",
                [](auto& scope, auto&, std::int32_t limit) { scope.surfaces.limits.candidate_patches = limit; }},
        // Format 9 looks at more rows for the same answer, so it can stop at another one of the counts of its pages.
        limited{"MaxPageReads",
                [](auto& scope, auto&, std::int32_t limit) { scope.surfaces.limits.page_reads = limit; }},
    };
    for (const auto& row : rows) {
        CAPTURE(row.name);
        bool refused = false, passed = false;
        for (std::int32_t limit = 0; limit < 24; ++limit) {
            CAPTURE(limit);
            auto scope = scope_of({-8, -8, 16, 12});
            scene_acquisition_limits limits;
            row.set(scope, limits, limit);
            const auto nine = acquire_scene(*map.map, map.nine, scope, limits);
            const auto ten = acquire_scene(scene_manifest{}, map.ten(), scope, limits);
            if (nine.scene)
                CHECK(ten.scene);
            if (!ten.scene && ten.detail && nine.detail) {
                CHECK(static_cast<int>(ten.status) == static_cast<int>(nine.status));
                if (row.name != "MaxPageReads")
                    CHECK(ten.detail->budget().view() == nine.detail->budget().view());
            }
            refused = refused || !ten.scene;
            passed = passed || ten.scene;
        }
        CHECK(refused);
        CHECK(passed);
    }
}

TEST_CASE("a window of a map folder that finds no room says so, wherever it happens" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const both_formats map(wide_ground(made.path, {{-1, -1}, {2, 1}}, wide_form::strips));
    const auto scope = scope_of({60, 20, 62, 40});
    const auto whole = map.ten();
    REQUIRE(acquire_scene(scene_manifest{}, whole, scope, {}).scene);
    constexpr std::uint64_t steps = 48;
    std::size_t opened = 0;
    for (std::uint64_t step = 1; step < steps; ++step) {
        CAPTURE(step);
        const auto source = folder_scene_source::open(map.folder, map.assets, whole->held_bytes() * step / steps);
        if (const auto* failure = std::get_if<folder_failure>(&source)) {
            CHECK((failure->fault == folder_fault::over_budget));
            continue;
        }
        ++opened;
        const auto answer =
            acquire_scene(scene_manifest{}, std::get<std::shared_ptr<const folder_scene_source>>(source), scope, {});
        CHECK_FALSE(answer.scene);
        CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::capacity_exceeded));
        CHECK(reason_of(answer.detail).budget().view() == "MaxFolderBytes");
    }
    CHECK(opened > steps / 4);
}
