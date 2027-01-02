#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scoped_acquisition.hpp"
#include "worlddata/map/surface_session.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <variant>
#include <vector>

namespace {

using namespace map_scene_trace;
using map_session::number_of;

/// A P row: something in a map that names something, as a made thing that names the next one of its kind.
struct name_place {
    explicit name_place(const std::vector<std::string>& row)
        : length(number_of<std::size_t>(row.at(3))), each(number_of<std::size_t>(row.at(4))), home(row.at(5)),
          made(row.at(6)), next(row.at(7)), end(row.at(8)), nobody(row.at(9)), edits(row.begin() + 10, row.end()) {}

    std::size_t length;
    std::size_t each;
    std::string home;
    std::string made;
    std::string next;
    std::string end;
    std::string nobody;
    /// What is found in the map, each with what stands there then.
    std::vector<std::string> edits;
};

enum class name_case : std::uint8_t { itself = 1, each_other, chain, missing };

std::string with(std::string text, std::string_view find, std::string_view put) {
    for (auto at = text.find(find); at != std::string::npos; at = text.find(find, at + put.size()))
        text.replace(at, find.size(), put);
    return text;
}

void replace_one(std::string& text, std::string_view find, std::string_view put) {
    const auto at = text.find(find);
    REQUIRE(at != std::string::npos);
    REQUIRE(text.find(find, at + 1) == std::string::npos);
    text.replace(at, find.size(), put);
}

/// The public map with the made things of one case.
class made_map {
  public:
    made_map(const name_place& place, name_case which)
        : place_(place), which_(which), count_(which == name_case::each_other ? 2
                                               : which == name_case::chain    ? place.length
                                                                              : 1) {}

    std::string text(std::string map) const {
        for (std::size_t at = 0; at < place_.edits.size(); at += 2)
            replace_one(map, place_.edits[at], with(with(place_.edits[at + 1], "<made>", rows(0)), "{next}", next(0)));
        if (count_ <= place_.each)
            return map;
        std::string shelves = R"("surfacePatches": [)";
        for (auto first = place_.each; first < count_; first += place_.each)
            shelves +=
                R"({"key":)" + home(first) +
                R"(,"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"ZAAAAGQAAABkAAAAZAAAAA==",)"
                R"("cells":"AQAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],)"
                R"("records":[)" +
                rows(first) + "]},";
        replace_one(map, R"("surfacePatches": [)", shelves);
        replace_one(map, R"("surfaces": [)",
                    R"("surfaces": [{"id":"shelf","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)"
                    R"("heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ",)"
                    R"("datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native","semanticSha256":")" +
                        std::string(64, '0') + "\"},");
        return map;
    }

  private:
    std::string home(std::size_t at) const {
        return at < place_.each
                   ? place_.home
                   : R"({"surfaceId":"shelf","slotX":")" + std::to_string(20 + at / place_.each) + R"(","slotZ":"0"})";
    }
    std::string named(const std::string& text, std::size_t at) const {
        return with(with(text, "{n}", std::to_string(at)), "{home}", home(at));
    }
    std::string next(std::size_t at) const {
        if (which_ == name_case::missing)
            return place_.nobody;
        if (which_ == name_case::chain && at + 1 == count_)
            return place_.end;
        return named(place_.next, (at + 1) % count_);
    }
    std::string rows(std::size_t first) const {
        std::string text;
        for (auto at = first; at < std::min(count_, first + place_.each); ++at)
            text += (at == first ? "" : ",") + named(with(place_.made, "{next}", next(at)), at);
        return text;
    }

    const name_place& place_;
    name_case which_;
    std::size_t count_;
};

std::string limit(const std::optional<refusal>& capacity) {
    return capacity && capacity->has(refusal_field::budget)
               ? std::string(capacity->budget().view()) + "," + std::to_string(capacity->actual_count()) + "," +
                     std::to_string(capacity->limit())
               : "-";
}

std::string held(const map_effective_view& view) {
    std::vector<std::string_view> ids;
    for (const auto& record : view.records)
        ids.push_back(record.reference.id);
    std::ranges::sort(ids);
    std::string names;
    for (const auto id : ids)
        names.append(names.empty() ? "" : "\n").append(id);
    return std::to_string(ids.size()) + ":" +
           khaoz::worlddata::tiles::digest_hex(khaoz::worlddata::sha256(std::as_bytes(std::span(names))))
               .substr(0, 16) +
           ":" + std::to_string(view.surfaces.size());
}

std::string number_text(const refusal& error) { return std::to_string(static_cast<int>(error.reason)); }

std::string ground(const open_map& map, const space_scope& scope) {
    auto session = surface_session::open(map.lease(), scope);
    if (const auto* error = std::get_if<refusal>(&session))
        return number_text(*error);
    const auto answer =
        scoped_acquisition::acquire(**std::get_if<std::unique_ptr<surface_session>>(&session), {scope, {}});
    if (const auto* error = std::get_if<refusal>(&answer))
        return number_text(*error);
    constexpr std::array<std::string_view, 4> statuses{"Complete", "Incomplete", "CapacityExceeded",
                                                       "NotRepresentable"};
    const auto& window = **std::get_if<std::shared_ptr<const scoped_acquisition>>(&answer);
    const auto& view = window.view();
    std::string missing;
    for (const auto& row : view.unavailable)
        missing += (missing.empty() ? "" : ",") + std::string(row.what) + "@" + std::string(row.key.surface_id) + "/" +
                   std::to_string(row.key.slot_x) + "/" + std::to_string(row.key.slot_z);
    return std::string(statuses.at(static_cast<std::size_t>(view.status))) + ";" + limit(window.capacity()) + ";" +
           held(view) + ";" + missing;
}

std::string scene(const scene_acquisition_result& result) {
    std::string missing;
    for (const auto& row : result.witness.unavailable)
        missing += (missing.empty() ? "" : ",") + row.kind + "@" + row.id;
    return std::string(status_name(result.status)) + ";" + limit(result.capacity) + ";" +
           (result.scene ? held(result.scene->surface_view()) : "-") + ";" + missing;
}

/// The windows of a made map: beside the made things, over them, and over the whole map.
std::array<scene_scope, 3> windows() {
    const auto window = [](float_xz minimum, float_xz maximum) {
        scene_scope scope{};
        scope.surfaces.minimum = minimum;
        scope.surfaces.maximum = maximum;
        scope.surfaces.roles = scene_roles;
        scope.draw = {minimum.x, -64, minimum.z, maximum.x, 32, maximum.z};
        scope.channels = scene_channels::all;
        return scope;
    };
    return {window({-2, -2}, {4, 4}), window({1281, -4}, {1284, -1}), window({-260, -260}, {1300, 260})};
}

std::string answer(const std::string& text) {
    auto opened = open_map::from_memory(text);
    if (const auto* error = std::get_if<refusal>(&opened))
        return number_text(*error) + (error->has(refusal_field::budget) ? " " + limit(*error) : "");
    const auto& map = **std::get_if<std::unique_ptr<open_map>>(&opened);
    std::string row;
    for (const auto& scope : windows())
        row += ground(map, scope.surfaces) + "\t";
    const auto lease = map.lease();
    const auto assets = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, "ledge"));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    if (const auto* failure = std::get_if<scene_capture_failure>(&captured)) {
        constexpr std::array<std::string_view, 9> statuses{
            "Ready", "Invalid",          "Incomplete",       "Missing",    "Corrupt",
            "Stale", "NotRepresentable", "CapacityExceeded", "OutOfMemory"};
        return row + std::string(statuses.at(static_cast<std::size_t>(failure->status))) + ";" + limit(failure->detail);
    }
    const auto& generation = std::get<std::shared_ptr<const scene_generation>>(captured);
    for (const auto& scope : windows())
        row += scene(acquire_scene(map, generation, scope)) + "\t";
    row.pop_back();
    return row;
}

/// The answer from a thread whose stack is small where the system gives a small one, so that a depth that grows with
/// the file ends the test.
std::string answer_beside(const std::string& text) {
    std::string row;
    std::thread([&] { row = answer(text); }).join();
    return row;
}

} // namespace

TEST_CASE("whatever a map names, its windows answer as in C#" * doctest::test_suite("map_scene_names")) {
    auto map = map_trace::bytes_of("fixtures/map/maps/ledge/whole.json");
    map.resize(map.rfind(',', map.find(R"("foliage": {)")));
    map += '}';
    std::vector<name_place> places;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-names.tsv")) {
        const auto row = map_session::split(line, '\t');
        CAPTURE(row[1]);
        if (row[0] == "P") {
            places.emplace_back(row);
            continue;
        }
        CAPTURE(row[2]);
        const auto which = number_of<int>(row[2]);
        auto text = map;
        if (which != 0) {
            REQUIRE_FALSE(places.empty());
            text = made_map(places.back(), static_cast<name_case>(which)).text(map);
        }
        const auto wanted = line.substr(row[0].size() + row[1].size() + row[2].size() + 3);
        const auto answered = answer_beside(text);
        // C# checks lights, roofs and seats when it reads the text, and native code when it opens a scene that holds
        // them.
        if (wanted.find(';') == std::string::npos && answered.find(';') != std::string::npos)
            CHECK_FALSE(answered.substr(answered.rfind('\t') + 1).starts_with("CompleteForScope"));
        else
            CHECK(answered == wanted);
        ++cases;
    }
    CHECK(cases > 80);
}
