#include "map_loose_pieces.hpp"
#include "map_test_folder.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/map_tile_content.hpp"
#include "worlddata/map/map_tile_hash.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;
using reason = refusal_reason;

convert_answer convert(const open_map_result& opened) {
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    return convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
}

const converted_folder& given(const convert_answer& answer) {
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    return std::get<converted_folder>(answer);
}

check_report compared(const converted_folder& folder) {
    REQUIRE(folder.checked.has_value());
    return folder.checked.value_or(check_report{});
}

/// Yard as a tiled map in a folder of its own.
class tiled_yard {
  public:
    tiled_yard() {
        std::filesystem::copy("fixtures/map/maps/yard/tiled", folder_, std::filesystem::copy_options::recursive);
    }

    void edit_root(const text_change& change) const {
        save(folder_ / "map.json", changed(canonical_line(read_bytes(folder_ / "map.json")), change));
    }

    /// Changes a tile, and names it by its new hash as a save does.
    void edit_tile(map_tile_coord at, const text_change& change) const {
        const auto shard = folder_ / "tiles" / (at.x < 0 ? "s_-1_-1" : "s_0_-1");
        const auto prefix = "t_" + std::to_string(at.x) + "_" + std::to_string(at.z) + ".";
        for (const auto& entry : std::filesystem::directory_iterator(shard)) {
            const auto name = entry.path().filename().string();
            if (!name.starts_with(prefix))
                continue;
            const auto text = changed(canonical_line(read_bytes(entry.path())), change);
            const auto tile = parse_map_tile(text, at, "tile", name);
            REQUIRE(std::holds_alternative<map_tile_content>(tile));
            const auto hash = hash_map_tile(std::get<map_tile_content>(tile).lists);
            REQUIRE(std::holds_alternative<std::string>(hash));
            std::filesystem::remove(entry.path());
            save(shard / (prefix + std::get<std::string>(hash) + ".json"), text);
            return edit_root({name.substr(prefix.size(), 64), std::get<std::string>(hash)});
        }
        FAIL("no such tile");
    }

    void add_file(std::string_view name) const {
        std::filesystem::create_directories((folder_ / name).parent_path());
        save(folder_ / name, "{}");
    }

    [[nodiscard]] convert_answer converted() const { return convert(open_map::from_folder(folder_.string())); }

  private:
    static void save(const std::filesystem::path& path, std::string_view text) {
        std::ofstream file(path, std::ios::binary);
        file << text;
        REQUIRE(file.good());
    }

    map_trace::scratch_folder scratch_;
    std::filesystem::path folder_ = scratch_.path / "tiled";
};

struct bad_tile {
    map_tile_coord tile;
    text_change change;
    reason why;
};

} // namespace

TEST_SUITE_BEGIN("map_folder_convert_files");

TEST_CASE("a tile that format 9 does not read is refused with the reason of format 9") {
    std::string sculpt = R"("sculpt":[{"tileX":8,"tileZ":0,"deltas":[0)";
    for (int cell = 1; cell < 1024; ++cell)
        sculpt.append(",0");
    sculpt.append("]}]");
    const map_tile_coord post{-1, -1}, house{0, -1};
    for (const auto& row : {
             bad_tile{post, {R"("id":"post")", R"("id":"")"}, reason::schema_value_required},
             bad_tile{post, {R"("kind":"item")", R"("kind":"")"}, reason::schema_value_required},
             bad_tile{post, {R"("scale":1)", R"("scale":0)"}, reason::value_outside_range},
             bad_tile{post, {R"("x":-2)", R"("x":2)"}, reason::document_tile_ownership_mismatch},
             bad_tile{post, {R"("sculpt":[])", sculpt}, reason::document_tile_ownership_mismatch},
             bad_tile{house, {R"("id":"crate")", R"("id":"b/roof")"}, reason::identity_duplicate},
             bad_tile{house, {R"("archetypeId":"rat")", R"("archetypeId":"")"}, reason::schema_value_required},
             bad_tile{house, {R"("x":5.5)", R"("x":-5.5)"}, reason::document_tile_ownership_mismatch},
             bad_tile{house, {R"("id":"gate")", R"("id":"")"}, reason::schema_value_required},
             bad_tile{house, {R"("x":1.5)", R"("x":-1.5)"}, reason::document_tile_ownership_mismatch},
         }) {
        CAPTURE(row.change.to.substr(0, 40));
        const tiled_yard yard;
        yard.edit_tile(row.tile, row.change);
        const auto answer = yard.converted();
        const auto* failure = std::get_if<convert_failure>(&answer);
        REQUIRE(failure != nullptr);
        CHECK(failure->fault == convert_fault::unreadable_source);
        CHECK(failure->kind.view() == "tile");
        CHECK(failure->name() == std::to_string(row.tile.x) + "," + std::to_string(row.tile.z));
        REQUIRE(failure->cause != nullptr);
        CHECK(failure->cause->reason == row.why);
    }
}

TEST_CASE("files of a tiled map that it does not name are told by their paths") {
    const tiled_yard yard;
    CHECK(given(yard.converted()).unnamed_files == std::vector<std::string>{});

    // What stands on a tile that fell out of the list is not in the new map, and only its file is left to say so.
    const std::string post = "0f7ab2aad2733aada9a4fb62e695439699baac558661d68bdf4e3ca2e4e53554";
    yard.edit_root({R"({"x":-1,"z":-1,"hash":")" + post + "\"},", ""});
    yard.add_file("tiles/surfaces/p/ab/left.json.tmp");
    yard.add_file("tiles/foliage/r_9_9/left.pack");
    const std::vector<std::string> left{"tiles/foliage/r_9_9/left.pack", "tiles/s_-1_-1/t_-1_-1." + post + ".json",
                                        "tiles/surfaces/p/ab/left.json.tmp"};
    CHECK(given(yard.converted()).unnamed_files == left);

    CHECK_FALSE(given(convert(open_map::from_file("fixtures/map/maps/yard/whole.json"))).unnamed_files.has_value());
}

TEST_CASE("digests that format 9 never compares are counted and stop nothing") {
    struct counted {
        std::optional<text_change> change;
        pin_count transforms;
        pin_count attachments;
    };
    const std::string wrong(64, '0');
    constexpr std::string_view transforms = R"("nativeResourceTransforms":[)", attachments = R"("attachments":[)";
    const auto transform = [&](std::string_view kind, std::string_view owner, std::string_view pin) {
        return std::string(transforms) + R"({"kind":")" + std::string(kind) + R"(","ownerId":")" + std::string(owner) +
               R"(","transform":{"x":1,"y":0,"z":-2,"yawRadians":0,"scale":1},"sourceDigest":")" + std::string(pin) +
               "\"},";
    };
    const auto without_owner = transform("Marker", "nobody", wrong);
    // The only kind that no public map has. The digest is the one that an edit in C# gives this row.
    const auto group =
        transform("RoofGroup", "shared-huts", "200cd6ee0847bba6d24aa368fbe797712e381f52df903e27161f164f8934eafb");
    const auto attached = [&](std::string_view resource, std::string_view retired) {
        return std::string(attachments) + R"({"placementId":"crate","resourceId":")" + std::string(resource) +
               R"(","resourceSha256":")" + wrong + R"(","kind":"Light","children":[])" + std::string(retired) + "},";
    };
    const auto lost = attached("nobody", ""), other = attached("glow-light", ""),
               retired = attached("glow-light", R"(,"retired":true)");
    const auto text = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    for (const auto& row : {
             counted{std::nullopt, {28, 0, 0}, {2, 0, 0}},
             counted{text_change{transforms, group}, {29, 0, 0}, {2, 0, 0}},
             counted{text_change{transforms, without_owner}, {28, 0, 1}, {2, 0, 0}},
             counted{text_change{attachments, other}, {28, 0, 0}, {2, 1, 0}},
             counted{text_change{attachments, lost}, {28, 0, 0}, {2, 0, 1}},
             counted{text_change{attachments, retired}, {28, 0, 0}, {2, 0, 0}},
         }) {
        CAPTURE(row.change.value_or(text_change{}).to);
        const auto answer = convert(open_map::from_memory(row.change ? changed(text, *row.change) : text));
        const auto report = compared(given(answer));
        CHECK(report.transform_pins == row.transforms);
        CHECK(report.attachment_pins == row.attachments);
    }
}

TEST_CASE("every transform of a map is held against the thing under its name") {
    const auto text = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    constexpr std::string_view list = R"("nativeResourceTransforms":[)", pin = R"("sourceDigest":")";
    std::size_t at = text.find(list);
    REQUIRE(at != std::string::npos);
    std::string all = text;
    pin_count expected;
    for (int row = 0; row < 28; ++row) {
        at = text.find(pin, at) + pin.size();
        // Format 9 itself compares a digest that an attachment holds too.
        const auto digest = std::string_view(text).substr(at, 64);
        if (text.find(digest) != text.rfind(digest)) {
            ++expected.right;
            continue;
        }
        all[at] = text[at] == '0' ? '1' : '0';
        ++expected.wrong;
    }
    REQUIRE(expected.right == 2);
    const auto answer = convert(open_map::from_memory(all));
    CHECK(compared(given(answer)).transform_pins == expected);
}

TEST_SUITE_END();
