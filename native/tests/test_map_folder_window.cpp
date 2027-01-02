#include "map_both_formats.hpp"
#include "map_folder_checks.hpp"
#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"
#include "map_moved_ground.hpp"
#include "map_open_folder.hpp"
#include "map_page_trace.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_read_squares.hpp"
#include "map_terrain_mesh_trace.hpp"
#include "map_whole_boxes.hpp"
#include "map_wide_ground.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_reading.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_root.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_rows.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/surface_finding.hpp"
#include "worlddata/map/terrain_window.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

void write_pose(std::ostream& out, const std::optional<space_pose>& pose) {
    if (pose)
        out << " at " << pose->x << ' ' << pose->y << ' ' << pose->z << ' ' << pose->yaw_radians << ' ' << pose->scale;
}

/// The storeys that the records of a window name.
std::set<std::string_view> named_storeys(const scoped_scene& scene) {
    std::set<std::string_view> names;
    for (const auto& patch : scene.patches())
        for (const auto& record : patch.patch->data().records)
            if (const auto* prism = std::get_if<prism_domain>(&record.value))
                names.insert(prism->storey_id.value_or(""));
    return names;
}

/// Everything that a window holds of its ground. A floor without any cell is the one entry that may differ, and the
/// digest over all patches of a floor stands only in format 9. So does a storey that nothing in the window names.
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
    const auto storeys = named_storeys(scene);
    for (const auto& storey : view.building.storeys)
        if (storeys.contains(storey.id))
            out << "storey " << storey.id << " of " << storey.instance.value_or("-") << ' ' << storey.version << '\n';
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

bool same_pose(const effective_transform& first, const effective_transform& second) {
    return first.x == second.x && first.y == second.y && first.z == second.z &&
           first.yaw_radians == second.yaw_radians && first.scale == second.scale;
}

/// The ground of a window that has the metres of one floor.
std::unique_ptr<acquisition_source> session_over(const scene_source& source, std::string_view floor,
                                                 const ground_box& box) {
    const std::array floors{source.surface(floor)};
    REQUIRE(floors.front() != nullptr);
    auto session = source.ground()->open(scope_of(box).surfaces, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(session));
    return std::get<std::unique_ptr<acquisition_source>>(std::move(session));
}

/// The names of the records that touch a patch which the window has read.
std::set<std::string> touching(acquisition_source& session, patch_key_view key) {
    const auto read = session.read(key);
    REQUIRE(std::holds_alternative<patch_answer>(read.value));
    const auto records = session.incidents(key);
    const auto* rows = std::get_if<std::optional<std::span<const surface_incident_record>>>(&records);
    REQUIRE((rows != nullptr && rows->has_value()));
    std::set<std::string> names;
    for (const auto& row : rows->value_or(std::span<const surface_incident_record>()))
        names.insert(row.id);
    return names;
}

struct compared_windows {
    std::size_t equal = 0;
    std::size_t with_ground = 0;
    std::size_t meshes = 0;
    /// Why the last window without a mesh has none.
    std::string why;
    folder_load_counts most{};
};

void compare_window(const both_formats& map, const ground_box& box, compared_windows& counts,
                    std::shared_ptr<const scene_source> nine = {}) {
    CAPTURE(box.min_x);
    CAPTURE(box.min_z);
    const auto scope = scope_of(box);
    const auto ten = map.ten();
    const auto folder = acquire_scene(scene_manifest{}, ten, scope, {});
    const auto pinned = acquire_scene(*map.map, nine ? std::move(nine) : map.nine, scope, {});
    CHECK(static_cast<int>(folder.status) == static_cast<int>(pinned.status));
    CHECK((folder.scene != nullptr) == (pinned.scene != nullptr));
    counts.most.rounds = std::max(counts.most.rounds, ten->loads().rounds);
    counts.most.single = std::max(counts.most.single, ten->loads().single);
    counts.most.names = std::max(counts.most.names, ten->loads().names);
    if (!folder.scene || !pinned.scene)
        return;
    const auto expected = ground_of(*pinned.scene, *map.nine);
    CHECK(ground_of(*folder.scene, *map.nine) == expected);
    for (const auto& storey : folder.scene->surface_view().building.storeys)
        CHECK(named_storeys(*folder.scene).contains(storey.id));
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

/// Damages every file of a folder in turn and checks that a window ends exactly when it names the file. Gives the
/// names.
std::set<std::string> files_of_window(const std::filesystem::path& folder,
                                      const std::shared_ptr<const verified_assets>& models, const ground_box& box) {
    const auto scope = scope_of(box, scene_channels::all);
    struct answer {
        std::vector<std::string> lines;
        read_files files;
    };
    const auto place = folder.u8string();
    const auto window = [&]() -> std::optional<answer> {
        auto opened = folder_scene_source::open(std::string(place.begin(), place.end()), models, plenty);
        if (!std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened))
            return std::nullopt;
        const auto source = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
        const auto made = acquire_scene(scene_manifest{}, source, scope, {});
        if (!made.scene)
            return std::nullopt;
        auto files = source->files();
        return answer{product_of(scene_manifest{}, source, scope, made).lines, std::move(files)};
    };
    const auto write = [&](const std::string& file, const std::string& text) {
        std::ofstream(folder / file, std::ios::binary | std::ios::trunc) << text;
    };
    const auto whole = window();
    REQUIRE(whole.has_value());
    std::set<std::string> named;
    for (const auto& [file, content] : filled(whole).files.files) {
        REQUIRE(content.has_value());
        const auto path = filled(folder_path(file));
        CHECK(named.insert(path).second);
        const auto text = read_bytes(folder / path);
        CHECK(filled(content).bytes == text.size());
        CHECK(filled(content).sha256 == khaoz::worlddata::sha256(std::as_bytes(std::span(text))));
    }
    for (const auto& entry : std::filesystem::recursive_directory_iterator(folder)) {
        const auto file = entry.path().lexically_relative(folder).generic_string();
        if (!entry.is_regular_file() || file == "world.jsonl")
            continue;
        CAPTURE(file);
        const auto text = read_bytes(folder / file);
        write(file, text + " ");
        const auto damaged = window();
        CHECK(damaged.has_value() == !named.contains(file));
        if (damaged)
            CHECK(filled(damaged).lines == filled(whole).lines);
        write(file, text);
    }
    return named;
}

} // namespace

TEST_CASE("a terrain window of a map folder has the ground and the mesh of format 9" *
          doctest::test_suite("map_folder_window")) {
    compared_windows river;
    tally held;
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const both_formats map(name);
        const auto nine = std::make_shared<const scene_with_whole_boxes>(map);
        compared_windows counts;
        window_comparison whole(map, held);
        // The ground first, and then everything that the same window can show.
        const auto compare = [&](const ground_box& box) {
            compare_window(map, box, counts, nine);
            whole.product(box);
        };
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
            compare(box);
        for (const auto* row : map.nine->metadata())
            if (const auto& box = row->bounds; box && row->key.kind == "Patch")
                compare({box->min_x, box->min_z, box->max_x, box->max_z});
        CHECK(counts.equal > 0);
        MESSAGE(name << ": " << counts.equal << " equal, " << counts.with_ground << " with ground, " << counts.meshes
                     << " with a mesh, at most " << counts.most.single << " loads in " << counts.most.rounds
                     << " rounds after the first batch, " << counts.most.names << " of them names");
        // Every row of a square that has been read leads to what it names.
        CHECK(counts.most.names == 0);
        if (name == "river")
            river = counts;
    }
    MESSAGE(held.products << " whole windows with " << held.held_text());
    held.require_every_kind();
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
                            ground_box{-100, -100, 90, 60}, ground_box{-256, -192, -200, -130},
                            ground_box{190, 120, 300, 200}, ground_box{135, 140, 185, 170}})
        compare_window(map, box, counts);
    CHECK(counts.equal == 7);
    CHECK(counts.with_ground == 7);
    CAPTURE(counts.why);
    CHECK(counts.meshes == 7);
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

TEST_CASE("a small window reads few squares beside its own" * doctest::test_suite("map_folder_window")) {
    struct counted_ground {
        wide_form form;
        std::size_t most;
    };
    // Without footprints these are the square itself, the eight around it and those whose walls end there. Footprints
    // that fill their patches bring the patches two squares away as well, as in format 9, and the home of their room.
    // That number may only go down, to about the twelve of the other ground.
    for (const auto& [form, most] : {counted_ground{wide_form::whole_squares, 16}, {wide_form::footprints, 26}}) {
        CAPTURE(most);
        const map_trace::scratch_folder made;
        const wide_ground wide(made.path, {{-6, -6}, {0, 0}}, form);
        auto opened = folder_scene_source::open(wide.ten(), models_of("river"), plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
        const auto ten = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
        REQUIRE(acquire_scene(scene_manifest{}, ten, scope_of({-230, -230, -220, -220}), {}).scene);
        const auto read = ten->read_squares().size();
        MESSAGE("10 by 10 m take something from " << read << " squares, with " << ten->loads().single << " loads in "
                                                  << ten->loads().rounds << " rounds after the first batch");
        CHECK(read <= most);
    }
}

TEST_CASE("a map folder answers about its floors, patches and records as format 9" *
          doctest::test_suite("map_folder_window")) {
    for (const auto& name : public_maps()) {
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
            // The slots of each patch alone, all of them with a border, and some where no patch lies.
            const auto in_slots = [&](const std::vector<surface_slot_rect>& slots) {
                const auto wanted = nine.patches_in(id, slots);
                CHECK(map.ten()->patches_in(id, slots) == wanted);
                return wanted.size();
            };
            const auto keys = nine.patches_of(id);
            surface_slot_rect all{0, 0, 1, 1};
            for (const auto& key : keys) {
                const surface_slot_rect own{key.slot_x, key.slot_z, key.slot_x + 1, key.slot_z + 1};
                CHECK(in_slots({own}) == 1);
                all = {std::min(all.min_x, own.min_x), std::min(all.min_z, own.min_z), std::max(all.max_x, own.max_x),
                       std::max(all.max_z, own.max_z)};
            }
            CHECK(in_slots({{all.min_x - 1, all.min_z - 1, all.max_x + 1, all.max_z + 1}, all}) == keys.size());
            CHECK(in_slots({{all.max_x + 1, all.max_z, all.max_x + 3, all.max_z + 2}}) == 0);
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
                CHECK(*holder == entry->key.view());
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

/// A session over every floor that nobody has moved, and what it finds in a scope.
struct asked_ground {
    std::vector<const map_surface*> floors;
    std::unique_ptr<acquisition_source> session;
    std::size_t patches = 0;
    std::string told;
};

asked_ground ask_ground(const scene_source& source, const scene_generation& nine, const space_scope& scope) {
    asked_ground asked;
    for (const auto& floor : nine.lease().picture().surfaces)
        if (!nine.patches_of(floor.ground.id).empty() && nine.pose({"Surface", floor.ground.id}) == nullptr)
            asked.floors.push_back(source.surface(floor.ground.id));
    auto opened = source.ground()->open(scope, {.floors = asked.floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
    asked.session = std::get<std::unique_ptr<acquisition_source>>(std::move(opened));
    const auto answer = asked.session->find();
    if (const auto* refused = std::get_if<refusal>(&answer.value)) {
        asked.told = told(*refused);
        return asked;
    }
    const auto& found = std::get<acquisition_discovery>(answer.value).found;
    asked.patches = found.patches.size();
    std::ostringstream out;
    out << static_cast<int>(found.status) << '\n';
    for (const auto& patch : found.patches)
        out << scene_patch_id(patch.key.view()) << ' ' << static_cast<int>(patch.status) << '\n';
    if (const auto& full = found.capacity)
        out << told(*full) << ' ' << full->actual_count() << " of " << full->limit() << '\n';
    asked.told = out.str();
    return asked;
}

TEST_CASE("the ground of a map folder is filtered and counted as in format 9" *
          doctest::test_suite("map_folder_window")) {
    struct filter {
        std::string_view name;
        void (*set)(space_scope& scope);
    };
    static constexpr std::array floors_only{surface_role::support_floor}, ceilings_only{surface_role::ceiling},
        paint_only{surface_role::paint_override};
    static constexpr std::array<std::string_view, 1> loft{"loft"}, outside{"outside"}, nobody{"nobody"};
    const filter filters[] = {
        {"nothing", [](space_scope&) {}},
        {"above 1 m", [](space_scope& scope) { scope.min_y = 1.0F; }},
        {"above 4 m", [](space_scope& scope) { scope.min_y = 4.0F; }},
        {"below 0 m", [](space_scope& scope) { scope.max_y = -0.25F; }},
        {"below -2 m", [](space_scope& scope) { scope.max_y = -2.0F; }},
        {"floors", [](space_scope& scope) { scope.roles = floors_only; }},
        {"ceilings", [](space_scope& scope) { scope.roles = ceilings_only; }},
        {"paint", [](space_scope& scope) { scope.roles = paint_only; }},
        {"no patch", [](space_scope& scope) { scope.limits.candidate_patches = 0; }},
        {"one patch", [](space_scope& scope) { scope.limits.candidate_patches = 1; }},
        {"three patches", [](space_scope& scope) { scope.limits.candidate_patches = 3; }},
        {"the loft", [](space_scope& scope) { scope.space_ids = loft; }},
        {"outside", [](space_scope& scope) { scope.space_ids = outside; }},
        {"nobody", [](space_scope& scope) { scope.space_ids = nobody; }},
    };
    std::set<std::string_view> narrower;
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const both_formats map(name);
        std::size_t all = 0;
        for (const auto& row : filters) {
            CAPTURE(row.name);
            auto scope = scope_of({-64, -64, 64, 64}).surfaces;
            row.set(scope);
            const auto nine = ask_ground(*map.nine, *map.nine, scope);
            const auto ten = ask_ground(*map.ten(), *map.nine, scope);
            CHECK(ten.told == nine.told);
            if (row.name == "nothing")
                all = nine.patches;
            else if (nine.patches != 0 && nine.patches < all)
                narrower.insert(row.name);
        }
    }
    // Each kind of filter has left something out and something in.
    CHECK((narrower.contains("above 1 m") || narrower.contains("above 4 m")));
    CHECK((narrower.contains("below 0 m") || narrower.contains("below -2 m")));
    CHECK((narrower.contains("floors") || narrower.contains("ceilings")));
    CHECK(narrower.contains("the loft"));

    // The row of a floor can name its room, and then no record has to.
    const both_formats yard("yard");
    const auto* ledge = yard.nine->surface("ledge");
    REQUIRE((ledge != nullptr && ledge->row->indoor_span.has_value()));
    auto scope = scope_of({-64, -64, 64, 64}).surfaces;
    const auto is_wanted = [&](std::span<const std::string_view> rooms) {
        scope.space_ids = rooms;
        return wanted_patches(scope)(surface_index_entry{}, *ledge);
    };
    static constexpr std::array<std::string_view, 1> parent{"exterior"};
    CHECK(is_wanted(parent));
    CHECK_FALSE(is_wanted(nobody));
}

TEST_CASE("a slot without ground and a floor are described as in format 9" * doctest::test_suite("map_folder_window")) {
    std::size_t spans = 0;
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const both_formats map(name);
        const auto scope = scope_of({-1, -1, 1, 1}).surfaces;
        const auto ten = map.ten();
        const auto nine_ground = ask_ground(*map.nine, *map.nine, scope),
                   ten_ground = ask_ground(*ten, *map.nine, scope);
        for (const auto* floor : nine_ground.floors) {
            const auto id = floor->ground.id;
            CAPTURE(id);
            constexpr auto highest = std::numeric_limits<std::int64_t>::max();
            for (const auto& key : {patch_key_view{id, 77, 5}, {id, highest, 0}, {id, 0, highest}}) {
                CAPTURE(key.slot_x);
                const auto nine = nine_ground.session->read(key).value, folder = ten_ground.session->read(key).value;
                REQUIRE(folder.index() == nine.index());
                if (const auto* status = std::get_if<exact_status>(&nine))
                    CHECK(std::get<exact_status>(folder) == *status);
                if (const auto* patch = std::get_if<patch_answer>(&nine))
                    CHECK(std::get<patch_answer>(folder).status == patch->status);
            }
            const auto described = [&](acquisition_source& session) {
                const auto answer = session.surface(id);
                REQUIRE(std::holds_alternative<std::optional<effective_surface>>(answer));
                const auto& surface = std::get<std::optional<effective_surface>>(answer);
                REQUIRE(surface.has_value());
                std::ostringstream out;
                out << int{surface->ground.role} << ' ' << surface->paint_target.value_or("-");
                if (const auto& indoor = surface->indoor) {
                    ++spans;
                    out << " span " << indoor->id << " in " << indoor->parent_space.id << " at "
                        << scene_patch_id(indoor->parent_space.anchor) << ' ' << indoor->lower_offset_units << ' '
                        << indoor->upper_offset_units << ' ' << indoor->domain_tags.size();
                }
                return out.str();
            };
            CHECK(described(*ten_ground.session) == described(*nine_ground.session));
        }
    }
    CHECK(spans > 0);
}

TEST_CASE("a window ends in the same way, whether its first batch or its ground cannot read a file" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const wide_ground map(made.path, {{-3, -1}, {1, 1}}, wide_form::whole_squares);
    const auto models = models_of("river");
    const std::string ground = "pieces/s_-2_0.ground.jsonl";
    struct broken {
        scoped_scene_status status;
        /// The file at which a window ends.
        std::string_view file;
        void (*break_it)(const map_copy& copy, const std::string& file);
    };
    const broken rows[] = {
        {scoped_scene_status::missing, "pieces/s_-2_0.ground.jsonl",
         [](const map_copy& copy, const std::string& file) { std::filesystem::remove(copy.path(file)); }},
        {scoped_scene_status::corrupt, "pieces/s_-2_0.ground.jsonl",
         [](const map_copy& copy, const std::string& file) { copy.write({file, "x"}); }},
        // Both ways of reaching the replaced page report the changed start page.
        {scoped_scene_status::stale, "world.jsonl",
         [](const map_copy& copy, const std::string& file) { copy.edit(file, {"\"records\":[", "\"records\":[ "}); }},
    };
    for (const auto& row : rows) {
        CAPTURE(static_cast<int>(row.status));
        // The first window lies over the square. The second one is two squares away, and its ground asks for a wall
        // that stands there and ends in the patch between them.
        for (const auto& box : {ground_box{-100, 20, -90, 30}, ground_box{10, 20, 20, 30}}) {
            CAPTURE(box.min_x);
            const map_copy copy(map.ten());
            auto opened = folder_scene_source::open(copy.place(), models, plenty);
            REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
            const auto source = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
            row.break_it(copy, ground);
            const auto answer = acquire_scene(scene_manifest{}, source, scope_of(box), {});
            CHECK_FALSE(answer.scene);
            CHECK(static_cast<int>(answer.status) == static_cast<int>(row.status));
            CHECK(reason_of(answer.detail).path().view() == row.file);
        }
    }
    const auto nobody = folder_scene_source::open(map.ten(), nullptr, plenty);
    CHECK(std::holds_alternative<folder_failure>(nobody));
}

TEST_CASE("a line that runs over a floor of a third square is found before anybody has read that floor" *
          doctest::test_suite("map_folder_window")) {
    // The floor stands at 512 m, and the line is a record of the square beside the window.
    const auto at = [](std::string_view floor, int x) {
        return std::string(R"({"surfaceId":")").append(floor).append(R"(","address":{"x":")") + std::to_string(x) +
               R"(","z":"-32","d":1}})";
    };
    const auto line = std::string(R"({"type":"chain","id":"foreign","kind":1,"sourcePatch":null,"vertices":[)") +
                      R"({"vertex":)" + at("moved", -500) + R"(,"heightUnits":0},{"vertex":)" + at("moved", -498) +
                      R"(,"heightUnits":0}]})";
    const auto seam = std::string(R"({"type":"seam","id":"foreign","first":{"patch":)") +
                      R"({"surfaceId":"floor","slotX":"1","slotZ":"-1"},"from":)" + at("floor", 65) + R"(,"to":)" +
                      at("floor", 67) +
                      R"(},"second":{"patch":{"surfaceId":"floor","slotX":"1","slotZ":"-1"},"from":)" +
                      at("moved", -500) + R"(,"to":)" + at("moved", -498) + R"(},"pairs":[]})";
    for (const auto& record : {line, seam}) {
        CAPTURE(record);
        ground_strip holder{"floor", 1};
        holder.records.push_back(record);
        const moved_ground made({512, 0, 0, 0, 1}, {{"floor", 0}, holder, {"moved", 0}});
        const both_formats map(made);
        const ground_box box{11, 30, 15, 34};
        for (const bool known : {false, true}) {
            CAPTURE(known);
            const auto ten = map.ten();
            if (known)
                REQUIRE(ten->surface("moved") != nullptr);
            CHECK(touching(*session_over(*ten, "floor", box), {"floor", 0, -1}) == std::set<std::string>{"foreign"});
            const auto scene = acquire_scene(scene_manifest{}, map.ten(), scope_of(box), {});
            CHECK(static_cast<int>(scene.status) ==
                  static_cast<int>(acquire_scene(*map.map, map.nine, scope_of(box), {}).status));
            CHECK(scene.scene);
        }
    }
}

TEST_CASE("walls, stairs and doors touch the patch under them, however far away they and their lines are stored" *
          doctest::test_suite("map_folder_window")) {
    // One line of the wall lies west of the patch, the other one on a floor that stands 512 m further east, and the
    // wall, the stairs along it and the door stand in three other squares.
    const auto reference = [](std::string_view id, const std::string& key) {
        return R"({"id":")" + std::string(id) + R"(","anchor":)" + key + "}";
    };
    const auto outside = reference("outside", patch_key("floor", -8, -1));
    const auto door_point = [](int x) {
        return R"({"surfaceId":"moved","address":{"x":")" + std::to_string(x) + R"(","z":"-32","d":1}})";
    };
    ground_strip west{"floor", -2, {{"west-line", -100}}}, wall{"floor", 6}, stairs{"floor", -4}, door{"floor", -6},
        room{"floor", -8}, east{"moved", 0, {{"east-line", 10}}};
    wall.records.push_back(R"({"type":"strip","id":"far-wall","lowerChain":)" +
                           reference("west-line", patch_key("floor", -2, -1)) + R"(,"upperChain":)" +
                           reference("east-line", patch_key("moved", 0, -1)) + R"(,"facing":0,"materialId":1})");
    stairs.records.push_back(R"({"type":"link","id":"far-stairs","upperSpace":)" + outside + R"(,"lowerSpace":)" +
                             outside + R"(,"openings":[],"portals":[],"geometryOwners":[)" +
                             reference("far-wall", patch_key("floor", 6, -1)) + "]}");
    const auto sill = reference("west-line", patch_key("floor", -2, -1));
    door.records.push_back(R"({"type":"portal","id":"far-door","fromSpace":)" + outside + R"(,"toSpace":)" + outside +
                           R"(,"interval":[)" + door_point(-500) + "," + door_point(-499) + R"(],"bandBottom":)" +
                           sill + R"(,"bandTop":null})");
    room.records.push_back(R"({"type":"space","id":"outside","kind":1,"parent":null,"aliasOf":null,"domainTags":[],)"
                           R"("walls":[],"portals":[],"links":[]})");
    const moved_ground made({512, 0, 0, 0, 1}, {{"floor", 0}, west, wall, stairs, door, room, east});
    const both_formats map(made);
    const auto wanted = std::set<std::string>{"far-door", "far-stairs", "far-wall"};
    const ground_box box{11, 30, 15, 34};
    CHECK(touching(*session_over(*map.ten(), "floor", box), {"floor", 0, -1}) == wanted);
    const scene_on_ground nine(map.nine, std::make_shared<const corrected_ground>(*map.nine));
    CHECK(touching(*session_over(nine, "floor", box), {"floor", 0, -1}) == wanted);
}

TEST_CASE("a floor that has moved is touched where it really stands, and not where its lattice says" *
          doctest::test_suite("map_folder_window")) {
    // In each map the one line of the second floor crosses square 3 in the south, and a line of the first floor crosses
    // the second floor there. In the lattice of the second floor both lie in square 1 or in square 0.
    constexpr double quarter = 1.5707963267948966;
    struct moved_floor {
        effective_transform pose;
        std::int32_t slot;
        std::int32_t line;
    };
    const moved_floor floors[] = {{{0, 0, 0, 0, 1}, 3, 212},
                                  {{128, 0, 0, 0, 1}, 1, 84},
                                  // Turned to the left and then moved, so the strip runs from the north to the south.
                                  {{192, 0, 64, quarter, 1}, 0, 32}};
    for (const auto& [pose, slot, line] : floors) {
        CAPTURE(pose.x);
        CAPTURE(pose.yaw_radians);
        const moved_ground made(pose, {{"floor", 0, {{"line-0", 33}}},
                                       {"floor", 1, {{"line-1", 85}}},
                                       {"floor", 3, {{"line-3", 224}}},
                                       {"moved", slot, {{"moved-line", line}}}});
        const both_formats map(made);
        const auto ten = map.ten();
        const auto window_over = [&](std::string_view floor, std::int32_t at) {
            const auto x = at * 64.0;
            return session_over(*ten, floor, {x + 20, 30, x + 40, 34});
        };
        const auto touched = [&](std::string_view floor, std::int32_t at) {
            return touching(*window_over(floor, at), {floor, at, -1});
        };
        CHECK(touched("floor", 3) == std::set<std::string>{"moved-line"});
        CHECK(touched("moved", slot) == std::set<std::string>{"line-3"});
        CHECK(touched("floor", 0).empty());
        CHECK(touched("floor", 1).empty());
        const auto meets = [&](std::string_view floor, std::int32_t at, patch_key_view other) {
            const auto session = window_over(floor, at);
            const auto read = session->read(other);
            REQUIRE(std::holds_alternative<patch_answer>(read.value));
            const auto answer = session->meets(*std::get<patch_answer>(read.value).patch);
            REQUIRE(std::holds_alternative<bool>(answer));
            return std::get<bool>(answer);
        };
        for (const std::int32_t at : {0, 1, 3}) {
            CAPTURE(at);
            CHECK(meets("floor", at, {"moved", slot, -1}) == (at == 3));
            CHECK(meets("moved", slot, {"floor", at, -1}) == (at == 3));
        }
        // One window has the metres of one floor, so it cannot ask two that stand apart.
        const std::array both{ten->surface("floor"), ten->surface("moved")};
        const auto session = ten->ground()->open(scope_of({0, 0, 1, 1}).surfaces, {.floors = both});
        CHECK(std::holds_alternative<refusal>(session) == (pose.x != 0));

        // Format 9 takes its lists from the lattices. With lists that know the transform both formats are equal.
        const auto nine =
            std::make_shared<const scene_on_ground>(map.nine, std::make_shared<const corrected_ground>(*map.nine));
        compared_windows counts;
        for (const auto& box : {ground_box{20, 30, 40, 34}, ground_box{84, 30, 100, 34}, ground_box{200, 30, 210, 34},
                                ground_box{221, 31, 226, 33}, ground_box{190, 10, 260, 60}, ground_box{0, 0, 256, 64}})
            compare_window(map, box, counts, nine);
        CHECK(counts.equal == 6);
        CHECK(counts.with_ground == 6);
    }
    // The home of this floor does not lie under its patch, and no record of the patch leads there.
    const moved_ground made({192, 0, 64, quarter, 1}, {{"floor", 3, {{"line-3", 224}}}, {"moved", 0}});
    const both_formats bare(made);
    const auto ten = bare.ten();
    const auto session = session_over(*ten, "moved", {212, 30, 232, 34});
    CHECK(touching(*session, {"moved", 0, -1}) == std::set<std::string>{"line-3"});
}

TEST_CASE("a wall that ends on the border of a patch or in its corner is found, however far away it begins" *
          doctest::test_suite("map_folder_window")) {
    // Eight walls end at the patch in the middle, and eight more a metre before it. All of them stand in squares that
    // the window does not read for itself.
    constexpr level_cells whole{0, 64};
    std::vector<ground_strip> strips{{"floor", 0, {}, {}, -1, whole}};
    std::set<std::string> walls;
    for (std::int32_t z = -1; z <= 1; ++z)
        for (std::int32_t x = -1; x <= 1; ++x) {
            if (x == 0 && z == 0)
                continue;
            const auto at = [&](std::int32_t metres) {
                const auto side = [&](std::int32_t way) {
                    return way < 0 ? -metres : way == 0 ? 32 : square_metres + metres;
                };
                return std::pair{side(x), -side(z)};
            };
            const auto wall = "wall " + std::to_string(x) + " " + std::to_string(z);
            walls.insert(wall);
            strips.push_back(
                {"floor", 3 * x, {}, {{wall, at(150), at(0)}, {wall + " short", at(150), at(1)}}, -1 - 3 * z, whole});
        }
    const moved_ground made({0, 0, 0, 0, 1}, strips);
    const both_formats map(made);
    const auto ten = map.ten();
    const ground_box window{20, 20, 40, 40};
    const auto nine = session_over(*map.nine, "floor", window), folder = session_over(*ten, "floor", window);
    CHECK(touching(*folder, {"floor", 0, -1}) == walls);
    // The patch ends on its borders, so nobody looks behind them.
    const auto seen = squares_of(*ten);
    for (std::int32_t z = -1; z <= 1; ++z)
        for (std::int32_t x = -1; x <= 1; ++x)
            CHECK(seen.contains({x, z}) == (x == 0 && z == 0));
    for (const auto& strip : strips) {
        const patch_key_view key{strip.floor, strip.slot_x, strip.slot_z};
        CAPTURE(strip.slot_x);
        CAPTURE(strip.slot_z);
        const auto expected = touching(*nine, key);
        CHECK(touching(*folder, key) == expected);
    }
    compared_windows counts;
    compare_window(map, window, counts);
    CHECK(counts.with_ground == 1);
}

TEST_CASE("a record on a moved or a turned floor is found up to the margin of a contact, and no further" *
          doctest::test_suite("map_folder_window")) {
    struct turned_floor {
        double yaw;
        /// Where the line begins on its floor, and where it goes from there. In the world it leads away from the patch.
        std::pair<std::int32_t, std::int32_t> begins;
        std::pair<std::int32_t, std::int32_t> leads;
    };
    constexpr turned_floor floors[] = {
        {0, {-190, -10}, {1, 1}}, {1.5707963267948966, {10, -190}, {-1, 1}}, {0.5, {-190, -10}, {1, 1}}};
    constexpr double hair = 2.0 / pose_quantum;
    for (const auto& [yaw, begins, leads] : floors)
        for (const bool corner : {false, true})
            for (const double beside : {-hair, 0.0, hair, 1.0 / 1024}) {
                CAPTURE(yaw);
                CAPTURE(corner);
                CAPTURE(beside);
                // The floor stands so that the line begins this far behind the border, two squares away from its home.
                const auto [x, z] = begins;
                const effective_transform pose{64 + beside - (std::cos(yaw) * x + std::sin(yaw) * z), 0,
                                               (corner ? 64 + beside : 32) - (std::cos(yaw) * z - std::sin(yaw) * x),
                                               yaw, 1};
                const auto slot = [](std::int32_t at) {
                    return static_cast<std::int32_t>(std::floor(static_cast<double>(at) / square_metres));
                };
                const ground_line line{"line", {x, -z}, {x + leads.first, -(z + leads.second)}};
                const moved_ground made(
                    pose, {{"floor", 0, {}, {}, -1, {0, 64}}, {"moved", slot(x), {}, {line}, slot(-z), {0, 64}}});
                const both_formats map(made);
                const ground_box window{20, 30, 40, 34};
                const auto ten = map.ten();
                const auto found = touching(*session_over(*ten, "floor", window), {"floor", 0, -1});
                CHECK(found.contains("line") == (beside <= hair));
                const auto nine = std::make_shared<const scene_on_ground>(
                    map.nine, std::make_shared<const corrected_ground>(*map.nine));
                CHECK(found == touching(*session_over(*nine, "floor", window), {"floor", 0, -1}));
            }
}

TEST_CASE("a patch whose floor is scaled far up is asked about with a wider box" *
          doctest::test_suite("map_folder_window")) {
    struct scaled_floor {
        std::int32_t scale;
        /// Where a wall ends, in millimetres. The patch begins at 64 m.
        std::int32_t ends;
    };
    // 600 is a safe number. By calculation the centimetre of a row is enough up to a scale of about 1,850, so the
    // second row does not need the wider box. Only the last one does, whose wall has no row on the border.
    constexpr scaled_floor floors[] = {{600, 63'999}, {601, 63'999}, {10'000, 63'986}};
    for (const auto& [scale, ends] : floors) {
        CAPTURE(scale);
        const ground_line wall{"wall", {-127'990, -31'990}, {ends, -31'990}};
        const moved_ground made({64, 0, 0, 0, static_cast<double>(scale)},
                                {{"floor", -2000, {}, {wall}, -500, {0, 64}}, {"moved", 0, {}, {}, -1, {0, 64}}},
                                {1000, scale});
        const both_formats map(made);
        const ground_box window{84, 30, 100, 34};
        const auto ten = map.ten();
        const auto found = touching(*session_over(*ten, "moved", window), {"moved", 0, -1});
        CHECK(found == std::set<std::string>{"wall"});
        const auto nine =
            std::make_shared<const scene_on_ground>(map.nine, std::make_shared<const corrected_ground>(*map.nine));
        CHECK(found == touching(*session_over(*nine, "moved", window), {"moved", 0, -1}));
    }
}

TEST_CASE("a patch beside the window is read for its records, and nobody looks around it until it is asked about" *
          doctest::test_suite("map_folder_window")) {
    const map_trace::scratch_folder made;
    const both_formats map(wide_ground(made.path, {{-4, -3}, {3, 2}}, wide_form::long_wall));
    const auto ten = map.ten();
    // The window lies over the middle patch, which the long wall crosses. One line of that wall stands in the other.
    const ground_box window{10, 20, 29, 35};
    const patch_key_view under{"floor", 0, -1}, beside{"floor", -2, -1};
    const auto nine = session_over(*map.nine, "floor", window), folder = session_over(*ten, "floor", window);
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
        // So far behind the corner only the search under the one patch finds the others, because it goes a cell wider.
        const double past = corner + 4 * widened, before = corner - 4 * widened;
        const ground_box behind{past, past, past + 3, past + 3}, ahead{before - 3, before - 3, before, before};
        for (const auto& box : {behind, ahead}) {
            const auto first = squares_touched(scope_of(box).draw);
            CHECK(first.first == first.last);
            compare_window(map, box, counts);
        }
        CHECK(counts.equal == 6);
        CHECK(counts.with_ground == 6);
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
        folder_scene_loads loads(wide.ten(), models, plenty);
        if (batch)
            loads.prepare_once(place);
        const auto found = loads.settled([&](auto& rows) { return rows.touching(place, scene_channels::terrain); });
        const auto near = loads.settled([&](auto& rows) { return rows.around(found); });
        return std::pair(names(found), names(near));
    };
    const auto slowly = found_by(false, box);
    CHECK(slowly == found_by(true, box));
    // Who has read a square knows the page of its region and not yet what reaches into it.
    folder_scene_loads loads(wide.ten(), models, plenty);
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

TEST_CASE("a window that begins where a room ends still finds the room" * doctest::test_suite("map_folder_window")) {
    // The room fills its square, and the page of no other square names it. The windows lie in the next square alone,
    // once behind the border and once behind the corner.
    const auto home = patch_key("floor", 0, -1);
    const auto reference = [&](const std::string& id) { return R"({"id":")" + id + R"(","anchor":)" + home + "}"; };
    const auto space = [](const std::string& id, const std::string& kind_and_parent) {
        return R"({"type":"space","id":")" + id + R"(","kind":)" + kind_and_parent +
               R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})";
    };
    const std::vector<std::string> room{
        space("outside", R"(1,"parent":null)"), space("room", R"(2,"parent":)" + reference("outside")),
        R"({"type":"prism","id":"room-ring","payloadVersion":1,"space":)" + reference("room") + R"(,"parent":)" +
            reference("outside") +
            R"(,"instanceId":"","storeyId":"one","footprint":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)"
            R"("heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},)"
            R"("rects":[{"minX":"0","minZ":"-64","maxX":"64","maxZ":"0"}],"rings":[]},"lowerY":1,"upperY":3.5})"};
    constexpr level_cells whole{0, 64};
    const moved_ground made(
        {0, 0, 0, 0, 1},
        {{"floor", 0, {}, {}, -1, whole, room}, {"floor", 1, {}, {}, -1, whole}, {"floor", 1, {}, {}, -2, whole}}, {},
        "one");
    const both_formats map(made);
    compared_windows counts;
    for (const bool corner : {false, true})
        for (const double steps : {0.0, 0.5, 2.0, 4.0}) {
            CAPTURE(corner);
            CAPTURE(steps);
            const double side = 64 + steps / pose_quantum;
            const ground_box window{side, corner ? side : 20.0, 74, corner ? 74.0 : 30.0};
            compare_window(map, window, counts);
            const auto scope = scope_of(window);
            // Up to the margin of a window the home of the room is one of its squares. Further away only the search
            // under the next patch finds it, which goes one cell wider.
            CHECK(squares_touched(scope.draw).first.x == (steps > 2 ? 1 : 0));
            const auto ten = map.ten();
            const auto folder = acquire_scene(scene_manifest{}, ten, scope, {});
            REQUIRE(folder.scene);
            const auto view = folder.scene->surface_view();
            CHECK(std::ranges::any_of(view.records, [](const auto& row) { return row.reference.id == "room"; }));
        }
    CHECK(counts.with_ground == 8);
}

TEST_CASE("a window that asks for a room finds a patch that only the record of another one puts into it" *
          doctest::test_suite("map_folder_window")) {
    // The outline of the room ends at the border, and the patch on the other side has no record at all.
    const auto east = patch_key("floor", 1, -1);
    const auto room = R"({"id":"room","anchor":)" + east + "}";
    std::string cells;
    for (std::int32_t z = 28; z < 36; ++z)
        cells.append(cells.empty() ? "" : ",").append(std::to_string(z * square_metres));
    ground_strip with_room{"floor", 1};
    with_room.records = {
        R"({"type":"space","id":"room","kind":1,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})",
        R"({"type":"footprint","id":"room-cells","space":)" + room + ",\"lattice\":" + east + ",\"slotCells\":[" +
            cells +
            R"(],"lower":{"kind":0,"surfaceId":"floor","opening":null},"upper":{"kind":3,"surfaceId":null,"opening":null}})"};
    const moved_ground made({0, 0, 0, 0, 1}, {{"floor", 0}, with_room, {"floor", 2}});
    const both_formats map(made);
    const std::array<std::string_view, 1> asked{"room"}, nobody{"nobody"};
    auto scope = scope_of({10, 30, 150, 34}).surfaces;
    const auto patches = [&](const scene_source& source, std::span<const std::string_view> rooms) {
        scope.space_ids = rooms;
        return ask_ground(source, *map.nine, scope).patches;
    };
    const auto ten = map.ten();
    CHECK(patches(*map.nine, asked) == 2);
    CHECK(patches(*ten, asked) == 2);
    CHECK(patches(*ten, nobody) == 0);
}

TEST_CASE("a question about ground that nobody has read names what is missing, and never says that nothing is there" *
          doctest::test_suite("map_folder_window")) {
    folder_budget budget;
    auto opened = map_folder::open("fixtures/map/format-10/river", budget);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    const auto root = root_of_settings(map.settings(), budget);
    folder_squares squares(map, budget);
    folder_reading reading(squares, budget);
    folder_scene_rows rows(map, *root, reading, budget);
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
    const auto parts = patch_parts | thing_parts | square_part::reach;
    const auto window = map.ten();
    REQUIRE(acquire_scene(scene_manifest{}, window, scope, {}).scene);
    // The box ends inside of four squares, and river has no other ones.
    const std::vector<square_read> expected{{{-1, -1}, parts}, {{0, -1}, parts}, {{-1, 0}, parts}, {{0, 0}, parts}};
    CHECK((std::vector(window->read_squares().begin(), window->read_squares().end()) == expected));
    CHECK(names_of(patch_parts | square_part::reach) == "ground rooms looks paint reach");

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

TEST_CASE("a window of a map folder names every file that it was made from, and no other file changes it" *
          doctest::test_suite("map_folder_window")) {
    struct one_window {
        std::string_view map;
        ground_box box;
    };
    for (const auto& [name, box] : {one_window{"yard", {-8, -8, 16, 12}}, one_window{"yard", {40, -50, 44, -46}},
                                    one_window{"wing", {-8, -8, 48, 48}}, one_window{"river", {-8, -8, 16, 12}}}) {
        CAPTURE(name);
        CAPTURE(box.min_x);
        const map_copy copy(name);
        CHECK(files_of_window(copy.folder.path, models_of(name), box).contains("map.json"));
    }
    // Nothing stands in this window, and the page of its square names two buildings that end before it.
    const map_copy lamp("lamp");
    const auto empty = files_of_window(lamp.folder.path, models_of("lamp"), {164.5, 38.5, 165.5, 39.5});
    CHECK(empty.contains("pages/r_0_0.reach.jsonl"));
    CHECK(std::ranges::none_of(empty, [](const std::string& file) { return file.starts_with("pieces/"); }));

    // The list of roofs here names an object that is gone, and only the page of the names tells that.
    const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto text = with_rows(yard, {"roofs", R"({"scope":"World","kind":"Placement","id":"canopy/roof"})"});
    const map_trace::scratch_folder place;
    const auto models = models_of("yard");
    static_cast<void>(both_formats::converted(text, place.path, models));
    CHECK(files_of_window(place.path, models, {41, -49, 42, -48}).contains("pages/ids_0.jsonl"));
}

TEST_CASE("a window tells that it has looked for a reach page which is not there yet" *
          doctest::test_suite("map_folder_window")) {
    const both_formats map("cave");
    const auto source = map.ten();
    REQUIRE(acquire_scene(scene_manifest{}, source, scope_of({4, 4, 8, 8}, scene_channels::all), {}).scene);
    const auto read = source->files();
    const auto page = std::ranges::find(read.files, folder_file{folder_kind::reach, {0, 0}}, &read_file::file);
    REQUIRE(page != read.files.end());
    CHECK_FALSE(page->content.has_value());
}

TEST_CASE("a window hears of a number that stands twice, also when only a neighbour brings the second one" *
          doctest::test_suite("map_folder_window")) {
    const auto models = models_of("yard");
    const auto status_of = [&](const map_copy& copy) {
        auto opened = folder_scene_source::open(copy.place(), models, plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
        const auto source = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
        const auto answer =
            acquire_scene(scene_manifest{}, source, scope_of({-3, -3, -1.5, -1.5}, scene_channels::all), {});
        CHECK(source->loads().single > 0);
        return static_cast<int>(answer.status);
    };
    const map_copy copy("yard");
    CHECK(status_of(copy) == static_cast<int>(scoped_scene_status::complete_for_scope));
    copy.edit("pieces/s_-1_-1.things.jsonl", {R"("numericId":"117")", R"("numericId":"116")"});
    CHECK(status_of(copy) == static_cast<int>(scoped_scene_status::corrupt));
}

TEST_CASE("the comparison names a difference that follows from nothing that was reached" *
          doctest::test_suite("map_folder_window")) {
    std::size_t tried = 0;
    for (const std::string_view name : {"yard", "rooms"}) {
        CAPTURE(name);
        const both_formats map(name);
        tally counts;
        const window_comparison windows(map, counts);
        for (const auto& box : windows_of(windows.nine())) {
            const auto scope = scope_of(box, scene_channels::all);
            const auto plain = discover_scene(*map.map, map.nine, scope);
            auto expected = discover_scene(*map.map, windows.source(), scope);
            const auto found = windows.difference_of(plain, expected);
            CHECK(found.unexplained.empty());
            if (found.causes.empty())
                continue;
            // A patch under something of the map, but under nothing that this window takes.
            const auto& rows = windows.nine().rows();
            const auto takes = [&](scene_dependency_key key) {
                return std::ranges::binary_search(expected.required, key, scene_key_less{}) ||
                       std::ranges::binary_search(plain.required, key, scene_key_less{});
            };
            const auto far = std::ranges::find_if(rows, [&](const auto& ground) {
                if (ground.first.kind != "Patch" || !ground.second.bounds || takes(ground.first))
                    return false;
                const auto above = [&](const auto& row) {
                    return row.second.owner && row.second.bounds &&
                           meet_from_above(*row.second.bounds, *ground.second.bounds);
                };
                return std::ranges::any_of(rows, above) &&
                       std::ranges::none_of(rows, [&](const auto& row) { return above(row) && takes(row.first); });
            });
            if (far == rows.end())
                continue;
            ++tried;
            expected.required.insert(std::ranges::upper_bound(expected.required, far->first, scene_key_less{}),
                                     far->first);
            const auto wrong = windows.difference_of(plain, expected).unexplained;
            REQUIRE(wrong.size() == 1);
            CHECK(name_of(wrong.front()) == name_of(far->first));
        }
    }
    CHECK(tried > 0);
}

TEST_CASE("a map folder searches around one patch more only when format 9 finds it through a moved floor" *
          doctest::test_suite("map_folder_window")) {
    // Without its transform the line lies on the first floor, and with it 64 m to the east.
    for (const bool is_moved : {true, false}) {
        CAPTURE(is_moved);
        const moved_ground made({is_moved ? 64.0 : 0.0, 0, 0, 0, 1}, {{"floor", 0}, {"moved", 0, {{"line", 33}}}});
        const both_formats map(made);
        tally counts;
        compare_map(map, counts);
        CHECK(counts.products > 0);
        CHECK((counts.by_place > 0) == is_moved);
    }
}

TEST_CASE("asking a map folder again for the same place takes no more memory" *
          doctest::test_suite("map_folder_window")) {
    for (const std::string_view name : {"river", "yard"}) {
        CAPTURE(name);
        const both_formats map(name);
        const auto source = map.ten();
        const auto ask = [&] {
            static_cast<void>(
                discover_scene(scene_manifest{}, source, scope_of({-8, -8, 48, 48}, scene_channels::all)));
            return source->held_bytes();
        };
        const auto first = ask();
        CHECK(ask() == first);
        CHECK(ask() == first);
    }
}

TEST_CASE("the square that answers for some slots of a floor is read once, and its damage ends the source" *
          doctest::test_suite("map_folder_window")) {
    const auto assets = models_of("river");
    const std::string ground = "pieces/s_0_-1.ground.jsonl";
    const std::array<surface_slot_rect, 1> slots{{{0, 0, 1, 1}}};
    const auto opened = [&](const std::string& place) {
        auto source = folder_scene_source::open(place, assets, plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(source));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(source));
    };
    const auto reads_ground = [&](const folder_scene_source& source) {
        const auto files = source.files();
        return std::ranges::count_if(files.files, [](const auto& row) {
            return row.file.kind == folder_kind::ground && row.file.place == square_place{0, -1};
        });
    };
    const auto whole = opened("fixtures/map/format-10/river");
    CHECK(reads_ground(*whole) == 0);
    CHECK(whole->patches_in("floor", slots).size() == 1);
    CHECK(reads_ground(*whole) == 1);
    const auto squares = whole->read_squares().size();
    const auto rounds = whole->loads().rounds;
    CHECK(whole->patches_in("floor", slots).size() == 1);
    CHECK(whole->read_squares().size() == squares);
    CHECK(whole->loads().rounds == rounds);

    for (const bool gone : {false, true}) {
        CAPTURE(gone);
        const map_copy copy("river");
        if (gone)
            REQUIRE(std::filesystem::remove(copy.path(ground)));
        else
            copy.write({ground, "x"});
        const auto source = opened(copy.place());
        CHECK_THROWS_AS(static_cast<void>(source->patches_in("floor", slots)), scene_refused);
        REQUIRE(source->ended() != nullptr);
        CHECK(static_cast<int>(source->ended()->status) ==
              static_cast<int>(gone ? scene_status::missing : scene_status::corrupt));
        CHECK(reason_of(source->ended()->detail).path().view() == ground);
    }
}

TEST_CASE("a window of a map folder ends with the file that is damaged, and reads nothing after its end" *
          doctest::test_suite("map_folder_window")) {
    const both_formats map("river");
    const map_copy copy("river");
    const auto opened = [&] {
        auto source = folder_scene_source::open(copy.place(), map.assets, plenty);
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
    // The squares themselves say it too, to everybody who takes this one.
    folder_budget budget;
    const auto folder = map_folder::open(copy.place(), budget);
    REQUIRE(std::holds_alternative<map_folder>(folder));
    folder_squares squares(std::get<map_folder>(folder), budget);
    folder_reading reading(squares, budget);
    CHECK(squares.load(square_place{0, 0}).has_value());
    for (std::size_t time = 0; time < 2; ++time)
        CHECK_THROWS_AS(static_cast<void>(reading.take({0, 0}, square_part::ground)), folder_refused);
    CHECK(reading.read().size() == 1);

    // The squares around a window come with its first batch. Nobody asks for one of them in a window without ground, so
    // its damage ends only the window that has a patch there.
    const map_trace::scratch_folder made;
    const both_formats wide(wide_ground(made.path, {{-1, -3}, {3, 0}}, wide_form::strips));
    std::ofstream(made.path / "ten/pieces/s_2_-2.ground.jsonl", std::ios::binary) << "x";
    CHECK(acquire_scene(scene_manifest{}, wide.ten(), scope_of({95, -97, 97, -95}), {}).scene);
    CHECK_FALSE(acquire_scene(scene_manifest{}, wide.ten(), scope_of({200, -97, 210, -95}), {}).scene);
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
