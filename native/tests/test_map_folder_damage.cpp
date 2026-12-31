#include "map_folder_checks.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <filesystem>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

namespace fs = std::filesystem;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

} // namespace

TEST_SUITE_BEGIN("map_folder_damage");

TEST_CASE("a damaged file is named with what the page expects and what is there") {
    constexpr std::array<std::string_view, 10> files{"map.json",
                                                     "pages/models.jsonl",
                                                     "pages/r_0_-1.region.jsonl",
                                                     "pages/r_0_-1.reach.jsonl",
                                                     "pages/r_0_-1.places.jsonl",
                                                     "pages/numbers_0.jsonl",
                                                     "pages/ids_0.jsonl",
                                                     "pieces/s_0_-1.things.jsonl",
                                                     "pieces/s_0_-1.ground.jsonl",
                                                     "pieces/r_-1_-1.p1.plants.jsonl"};
    const map_copy copy("yard");
    for (const auto file : files) {
        CAPTURE(file);
        const auto good = copy.read(file);
        const auto check = [&](folder_fault fault, std::optional<std::string> found) {
            const auto failure = first_failure(copy, file);
            CHECK(failure.fault == fault);
            CHECK(folder_path(failure.file) == file);
            REQUIRE(failure.expected.has_value());
            CHECK(failure.expected->bytes == good.size());
            CHECK(failure.expected->sha256 == sha256(std::as_bytes(std::span(good))));
            CHECK(failure.found_bytes == (found ? std::optional<std::uint64_t>(found->size()) : std::nullopt));
            if (fault == folder_fault::wrong_hash) {
                REQUIRE(found.has_value());
                CHECK(failure.found_sha256 == sha256(std::as_bytes(std::span(*found))));
            }
            const auto text = describe(failure);
            CHECK(text.starts_with(std::string(file) + ": " + std::string(fault_name(fault))));
            CHECK(text.find(hex_text(failure.expected->sha256)) != std::string::npos);
            CHECK(text.find("`rebuild`") != std::string::npos);
        };
        const auto damage = [&](folder_fault fault, std::string text) {
            copy.write({file, text});
            check(fault, std::move(text));
        };
        damage(folder_fault::wrong_length, good.substr(0, good.size() - 1));
        damage(folder_fault::wrong_length, good.substr(0, good.size() / 2));
        damage(folder_fault::wrong_length, "");
        damage(folder_fault::wrong_length, good + "\n");
        auto turned = good;
        turned[good.size() / 2] = static_cast<char>(static_cast<unsigned char>(turned[good.size() / 2]) ^ 1U);
        damage(folder_fault::wrong_hash, turned);
        fs::remove(copy.path(file));
        check(folder_fault::missing, std::nullopt);
        copy.write({file, good});
    }
    CHECK(opened(copy).map().staged_files() == 0);
}

TEST_CASE("a piece of another map, an older piece and a wrong size are never taken") {
    const map_copy copy("yard");
    constexpr std::string_view piece = "pieces/s_0_-1.things.jsonl";
    const auto good = copy.read(piece);
    copy.write({piece, map_copy("stacked").read("pieces/s_0_-1.things.jsonl")});
    CHECK(first_failure(copy, piece).fault == folder_fault::wrong_length);
    // The page is saved for the new piece, and Git or a person has put the old one back.
    copy.write({piece, good});
    copy.save(piece, changed(good, {"\"tower\"", "\"spire\""}));
    copy.write({piece, good});
    CHECK(first_failure(copy, piece).fault == folder_fault::wrong_hash);
    // The other way round the page is the old one, which the same answer names at the piece.
    const map_copy other("yard");
    other.write({piece, changed(good, {"\"tower\"", "\"spire\""})});
    CHECK(first_failure(other, piece).fault == folder_fault::wrong_hash);
    // The hash is right and the length is not.
    for (const auto file : {piece, std::string_view("pages/models.jsonl"), std::string_view("map.json")}) {
        const map_copy sized("yard");
        const auto text = sized.read(file);
        const auto named = reference(text);
        const auto longer = changed(named, {"," + std::to_string(text.size()), "," + std::to_string(text.size() + 1)});
        sized.edit(file == piece ? "pages/r_0_-1.region.jsonl" : "world.jsonl", {named, longer});
        const auto failure = first_failure(sized, file);
        CHECK(failure.fault == folder_fault::wrong_length);
        CHECK(failure.found_bytes == text.size());
    }
}

TEST_CASE("a file that a save has not renamed yet is found and counted") {
    const map_copy copy("yard");
    constexpr std::string_view piece = "pieces/s_0_-1.things.jsonl";
    const auto stage = [&](std::string_view file) {
        const auto text = copy.read(file);
        const auto name = std::string(file) + "." + hex_text(sha256(std::as_bytes(std::span(text)))) + ".new";
        fs::rename(copy.path(file), copy.path(name));
        return name;
    };
    static_cast<void>(stage("map.json"));
    const auto name = stage(piece);
    // The old piece still stands under its own name.
    copy.write({piece, "{\"formatVersion\":10}\n"});
    const opened folder(copy);
    const auto& map = folder.map();
    CHECK(map.staged_files() == 1);
    folder_budget budget;
    const auto page = map.region({0, -1}, budget);
    const auto* square = given(page).square({0, -1});
    REQUIRE(square != nullptr);
    REQUIRE(square->things.has_value());
    const folder_file file{folder_kind::things, {0, -1}};
    const auto read = map.read(file, square->things.value_or(file_ref{}), budget);
    REQUIRE(std::holds_alternative<folder_bytes>(read));
    CHECK(std::get<folder_bytes>(read).staged);
    CHECK(map.staged_files() == 2);
    // A staged file is checked like any other.
    copy.write({name, changed(copy.read(name), {"\"tower\"", "\"spire\""})});
    CHECK(refused(map.read(file, square->things.value_or(file_ref{}), budget)).fault != folder_fault::missing);

    // A save can rename the file between the first two looks, so the last one is again at the file under its own name.
    const map_copy both("yard");
    const auto old = both.read(piece), wanted = changed(old, {"\"tower\"", "\"spire\""});
    both.save(piece, wanted);
    both.write({piece, old});
    both.write({std::string(piece) + "." + hex_text(sha256(std::as_bytes(std::span(wanted)))) + ".new", "{}"});
    const auto failure = first_failure(both, piece);
    CHECK(failure.fault == folder_fault::wrong_hash);
    CHECK(failure.found_sha256 == sha256(std::as_bytes(std::span(old))));
}

TEST_CASE("a save since the opening is told apart from damage") {
    const map_copy copy("yard");
    const opened folder(copy);
    copy.edit("pieces/s_0_-1.things.jsonl", {"\"tower\"", "\"spire\""});
    folder_budget budget;
    CHECK(refused(folder.map().region({0, -1}, budget)).fault == folder_fault::newer_revision);
    // A region that the save did not touch is still the same.
    CHECK(given(folder.map().region({0, 0}, budget)).squares.size() == 1);
    CHECK(given(opened(copy).map().region({0, -1}, budget)).squares.size() == 2);

    const map_copy gone("yard");
    const opened old(gone);
    fs::remove(gone.path("world.jsonl"));
    fs::remove(gone.path("pages/models.jsonl"));
    CHECK(refused(old.map().models(budget)).fault == folder_fault::newer_revision);
}

TEST_CASE("a folder without its start page needs a rebuild, and one without a map holds none") {
    const map_copy copy("yard");
    fs::remove(copy.path("world.jsonl"));
    CHECK(refused(opened(copy).answer).fault == folder_fault::rebuild_needed);
    copy.write({"world.jsonl", ""});
    CHECK(refused(opened(copy).answer).fault == folder_fault::rebuild_needed);
    fs::remove(copy.path("world.jsonl"));
    fs::remove(copy.path("map.json"));
    CHECK(refused(opened(copy).answer).fault == folder_fault::missing);
    CHECK(refused(opened(copy.place() + "/none").answer).fault == folder_fault::missing);
}

TEST_CASE("a start page is read up to its limit and no further") {
    const map_copy copy("yard");
    const auto limit = folder_limit(folder_kind::world);
    fs::resize_file(copy.path("world.jsonl"), limit + 1);
    const opened over(copy);
    CHECK(refused(over.answer).fault == folder_fault::over_limit);
    CHECK(refused(over.answer).found_bytes == limit + 1);
    CHECK(over.budget.peak() == 0);
    // At the limit it is read, and what follows the end line is another form.
    fs::resize_file(copy.path("world.jsonl"), limit);
    const opened full(copy);
    CHECK(refused(full.answer).fault == folder_fault::rebuild_needed);
    CHECK(full.budget.peak() >= limit);
}

TEST_CASE("a page cannot name a piece over its limit") {
    struct limit_row {
        std::string_view file;
        std::string_view page;
        folder_kind kind;
        square_place region;
    };
    constexpr std::string_view east = "pages/r_0_-1.region.jsonl", west = "pages/r_-1_-1.region.jsonl";
    for (const auto& row : {limit_row{"pieces/s_0_-1.things.jsonl", east, folder_kind::things, {0, -1}},
                            {"pieces/s_0_-1.ground.jsonl", east, folder_kind::ground, {0, -1}},
                            {"pieces/r_-1_-1.p1.plants.jsonl", west, folder_kind::plants, {-1, -1}}}) {
        CAPTURE(row.file);
        const map_copy copy("yard");
        const auto named = reference(copy.read(row.file));
        const auto stated = [&](std::uint64_t bytes) {
            return named.substr(0, named.find(',') + 1) + std::to_string(bytes) + "]";
        };
        const auto most = folder_limit(row.kind);
        copy.with(row.page, {named, stated(most + 1)}, [&] {
            folder_budget budget;
            const auto failure = refused(opened(copy).map().region(row.region, budget));
            CHECK(failure.fault == folder_fault::over_limit);
            CHECK(folder_path(failure.file) == row.file);
        });
        // At the limit the page is good, and the file is the one that is wrong.
        copy.edit(row.page, {named, stated(most)});
        CHECK(first_failure(copy, row.file).fault == folder_fault::wrong_length);
    }
}

TEST_CASE("a link or a folder in the place of a file is refused, also when it leads to the right bytes") {
    for (const std::string_view file : {"map.json", "pages/models.jsonl", "pieces/s_0_-1.things.jsonl"}) {
        CAPTURE(file);
        const map_copy copy("yard");
        const auto elsewhere = copy.path("moved");
        fs::rename(copy.path(file), elsewhere);
        fs::create_symlink(elsewhere, copy.path(file));
        CHECK(first_failure(copy, file).fault == folder_fault::not_a_plain_file);
        fs::remove(copy.path(file));
        fs::create_directory(copy.path(file));
        CHECK(first_failure(copy, file).fault == folder_fault::not_a_plain_file);
    }
    const map_copy copy("yard");
    fs::rename(copy.path("pages"), copy.path("moved"));
    fs::create_directory_symlink(copy.path("moved"), copy.path("pages"));
    CHECK(first_failure(copy, "pages/models.jsonl").fault == folder_fault::not_a_plain_file);

    const map_copy start("yard");
    fs::rename(start.path("world.jsonl"), start.path("moved"));
    fs::create_symlink(start.path("moved"), start.path("world.jsonl"));
    CHECK(refused(opened(start).answer).fault == folder_fault::rebuild_needed);
    // The folder itself is the choice of the caller, so a link may lead there.
    const map_copy whole("yard");
    const map_trace::scratch_folder other;
    fs::create_directory_symlink(whole.folder.path, other.path / "map");
    const auto name = (other.path / "map").u8string();
    CHECK(opened(std::string(name.begin(), name.end())).map().staged_files() == 0);
}

TEST_CASE("a name with other capital letters is missing on every system") {
    struct spelling {
        std::string_view name;
        std::string_view other;
        std::string_view file;
        folder_fault fault;
    };
    using enum folder_fault;
    for (const auto& row :
         {spelling{"pages/models.jsonl", "pages/Models.jsonl", "pages/models.jsonl", missing},
          {"pages", "PAGES", "pages/models.jsonl", missing},
          {"map.json", "Map.json", "map.json", missing},
          {"world.jsonl", "World.jsonl", "map.json", rebuild_needed},
          {"pieces/s_0_-1.things.jsonl", "pieces/S_0_-1.things.jsonl", "pieces/s_0_-1.things.jsonl", missing}}) {
        CAPTURE(row.other);
        const map_copy copy("yard");
        // Two steps, because a rename that changes only the letters does nothing on some systems.
        fs::rename(copy.path(row.name), copy.path("moved"));
        fs::rename(copy.path("moved"), copy.path(row.other));
        CHECK(first_failure(copy, row.file).fault == row.fault);
    }
}

TEST_SUITE_END();
