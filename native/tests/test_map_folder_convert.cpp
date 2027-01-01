#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_lines.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/root_table.hpp"
#include "worlddata/map/surface_patch.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <ostream>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

void compare_files(const std::filesystem::path& folder, const std::vector<written_file>& files) {
    std::set<std::string> expected;
    for (const auto& entry : std::filesystem::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            expected.insert(entry.path().lexically_relative(folder).generic_string());

    REQUIRE_FALSE(files.empty());
    CHECK(files.back().name == folder_file{folder_kind::world});
    for (const auto& file : files) {
        const auto path = folder_path(file.name).value_or("");
        CAPTURE(path);
        CHECK(expected.erase(path) == 1);
        const auto text = read_bytes(folder / path);
        const auto made = split(file.text, '\n'), right = split(text, '\n');
        CHECK(made.size() == right.size());
        for (std::size_t line = 0; line < std::min(made.size(), right.size()); ++line) {
            CAPTURE(line);
            CHECK(made[line] == right[line]);
        }
        const bool equal_bytes = file.text == text;
        CHECK(equal_bytes);
    }
    CHECK(expected.empty());
}

void compare_untouched_patches(const map_root& old, const std::vector<written_file>& files) {
    const auto& settings = files.front().text;
    const auto settings_line = canonical_line(settings);
    const auto map_id = value_of(settings_line, "id");
    std::map<surface_page_key, std::string_view, surface_detail::key_less> patches;
    for (const auto& file : files)
        if (file.name.kind == folder_kind::ground) {
            const folder_lines lines(file.text, file.name, map_id);
            lines.for_each([&](std::string_view row, std::uint64_t) {
                const auto text = value_of(row, "patch");
                const canonical_object key(value_of(text, "key"));
                patches.emplace(surface_page_key{canonical_decoded(key.at("surfaceId")),
                                                 std::stoll(std::string(canonical_inside(key.at("slotX")))),
                                                 std::stoll(std::string(canonical_inside(key.at("slotZ"))))},
                                text);
            });
        }

    std::set<surface_page_key, surface_detail::key_less> moved;
    const auto mark = [&](patch_key_view key) { moved.insert({std::string(key.surface_id), key.slot_x, key.slot_z}); };
    for (const auto& patch : old.patches())
        for (const auto& record : patch.data().records)
            if (const auto* outline = std::get_if<space_footprint>(&record.value);
                outline != nullptr && outline->lattice != patch.data().key) {
                mark(outline->lattice);
                mark(patch.data().key);
            }

    CHECK(patches.size() == old.patches().size());
    for (const auto& old_patch : old.patches()) {
        const auto key = old_patch.data().key;
        CAPTURE(key.surface_id);
        CAPTURE(key.slot_x);
        CAPTURE(key.slot_z);
        const auto found = patches.find(key);
        REQUIRE(found != patches.end());
        if (moved.contains(found->first))
            continue;
        const auto decoded = decode_surface_patch(found->second, key);
        REQUIRE(std::holds_alternative<surface_patch>(decoded));
        const auto before = surface_patch_digest(old_patch);
        const auto after = surface_patch_digest(std::get<surface_patch>(decoded));
        REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(before));
        REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(after));
        CHECK(std::get<khaoz::worlddata::digest256>(after) == std::get<khaoz::worlddata::digest256>(before));
    }
}

} // namespace

namespace {

check_report compared(const converted_folder& folder) {
    REQUIRE(folder.checked.has_value());
    return folder.checked.value_or(check_report{});
}

converted_folder check_public_map(std::string_view name) {
    CAPTURE(name);
    const auto source = std::filesystem::path("fixtures/map/maps") / name;
    const auto opened = open_map::from_folder((source / "tiled").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    folder_budget budget;
    auto converted = convert_folder(map, models_of(name), budget);
    if (const auto* failed = std::get_if<convert_failure>(&converted)) {
        CAPTURE(static_cast<int>(failed->fault));
        CAPTURE(failed->kind.view());
        CAPTURE(failed->name());
        const auto detail = failed->writer ? describe(*failed->writer) : "conversion refused";
        FAIL(detail);
    }
    auto result = std::get<converted_folder>(std::move(converted));
    compare_files(std::filesystem::path("fixtures/map/format-10") / name, result.files);
    const auto whole = open_map::from_file((source / "whole.json").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(whole));
    const auto snapshot = std::get<std::unique_ptr<open_map>>(whole)->lease();
    const auto& root = *snapshot.picture().root;
    compare_untouched_patches(root, result.files);
    CHECK(result.unnamed_files == std::vector<std::string>{});
    // A floor held a digest over the whole map in format 9, and a moved outline has a new anchor.
    const auto checked = compared(result);
    CHECK(checked.of(check_kind::surface).approved == root.surfaces().size());
    CHECK(checked.of(check_kind::record).approved == result.moved_footprints.size());
    CHECK(checked.sum().approved == root.surfaces().size() + result.moved_footprints.size());
    CHECK(checked.sum().different == 0);
    // The one transform of ledge was written by hand with a digest of nothing.
    CHECK(checked.transform_pins.wrong == (name == "ledge" ? 1 : 0));
    CHECK(checked.attachment_pins.wrong == 0);
    CHECK(checked.of(check_kind::patch).equal == root.patches().size());
    return result;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert");

TEST_CASE("yard gives every format 10 file and reports its relocated outline") {
    const auto result = check_public_map("yard");
    REQUIRE(result.moved_footprints.size() == 1);
    const auto& moved = result.moved_footprints.front();
    CHECK(moved.id == "beside-outline");
    const surface_page_key previous{"ledge", 0, 0};
    const surface_page_key current{"ledge", -1, 0};
    CHECK(moved.from == previous);
    CHECK(moved.to == current);
    for (const auto kind :
         {check_kind::object, check_kind::seat, check_kind::floor, check_kind::roof_plan, check_kind::paint}) {
        CAPTURE(static_cast<int>(kind));
        CHECK(compared(result).of(kind).equal > 0);
    }
}

TEST_CASE("the other format 9 public maps give every format 10 file") {
    for (const auto& name : public_maps()) {
        if (name == "yard")
            continue;
        const auto result = check_public_map(name);
        CHECK(result.moved_footprints.size() == (name == "ledge" ? 1 : 0));
    }
}

TEST_CASE("a conversion that only writes gives the same files and says that nothing was compared") {
    const auto opened = open_map::from_folder("fixtures/map/maps/rooms/tiled");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto models = models_of("rooms");
    folder_budget budget, other;
    const auto both = convert_folder(map, models, budget);
    const auto written = convert_folder(map, models, other, convert_work::write_only);
    REQUIRE(std::holds_alternative<converted_folder>(both));
    REQUIRE(std::holds_alternative<converted_folder>(written));
    const auto& checked = std::get<converted_folder>(both);
    const auto& unchecked = std::get<converted_folder>(written);
    CHECK(checked.checked.has_value());
    CHECK(checked.write_time.count() > 0);
    CHECK(checked.check_time.count() > 0);
    CHECK_FALSE(unchecked.checked.has_value());
    CHECK(unchecked.write_time.count() > 0);
    CHECK(unchecked.check_time.count() == 0);
    REQUIRE(checked.files.size() == unchecked.files.size());
    for (std::size_t at = 0; at < checked.files.size(); ++at)
        CHECK(checked.files[at].text == unchecked.files[at].text);
}

TEST_CASE("two lights and two supports of one object stay apart by their resource") {
    // The deck holds the lamp and the ceiling of its building too, as if its model had two resources of each kind.
    constexpr std::string_view attachments = R"("attachments":[)";
    const auto added = [](std::string_view kind, std::string_view resource, std::string_view key,
                          std::string_view child, std::string_view pin) {
        return std::string(R"({"placementId":"b/deck","resourceId":")")
            .append(resource)
            .append(R"(","resourceSha256":"5a1a6656b2213767db0354dd99fd83d19ef133218582771cb0af9e78c0c84eae","kind":")")
            .append(kind)
            .append(R"(","children":[{"localChild":{"kind":")")
            .append(child)
            .append(R"(","key":")")
            .append(key)
            .append(R"("},"worldId":"b/)")
            .append(key)
            .append(R"(","anchor":null,"ownerLocalPose":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")")
            .append(pin)
            .append(R"("}]},)");
    };
    const auto lamp =
        added("Light", "a-lamp", "lamp", "Light", "bd7c2358ca02540d022b7f66a525f52f5dae09135b30e9d509276d99c25ae4bf");
    const auto ceiling = added("Support", "a-ceiling", "ceiling", "Surface",
                               "016d5db9d457f64bd4bce27c36bcea2e112e564d1f4fcde4788967d305614024");
    const auto text = changed(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")),
                              {attachments, std::string(attachments) + ceiling + lamp});
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    const auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    const auto& folder = std::get<converted_folder>(answer);
    CHECK(compared(folder).of(check_kind::attachment).equal == 4);
    const auto home = std::ranges::find_if(
        folder.files, [](const written_file& file) { return file.name == folder_file{folder_kind::things, {0, -1}}; });
    REQUIRE(home != folder.files.end());
    std::size_t last = 0;
    for (const std::string_view resource : {"a-lamp", "glow-light", "a-ceiling", "deck-support"}) {
        CAPTURE(resource);
        const auto at = home->text.find(std::string(R"("placementId":"b/deck","resourceId":")").append(resource));
        REQUIRE(at != std::string::npos);
        CHECK(at > last);
        last = at;
    }
}

TEST_CASE("the converter accounts for every member of a format 9 document") {
    constexpr std::array<std::string_view, 21> converted{"formatVersion",
                                                         "tileSize",
                                                         "id",
                                                         "displayName",
                                                         "bounds",
                                                         "placements",
                                                         "spawns",
                                                         "playerSpawns",
                                                         "regions",
                                                         "prefabs",
                                                         "buildingIntent",
                                                         "nativeResourceTransforms",
                                                         "supportRecipe",
                                                         "surfaces",
                                                         "surfacePatches",
                                                         "water",
                                                         "playableBounds",
                                                         "nativeAssets",
                                                         "numericIdHighWaterMark",
                                                         "resolverIdentity",
                                                         "foliage"};
    constexpr std::array<std::string_view, 6> refused_when_present{
        "terrain", "scatterLayers", "companionLayers", "exclusions", "scatterOverrides", "terrainOverrides"};
    constexpr std::array<std::string_view, 1> omitted{"$schema"};
    const auto members = members_of(type_named("MapDocument"));
    for (const auto& member : members) {
        CAPTURE(member.name);
        CHECK(std::ranges::count(converted, member.name) + std::ranges::count(refused_when_present, member.name) +
                  std::ranges::count(omitted, member.name) ==
              1);
    }
    CHECK(members.size() == converted.size() + refused_when_present.size() + omitted.size());
}

TEST_CASE("a patchless indoor floor follows its moved parent patch in either surface order") {
    auto source = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto add_rows = [](const std::string& text, const canonical_member& rows) {
        const canonical_object document(text);
        const auto list = document.at(rows.name);
        std::string updated(list.substr(0, list.size() - 1));
        if (list != "[]")
            updated.append(",");
        updated.append(rows.value).append("]");
        return changed(text, {list, updated});
    };
    constexpr std::string_view frame =
        R"({"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},)"
        R"("rowDirection":"NegativeZ","datum":"WorldY0"})";
    const auto parent = std::string(R"({"id":"perch-parent","frame":)")
                            .append(frame)
                            .append(R"(,"role":"SupportFloor","presencePolicy":"Native","semanticSha256":""})");
    const auto child =
        std::string(R"({"id":"perch-child","frame":)")
            .append(frame)
            .append(
                R"(,"role":"SupportFloor","presencePolicy":"Native","indoorSpan":{"id":"span","parentSpace":{"id":"perch-room",)"
                R"("anchor":{"surfaceId":"perch-parent","slotX":"0","slotZ":"0"}},"lowerOffsetUnits":0,)"
                R"("upperOffsetUnits":300,"domainTags":[]},"semanticSha256":""})");
    source = add_rows(
        source,
        {"surfacePatches",
         R"({"key":{"surfaceId":"perch-parent","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
         R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
         R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[{"type":"space","id":"perch-room","kind":1,)"
         R"("parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]}]})"});
    source = add_rows(
        source,
        {"nativeResourceTransforms",
         R"({"kind":"Surface","ownerId":"perch-parent","transform":{"x":64,"y":0,"z":0,"yawRadians":0,"scale":1},)"
         R"("sourceDigest":"016d5db9d457f64bd4bce27c36bcea2e112e564d1f4fcde4788967d305614024"})"});

    const auto models = models_of("yard");
    const auto convert = [&](std::string_view text) {
        const auto input = open_map::from_memory(text);
        if (const auto* error = std::get_if<refusal>(&input)) {
            CAPTURE(static_cast<int>(error->reason));
            CAPTURE(error->field_path().view());
            CAPTURE(error->subject_kind().view());
            FAIL("could not open the old floor test map");
        }
        folder_budget budget;
        return convert_folder(*std::get<std::unique_ptr<open_map>>(input), models, budget);
    };
    for (const auto& ordering :
         {std::string(parent).append(",").append(child), std::string(child).append(",").append(parent)}) {
        const auto result = convert(with_floor_digests(add_rows(source, {"surfaces", ordering})));
        if (const auto* failed = std::get_if<convert_failure>(&result)) {
            CAPTURE(static_cast<int>(failed->fault));
            CAPTURE(failed->kind.view());
            CAPTURE(failed->name());
            const auto detail = failed->writer ? describe(*failed->writer) : "conversion refused";
            FAIL(detail);
        }
        const auto& converted = std::get<converted_folder>(result);
        const auto found = std::ranges::find_if(converted.files, [](const written_file& file) {
            return file.name.kind == folder_kind::things &&
                   file.text.find(R"({"surface":{"id":"perch-child")") != std::string::npos;
        });
        REQUIRE(found != converted.files.end());
        const square_place expected{1, 0};
        CHECK(found->name.place == expected);
    }

    const auto corrupt_child = changed(child, {R"("slotX":"0")", R"("slotX":"1")"});
    const auto refusal = convert(add_rows(source, {"surfaces", std::string(parent).append(",").append(corrupt_child)}));
    const auto* error = std::get_if<convert_failure>(&refusal);
    REQUIRE(error != nullptr);
    CHECK(error->fault == convert_fault::missing_target);
    CHECK(error->name() == "perch-child");
    const auto missing = error->target.value_or(check_target{});
    CHECK(missing.kind.view() == "record");
    CHECK(missing.name.view() == "perch-room");
    // What else would stop the map comes with the first answer.
    REQUIRE(error->floors != nullptr);
    CHECK(error->floors->size() == 2);
}

TEST_CASE("a floor that states another digest than its patches have is refused, in one file and in tiles") {
    const auto source = std::filesystem::path("fixtures/map/maps/yard");
    const std::string other(64, '0');
    std::vector<changed_floor> changes;
    const auto right = open_map::from_file((source / "whole.json").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(right));
    const auto lease = std::get<std::unique_ptr<open_map>>(right)->lease();
    for (const auto& floor : lease.picture().root->surfaces())
        if (floor.id == "cave-floor" || floor.id == "ledge")
            changes.push_back({floor.id.value_or(""), other, floor.semantic_sha256.value_or("")});
    REQUIRE(changes.size() == 2);

    const map_trace::scratch_folder folder;
    std::filesystem::copy(source, folder.path, std::filesystem::copy_options::recursive);
    for (const std::string_view name : {"whole.json", "tiled/map.json"}) {
        auto text = read_bytes(folder.path / name);
        for (const auto& change : changes)
            text = changed(std::move(text), {change.actual, other});
        std::ofstream(folder.path / name, std::ios::binary) << text;
    }
    const auto models = models_of("yard");
    for (const auto& opened : {open_map::from_file((folder.path / "whole.json").string()),
                               open_map::from_folder((folder.path / "tiled").string())}) {
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        folder_budget budget;
        const auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models, budget);
        const auto* refused = std::get_if<convert_failure>(&answer);
        REQUIRE(refused != nullptr);
        CHECK(refused->fault == convert_fault::changed_floor);
        CHECK(refused->kind.view() == "surface");
        CHECK(refused->name() == changes.front().id);
        REQUIRE(refused->floors != nullptr);
        CHECK(std::ranges::equal(*refused->floors, changes, [](const changed_floor& a, const changed_floor& b) {
            return a.id == b.id && a.stated == b.stated && a.actual == b.actual;
        }));
    }
}

TEST_SUITE_END();
