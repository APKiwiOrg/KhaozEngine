#include "map_folder_checks.hpp"

#include "worlddata/map/folder_check_facts.hpp"
#include "worlddata/map/folder_convert_rows.hpp"
#include "worlddata/map/map_expansion_input.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/root_table.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <iterator>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// One map as the check compares it, and as the writer of format 9 gives it.
struct map_reading {
    std::vector<std::tuple<check_kind, std::string, short_digest>> facts;
    std::string text;
};

/// The rows of these lists have no order in format 10, and the digest over all patches stands nowhere.
std::string rows_of(std::string_view list) {
    std::vector<std::string> rows;
    for (const auto item : canonical_items(list)) {
        const canonical_object row(item);
        auto& text = rows.emplace_back();
        for (const auto& member : row.members())
            if (member.name != "semanticSha256")
                text.append(member.name).append(member.value).append(",");
    }
    std::ranges::sort(rows);
    std::string text;
    for (const auto& row : rows)
        text.append(row).append(";");
    return text;
}

std::string text_of(const map_root& root, const khaoz::fp::FpScope& scope) {
    constexpr std::array<std::string_view, 4> lists{"placements", "spawns", "playerSpawns", "surfaces"};
    std::string text;
    for (const auto& member : members_of(type_named("MapDocument"))) {
        if (member.name == "$schema" || member.name == "surfacePatches")
            continue;
        // An empty block with the cell size that C# gives is none, and a save leaves it out.
        if (member.name == "terrainOverrides") {
            text.append(std::to_string(root.sculpt_cell_size())).append("\n");
            continue;
        }
        text.append(member.name).append(":");
        if (const auto* block = root.converter_block(member.name)) {
            text.append(conversion::text_of(scope, [&](form_writer& out) { block->write(out); }));
        } else {
            const auto value = conversion::typed_member(scope, root, member.name);
            text.append(names_contain(lists, member.name) ? rows_of(value) : value);
        }
        text.append("\n");
    }
    std::vector<std::string> patches;
    for (const auto& patch : root.patches())
        patches.push_back(std::get<std::string>(encode_surface_patch(patch)));
    std::ranges::sort(patches);
    for (const auto& patch : patches)
        text.append(patch).append("\n");
    return text;
}

/// Nothing for a text that format 9 does not take.
std::optional<map_reading> read_as_both(std::string_view text) {
    const auto opened = open_map::from_memory(text);
    const auto* map = std::get_if<std::unique_ptr<open_map>>(&opened);
    if (map == nullptr)
        return std::nullopt;
    const auto input = load_expansion_input((*map)->lease(), false);
    const khaoz::fp::FpScope scope;
    folder_budget budget;
    conversion::conversion_memory memory(budget);
    check::fact_list facts(memory);
    check::add_rows(facts, *input, {check::moves_of(*input), false}, scope);
    check::add_old_rows(facts, *input);
    facts.sort();
    map_reading result{{}, text_of(*input->lease.picture().root, scope)};
    for (const auto& row : facts.rows())
        result.facts.emplace_back(row.kind, std::string(row.name), row.digest);
    return result;
}

/// A place in a text, with everything that can stand there instead.
struct text_place {
    std::string_view old;
    std::vector<std::string> other;
    /// The members that lead there. A value of a list has the name of the list.
    std::string path;
    /// Whether it is a value alone, which some other one has to be able to replace.
    bool value = false;
};

/// The changes of one text.
class text_places {
  public:
    explicit text_places(std::string_view text) : text_(text) { add(text, ""); }

    [[nodiscard]] std::span<const text_place> all() const noexcept { return places_; }
    [[nodiscard]] std::string changed(const text_place& place, std::string_view other) const {
        return std::string(text_).replace(start_of(place.old), place.old.size(), other);
    }

  private:
    [[nodiscard]] std::size_t start_of(std::string_view part) const {
        return static_cast<std::size_t>(part.data() - text_.data());
    }
    [[nodiscard]] std::string_view between(std::size_t first, std::string_view last) const {
        return text_.substr(first, start_of(last) + last.size() - first);
    }
    /// With the comma that a list or an object needs no longer.
    [[nodiscard]] std::string_view with_comma(std::string_view part) const {
        const auto start = start_of(part), end = start + part.size();
        if (text_[end] == ',')
            return text_.substr(start, part.size() + 1);
        return text_[start - 1] == ',' ? text_.substr(start - 1, part.size() + 1) : part;
    }

    void add(std::string_view value, const std::string& path);

    std::string_view text_;
    std::vector<text_place> places_;
};

std::vector<std::string> others(std::string_view value) {
    if (value == "true")
        return {"false"};
    if (value == "false")
        return {"true"};
    if (value == "null")
        return {R"("x")", R"("7")", R"({"surfaceId":"x","slotX":"0","slotZ":"0"})",
                R"({"scope":"World","kind":"Placement","id":"x"})",
                R"({"id":"x","anchor":{"surfaceId":"x","slotX":"0","slotZ":"0"}})"};
    if (!value.starts_with('"'))
        return {value == "7" ? "8" : "7", value == "0" ? "1" : "0", value == "1" ? "2" : "1"};
    std::vector<std::string> result{"\"x" + std::string(value.substr(1)), value == "\"7\"" ? "\"8\"" : "\"7\""};
    result.push_back("\"" + std::string(64, 'a') + "\"");
    // Packed numbers of the same length.
    if (value.size() > 3)
        result.push_back(std::string(value.substr(0, 1)) + (value[1] == 'D' ? "E" : "D") +
                         std::string(value.substr(2)));
    for (const std::string_view name :
         {"AuthoredBindingsV2", "LegacyXzCallbackV1", "SupportFloor", "PaintOverride", "Native", "LegacyTileWorld",
          "PositiveZ", "NegativeZ", "Surface", "Space", "Placement", "Record", "World", "Local", "Solid", "Door",
          "Support", "Explicit"})
        if (value != "\"" + std::string(name) + "\"")
            result.push_back("\"" + std::string(name) + "\"");
    return result;
}

void text_places::add(std::string_view value, const std::string& path) {
    if (value.starts_with('{')) {
        const canonical_object object(value);
        for (const auto& [name, inner] : object.members()) {
            const auto next = path + "/" + std::string(name);
            places_.push_back({with_comma(between(start_of(name) - 1, inner)), {""}, next + "?"});
            add(inner, next);
        }
    } else if (value.starts_with('[')) {
        const auto items = canonical_items(value);
        for (const auto item : items) {
            places_.push_back({with_comma(item), {""}, path + "-"});
            add(item, path);
        }
        if (items.size() > 1)
            places_.push_back({between(start_of(items[0]), items[1]),
                               {std::string(items[1]).append(",").append(items[0])},
                               path + "~"});
    } else {
        places_.push_back({value, others(value), path, true});
    }
}

} // namespace

TEST_SUITE_BEGIN("map_folder_value_seeds");

TEST_CASE("the check sees a change of a value exactly when format 9 writes the map in another way") {
    auto source = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    source =
        with_rows(source, {"regions", R"({"name":"wedge","shape":{"type":"polygon","points":[[0,0],[4,0],[0,4]]}})"});
    source = changed(source, {R"("role":"PaintOverride")", R"("role":"PaintOverride","paintPriority":3)"});
    const auto text = changed(source, {"{", R"({"$schema":"x","terrainOverrides":{"cellSize":0.5,"tiles":[]},)"});
    const auto old = read_as_both(text).value_or(map_reading{});
    REQUIRE_FALSE(old.facts.empty());
    const text_places places(text);

    std::map<std::string, int, std::less<>> times;
    std::map<std::string_view, std::size_t> taken;
    std::set<std::string_view> changed_paths, value_paths;
    std::size_t seen = 0;
    for (const auto& place : places.all()) {
        // Rows of one list are alike.
        if (++times[place.path] > 2)
            continue;
        if (place.value)
            value_paths.insert(place.path);
        if (place.value && (place.old.front() == '-' || (place.old.front() >= '0' && place.old.front() <= '9'))) {
            const auto zero = read_as_both(places.changed(place, "0")).value_or(map_reading{});
            const auto below = read_as_both(places.changed(place, "-0.0")).value_or(map_reading{});
            CAPTURE(place.path);
            if (!zero.facts.empty() && !below.facts.empty())
                CHECK((zero.facts != below.facts) == (zero.text != below.text));
        }
        const auto start = taken.contains(place.path) ? taken[place.path] : 0;
        for (std::size_t n = 0; n < place.other.size(); ++n) {
            const auto next = (start + n) % place.other.size();
            const auto read = read_as_both(places.changed(place, place.other[next])).value_or(map_reading{});
            if (read.facts.empty())
                continue;
            const bool differs = read.text != old.text;
            CAPTURE(place.path);
            CAPTURE(place.old);
            CAPTURE(place.other[next]);
            CHECK((read.facts != old.facts) == differs);
            if (differs) {
                changed_paths.insert(place.path);
                ++seen;
            }
            taken[place.path] = next;
            break;
        }
    }
    CHECK(seen > 400);
    std::vector<std::string_view> never;
    std::ranges::set_difference(value_paths, changed_paths, std::back_inserter(never));
    // Versions, a member that no reader uses, and a size or a kind that needs other members beside it. One digest is
    // compared nowhere, because it needs all patches of the map.
    CHECK(never == std::vector<std::string_view>{"/$schema",
                                                 "/buildingIntent/markers/supportBinding/kind",
                                                 "/foliage/layers/materials/kind",
                                                 "/foliage/layers/payloadVersion",
                                                 "/foliage/layers/support/kind",
                                                 "/foliage/payloadVersion",
                                                 "/formatVersion",
                                                 "/prefabs/instances/overrides/value/key/kind",
                                                 "/prefabs/instances/overrides/value/type",
                                                 "/regions/shape/type",
                                                 "/surfacePatches/cornerDependencies/cornerZ",
                                                 "/surfacePatches/depth",
                                                 "/surfacePatches/records/footprint/frame/datum",
                                                 "/surfacePatches/records/payloadVersion",
                                                 "/surfacePatches/records/type",
                                                 "/surfacePatches/width",
                                                 "/surfaces/frame/datum",
                                                 "/surfaces/semanticSha256",
                                                 "/water/bodies/domain/frame/datum",
                                                 "/water/media/kind"});
}

TEST_SUITE_END();
