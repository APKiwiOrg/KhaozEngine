#include "map_open_folder.hpp"
#include "worlddata/map/content_cell.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/generation_files.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/surface_incidence.hpp"
#include "worlddata/map/surface_session.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cstddef>
#include <filesystem>
#include <latch>
#include <memory>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

fs::path public_map(std::string_view map) { return fs::path("fixtures/map/maps") / map; }

std::string row_of(std::string_view map, const map_lease& lease) {
    const bool manifest = lease.picture().form == root_form::manifest;
    std::string row(map);
    const auto* root = std::get_if<std::string>(&lease.picture().root->native_digest());
    row.append(manifest ? "\tmanifest\t" : "\tdocument\t").append(lease.picture().snapshot_id);
    return row.append(1, '\t').append(root == nullptr ? "-" : *root);
}

std::string with(std::string text, std::string_view before, std::string_view after) {
    const auto at = text.find(before);
    REQUIRE(at != std::string::npos);
    return text.replace(at, before.size(), after);
}

map_lease reloaded(open_map& map) {
    auto result = map.reload();
    REQUIRE(std::holds_alternative<map_lease>(result));
    return std::move(*std::get_if<map_lease>(&result));
}

refusal refused(const open_map_result& result) {
    REQUIRE(std::holds_alternative<refusal>(result));
    return *std::get_if<refusal>(&result);
}

bool changed(const open_map& map, const map_lease& since) {
    const auto result = map.changed(since);
    REQUIRE(std::holds_alternative<bool>(result));
    return *std::get_if<bool>(&result);
}

refusal refused(const map_lease_result& result) {
    REQUIRE(std::holds_alternative<refusal>(result));
    return *std::get_if<refusal>(&result);
}

std::string manifest_of(std::string_view tiles) {
    return std::string(R"({"formatVersion":9,"id":"m","terrain":{},"tiles":[)").append(tiles).append("]}");
}

std::string tile_row(int x, int z, char digit) {
    return R"({"x":)" + std::to_string(x) + R"(,"z":)" + std::to_string(z) + R"(,"hash":")" + std::string(64, digit) +
           R"("})";
}

using number_cell = content_cell<int>;
using number_answer = std::variant<number_cell::content, refusal>;

} // namespace

TEST_SUITE_BEGIN("map_open");

TEST_CASE("every public map opens under the names that C# gives it") {
    std::istringstream answers(bytes_of("fixtures/map/open-maps.tsv"));
    std::string expected;
    for (const std::string_view map : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        const auto file = public_map(map) / "whole.json";
        const auto whole = opened(open_map::from_file(text_of(file)));
        REQUIRE(std::getline(answers, expected));
        CHECK(row_of(map, whole->lease()) == expected);
        CHECK(row_of(map, opened(open_map::from_memory(bytes_of(file)))->lease()) == expected);
        const auto tiled = opened(open_map::from_folder(text_of(public_map(map) / "tiled")));
        REQUIRE(std::getline(answers, expected));
        CHECK(row_of(map, tiled->lease()) == expected);

        const auto lease = whole->lease();
        const auto patches = lease.picture().root->patches();
        CHECK_FALSE(patches.empty());
        for (std::size_t i = 0; i < patches.size(); ++i)
            CHECK(lease.embedded_patch(i) == &patches[i]);
    }
    CHECK_FALSE(std::getline(answers, expected));
}

TEST_CASE("the snapshot of a one-file map does not depend on the order of its patches") {
    const auto bytes = bytes_of(public_map("cave") / "whole.json");
    const auto list = bytes.find('[', bytes.find("\"surfacePatches\"")) + 1;
    std::vector<std::string> patches;
    std::size_t start = 0;
    std::size_t end = list;
    for (std::size_t at = list, depth = 0; depth != 0 || bytes[at] != ']'; ++at) {
        if (bytes[at] == '{' && depth++ == 0)
            start = at;
        if (bytes[at] == '}' && --depth == 0) {
            end = at + 1;
            patches.push_back(bytes.substr(start, end - start));
        }
    }
    REQUIRE(patches.size() == 5);
    std::string turned;
    for (std::size_t i = patches.size(); i-- > 0;)
        turned.append(patches[i]).append(i == 0 ? "" : ",");
    const auto other = std::string(bytes).replace(list, end - list, turned);
    const auto first = opened(open_map::from_memory(bytes))->lease();
    const auto second = opened(open_map::from_memory(other))->lease();
    CHECK(second.picture().snapshot_id == first.picture().snapshot_id);
    CHECK(second.picture().file_sha256 != first.picture().file_sha256);
}

TEST_CASE("a tile is found by its place, whatever the order of the manifest") {
    scratch_folder folder;
    write_bytes(folder.path / "map.json",
                manifest_of(tile_row(1, 0, 'a') + ',' + tile_row(0, 1, 'b') + ',' + tile_row(-1, 1, 'c')));
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    const auto lease = map->lease();
    const std::array found{lease.tile({1, 0}), lease.tile({0, 1}), lease.tile({-1, 1})};
    for (const auto* cell : found)
        CHECK(cell != nullptr);
    CHECK(found[0] != found[1]);
    CHECK(found[1] != found[2]);
    CHECK(lease.tile({1, 1}) == nullptr);
    CHECK(lease.tile({0, 0}) == nullptr);
}

TEST_CASE("a reload shares what did not change and leaves the old generation as it was") {
    scratch_folder folder;
    const auto file = folder.path / "map.json";
    const auto first_bytes = bytes_of(public_map("shore") / "tiled/map.json");
    write_bytes(file, first_bytes);
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    const auto first = map->lease();
    const auto rows = first.picture().root->directory();
    REQUIRE(rows.size() == 6);
    const auto place = map_tile_coord{0, 0};
    REQUIRE(first.tile(place) != nullptr);

    SUBCASE("equal bytes keep the generation") {
        CHECK_FALSE(changed(*map, first));
        CHECK(reloaded(*map).generation() == first.generation());
    }
    SUBCASE("other bytes with the same content share every cell") {
        write_bytes(file, first_bytes + "\n");
        CHECK(changed(*map, first));
        CHECK(map->lease().generation() == first.generation());
        const auto next = reloaded(*map);
        CHECK(changed(*map, first));
        CHECK_FALSE(changed(*map, next));
        CHECK(next.generation() > first.generation());
        CHECK(next.picture().snapshot_id != first.picture().snapshot_id);
        CHECK(next.tile(place) == first.tile(place));
        for (std::size_t i = 0; i < rows.size(); ++i)
            CHECK(next.directory(i) == first.directory(i));
    }
    SUBCASE("a changed tile gets a new cell") {
        const std::string hash(first.picture().root->tiles()[0].hash);
        const auto* const cell = first.tile(place);
        write_bytes(file, with(first_bytes, hash, std::string(64, 'a')));
        const auto next = reloaded(*map);
        CHECK(next.tile(place) != cell);
        CHECK(first.tile(place) == cell);
        CHECK(first.picture().root->tiles()[0].hash == hash);
        CHECK(map->lease().tile(place) == next.tile(place));
        for (std::size_t i = 0; i < rows.size(); ++i)
            CHECK(next.directory(i) == first.directory(i));
    }
    SUBCASE("a changed page gets a new cell") {
        write_bytes(file, with(first_bytes, rows[2].sha256, std::string(64, 'a')));
        const auto next = reloaded(*map);
        CHECK(next.tile(place) == first.tile(place));
        for (std::size_t i = 0; i < rows.size(); ++i)
            CHECK((next.directory(i) == first.directory(i)) == (i != 2));
    }
    SUBCASE("a tile that is gone is in the old generation only") {
        write_bytes(file, manifest_of(""));
        const auto next = reloaded(*map);
        CHECK(next.tile(place) == nullptr);
        CHECK(next.picture().root->directory().empty());
        CHECK(first.tile(place) != nullptr);
        CHECK(first.directory(5) != nullptr);
        write_bytes(file, first_bytes);
        CHECK(reloaded(*map).tile(place) != nullptr);
    }
}

TEST_CASE("a tile is read once, stays as long as somebody holds it and is refused with its place") {
    scratch_folder folder;
    fs::copy(public_map("cave") / "tiled", folder.path, fs::copy_options::recursive);
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    auto opened_files = generation_files::open(map->lease());
    REQUIRE(std::holds_alternative<generation_files>(opened_files));
    const auto& files = *std::get_if<generation_files>(&opened_files);
    const auto content = [](const tile_payload& read) {
        REQUIRE(std::holds_alternative<tile_cell::content>(read));
        return *std::get_if<tile_cell::content>(&read);
    };
    CHECK(content(files.tile({7, 7})) == nullptr);

    const auto path = map_tile_path(text_of(folder.path), {0, 0}, map->lease().picture().root->tiles()[0].hash);
    REQUIRE(std::holds_alternative<fs::path>(path));
    auto held = content(files.tile({0, 0}));
    REQUIRE(held != nullptr);
    CHECK(held->lists.placements.has_value());
    fs::remove(*std::get_if<fs::path>(&path));
    CHECK(content(files.tile({0, 0})) == held);
    held.reset();
    const auto gone = files.tile({0, 0});
    REQUIRE(std::holds_alternative<map_tile_failure>(gone));
    const auto& error = std::get_if<map_tile_failure>(&gone)->first;
    CHECK(error.reason == refusal_reason::pinned_content_unavailable);
    CHECK(error.has(refusal_field::tile_x));
}

TEST_CASE("a file that is exchanged after the map was opened is damaged and never new content") {
    scratch_folder folder;
    fs::copy(public_map("cave") / "tiled", folder.path, fs::copy_options::recursive);
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    const auto opened_files = generation_files::open(map->lease());
    REQUIRE(std::holds_alternative<generation_files>(opened_files));
    const auto& files = *std::get_if<generation_files>(&opened_files);

    SUBCASE("a tile") {
        const auto path = map_tile_path(text_of(folder.path), {0, 0}, map->lease().picture().root->tiles()[0].hash);
        REQUIRE(std::holds_alternative<fs::path>(path));
        const auto& file = *std::get_if<fs::path>(&path);
        const auto written = bytes_of(file);
        write_bytes(file, with(written, "4.5", "5.5"));
        const auto exchanged = files.tile({0, 0});
        REQUIRE(std::holds_alternative<map_tile_failure>(exchanged));
        CHECK(std::get_if<map_tile_failure>(&exchanged)->first.reason == refusal_reason::digest_mismatch);
        write_bytes(file, written);
        CHECK(std::holds_alternative<tile_cell::content>(files.tile({0, 0})));
    }
    SUBCASE("a patch") {
        page_account account;
        const auto directory = files.directory(0, account);
        REQUIRE(std::holds_alternative<directory_cell::content>(directory));
        const auto& pages = **std::get_if<directory_cell::content>(&directory);
        const auto index = files.page(files.index().directory()[0].surface_id, pages, 0, account);
        REQUIRE(std::holds_alternative<index_cell::content>(index));
        const auto& entries = **std::get_if<index_cell::content>(&index);
        const auto& entry = entries.entries.rows()[0];
        std::vector<fs::path> payloads;
        for (const auto& found : fs::recursive_directory_iterator(folder.path / "tiles/surfaces/p"))
            if (found.is_regular_file())
                payloads.push_back(found.path());
        const auto own =
            std::ranges::find(payloads, entry.payload_sha256, [](const auto& p) { return p.stem().string(); });
        REQUIRE(own != payloads.end());
        const auto other = std::ranges::find_if(payloads, [&](const auto& p) { return p != *own; });
        REQUIRE(other != payloads.end());
        const auto written = bytes_of(*own);
        write_bytes(*own, bytes_of(*other));
        const auto exchanged = files.patch(entry, entries.patches[0]);
        REQUIRE(std::holds_alternative<surface_storage_failure>(exchanged));
        const auto& failure = *std::get_if<surface_storage_failure>(&exchanged);
        CHECK(failure.status == surface_patch_status::corrupt);
        REQUIRE(failure.detail.has_value());
        CHECK(filled(failure.detail).reason == refusal_reason::digest_mismatch);
        write_bytes(*own, written);
        CHECK(std::holds_alternative<patch_content_cell::content>(files.patch(entry, entries.patches[0])));
    }
}

TEST_CASE("a refused reload keeps the generation, and the next one works") {
    scratch_folder folder;
    const auto file = folder.path / "map.json";
    write_bytes(file, manifest_of(tile_row(0, 0, 'a')));
    const auto map = opened(open_map::from_folder(text_of(folder.path)));
    const auto first = map->lease();

    write_bytes(file, manifest_of(tile_row(0, 0, 'a') + ',' + tile_row(0, 0, 'b')));
    CHECK(refused(map->reload()).reason == refusal_reason::identity_duplicate);
    fs::remove(file);
    CHECK(refused(map->reload()).reason == refusal_reason::document_manifest_missing);
    const auto gone = map->changed(first);
    REQUIRE(std::holds_alternative<refusal>(gone));
    CHECK(std::get_if<refusal>(&gone)->reason == refusal_reason::document_manifest_missing);
    CHECK(map->lease().generation() == first.generation());
    CHECK(map->lease().tile({0, 0}) == first.tile({0, 0}));

    write_bytes(file, manifest_of(tile_row(0, 0, 'a') + ',' + tile_row(1, 0, 'b')));
    const auto next = reloaded(*map);
    CHECK(next.generation() > first.generation());
    CHECK(next.tile({0, 0}) == first.tile({0, 0}));
    CHECK(next.tile({1, 0}) != nullptr);
}

TEST_CASE("a one-file map reloads its patches and keeps the old ones for an old lease") {
    scratch_folder folder;
    const auto file = folder.path / "map.json";
    const auto bytes = bytes_of(public_map("cave") / "whole.json");
    write_bytes(file, bytes);
    const auto map = opened(open_map::from_file(text_of(file)));
    const auto first = map->lease();
    const auto* const patch = first.embedded_patch(0);
    const auto snapshot = first.picture().snapshot_id;

    write_bytes(file, bytes + "\n");
    const auto same = reloaded(*map);
    CHECK(same.generation() > first.generation());
    CHECK(same.picture().snapshot_id == snapshot);
    write_bytes(file, R"({"formatVersion":9,"id":"m","terrain":{}})");
    const auto next = reloaded(*map);
    CHECK(next.picture().root->patches().empty());
    CHECK(next.picture().snapshot_id != snapshot);
    CHECK(first.embedded_patch(0) == patch);
    CHECK(patch->data().key.surface_id == same.embedded_patch(0)->data().key.surface_id);
}

TEST_CASE("a one-file map makes its index for the first question or says why it cannot") {
    const std::array roles{surface_role::support_floor};
    space_scope scope;
    scope.maximum = {1, 1};
    scope.roles = roles;
    const auto document = bytes_of("fixtures/map/session-document.json");
    const auto map = opened(open_map::from_memory(document));
    CHECK(std::holds_alternative<std::unique_ptr<surface_session>>(surface_session::open(map->lease(), scope)));

    const auto broken = opened(
        open_map::from_memory(with(document, R"("vertex":{"surfaceId":"floor")", R"("vertex":{"surfaceId":"cellar")")));
    const auto refused = surface_session::open(broken->lease(), scope);
    REQUIRE(std::holds_alternative<refusal>(refused));
    CHECK(std::get_if<refusal>(&refused)->reason == refusal_reason::reference_missing);
    CHECK(std::get_if<refusal>(&refused)->surface_id().view() == "cellar");
}

TEST_CASE("the records beside a patch cost no more than their limits") {
    const auto map = opened(open_map::from_file(text_of(public_map("cave") / "whole.json")));
    const auto lease = map->lease();
    std::vector<ground_surface> surfaces;
    for (const auto& surface : lease.picture().surfaces)
        surfaces.push_back(surface.ground);
    const resident_records records(lease.picture().root->patches(), surfaces);
    std::int64_t rows = 0;
    for (const auto& list : incident_rows(records))
        rows += static_cast<std::int64_t>(list.size());
    REQUIRE(rows > 1);
    CHECK_NOTHROW((void)incident_rows(records, {.rows = rows}));
    const auto over = [&](const incidence_limits& limits) {
        try {
            (void)incident_rows(records, limits);
        } catch (const refusal_error& error) {
            CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
            return std::string(error.detail.budget().view()) + " " + std::to_string(error.detail.actual_count()) + "/" +
                   std::to_string(error.detail.limit());
        }
        return std::string();
    };
    CHECK(over({.rows = rows - 1}) == "MaxIncidentRows " + std::to_string(rows) + "/" + std::to_string(rows - 1));
    CHECK(over({.work = 0}).starts_with("MaxIncidenceWork "));
}

TEST_CASE("a map that cannot be opened names its file") {
    scratch_folder folder;
    const auto file = folder.path / "map.json";
    const auto name = text_of(file);
    const auto place = text_of(folder.path);

    fs::create_directory(file);
    const auto directory = refused(open_map::from_folder(place));
    CHECK(directory.reason == refusal_reason::document_manifest_missing);
    CHECK(directory.source_name().view() == place);
    CHECK(directory.path().view() == name);
    fs::remove(file);

    const auto missing = refused(open_map::from_folder(place));
    CHECK(missing.reason == refusal_reason::document_manifest_missing);
    CHECK(missing.source_name().view() == place);
    CHECK(missing.path().view() == name);
    CHECK(refused(open_map::from_folder(place + "/none")).reason == refusal_reason::document_manifest_missing);
    const auto absent = refused(open_map::from_file(name));
    CHECK(absent.reason == refusal_reason::document_read_failed);
    CHECK(absent.path().view() == name);

    write_bytes(file, "");
    fs::resize_file(file, max_map_root_bytes + 1);
    for (const auto& large : {refused(open_map::from_folder(place)), refused(open_map::from_file(name))}) {
        CHECK(large.reason == refusal_reason::work_capacity_exceeded);
        CHECK(large.budget().view() == "MaxRootBytes");
        CHECK(large.actual_byte_count() == static_cast<std::int64_t>(max_map_root_bytes) + 1);
        CHECK(large.limit() == static_cast<std::int64_t>(max_map_root_bytes));
        CHECK(large.path().view() == name);
    }

    write_bytes(file, "[]");
    const auto non_object = refused(open_map::from_folder(place));
    CHECK(non_object.reason == refusal_reason::schema_object_required);
    CHECK(non_object.source_name().view() == name);
    CHECK_FALSE(non_object.has(refusal_field::path));

    for (const std::string_view infinite :
         {R"("terrain":{"waterLevel":1e999})", R"("terrain":{},"tileSize":1e999)",
          R"("terrain":{},"bounds":{"minX":-1e999,"minZ":0,"maxX":1,"maxZ":1})",
          R"("terrain":{},"playableBounds":{"minX":-1e999,"minZ":0,"maxX":1,"maxZ":1})"}) {
        CAPTURE(infinite);
        const auto bytes = std::string(R"({"formatVersion":9,"id":"m",)").append(infinite).append("}");
        write_bytes(file, bytes);
        CHECK(refused(open_map::from_folder(place)).reason == refusal_reason::value_nonfinite);
        CHECK(refused(open_map::from_file(name)).reason == refusal_reason::value_nonfinite);
        CHECK(refused(open_map::from_memory(bytes)).reason == refusal_reason::value_nonfinite);
    }
}

TEST_CASE("a cell reads once at a time and lends one content") {
    const number_cell cell(cell_memory::while_used);
    std::atomic<int> reads = 0;
    std::atomic<int> inside = 0;
    std::latch start(4);
    std::vector<number_cell::content> seen(4);
    {
        std::vector<std::thread> threads;
        threads.reserve(seen.size());
        for (auto& content : seen)
            threads.emplace_back([&] {
                start.arrive_and_wait();
                const auto answer = cell.get([&]() -> number_answer {
                    if (inside.fetch_add(1) != 0)
                        reads += 100;
                    ++reads;
                    --inside;
                    return std::make_shared<const int>(7);
                });
                content = *std::get_if<number_cell::content>(&answer);
            });
        for (auto& thread : threads)
            thread.join();
    }
    CHECK(reads < 100);
    CHECK(reads >= 1);
    for (const auto& content : seen)
        CHECK(*content == 7);
}

TEST_CASE("a cell keeps its content by its rule and never a refusal") {
    for (const auto memory : {cell_memory::while_used, cell_memory::always}) {
        const bool always = memory == cell_memory::always;
        const number_cell cell(memory);
        int reads = 0;
        const auto refuse = [&]() -> number_answer {
            ++reads;
            return refusal(refusal_reason::document_read_failed);
        };
        const auto read = [&]() -> number_answer {
            ++reads;
            return std::make_shared<const int>(reads);
        };
        const auto content_of = [](const number_answer& answer) {
            const auto* content = std::get_if<number_cell::content>(&answer);
            return content == nullptr ? number_cell::content() : *content;
        };
        CHECK(content_of(cell.get(refuse)) == nullptr);
        auto first = content_of(cell.get(read));
        CHECK(reads == 2);
        CHECK(content_of(cell.get(refuse)) == first);
        CHECK(reads == 2);
        const std::weak_ptr<const int> content = first;
        first.reset();
        CHECK(content.expired() != always);
        CHECK((content_of(cell.get(refuse)) != nullptr) == always);
    }
}

TEST_SUITE_END();
