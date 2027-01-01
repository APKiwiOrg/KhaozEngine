#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_check.hpp"
#include "worlddata/map/folder_check_facts.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_links.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/map_expansion_input.hpp"
#include "worlddata/map/open_map.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// Yard with a mask and a support of the same object beside its plants.
std::string yard() {
    constexpr text_change mask{
        R"("exceptionMasks":[])",
        R"("exceptionMasks":[{"id":"added","owner":{"scope":"World","kind":"Placement","id":"post"},)"
        R"("support":{"kind":"Surface","surfaceId":"ledge"},"kind":"Solid",)"
        R"("footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}}])"};
    constexpr text_change owner{R"("ownerSupports":[])",
                                R"("ownerSupports":[{"owner":{"scope":"World","kind":"Placement","id":"post"},)"
                                R"("support":{"kind":"Surface","surfaceId":"ledge"}}])"};
    return changed(changed(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")), mask), owner);
}

std::string with(const std::vector<text_change>& changes) {
    auto text = yard();
    for (const auto& change : changes)
        text = changed(std::move(text), change);
    return text;
}

std::shared_ptr<const map_lease> lease_of(std::string_view text) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    return std::make_shared<const map_lease>(std::get<std::unique_ptr<open_map>>(opened)->lease());
}

/// Holds the files against the map in this text.
check_answer checked(std::string_view text, std::span<const written_file> files,
                     const std::shared_ptr<const verified_assets>& models, folder_budget& budget) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    conversion::conversion_memory memory(budget);
    link_reader reader(budget, memory, map);
    const auto lease = std::make_shared<const map_lease>(map.lease());
    for (const auto& patch : lease->picture().root->patches())
        reader.add_patch(patch);
    const auto links = reader.finish(models);
    return check_folder(lease, *links, files, models, budget);
}

std::vector<written_file> files_of(std::string_view text) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    return std::get<converted_folder>(std::move(answer)).files;
}

std::vector<written_file>::iterator first_of(std::vector<written_file>& files, folder_kind kind) {
    const auto found = std::ranges::find(files, kind, [](const written_file& file) { return file.name.kind; });
    REQUIRE(found != files.end());
    return found;
}

check_failure refused(const check_answer& answer) {
    const auto* failure = std::get_if<check_failure>(&answer);
    REQUIRE(failure != nullptr);
    return *failure;
}

/// What a whole map resolves to, as the check reads it.
class resolved_map {
  public:
    explicit resolved_map(std::string_view text) {
        const auto input = load_expansion_input(map_lease::of(lease_of(text)), false);
        complete_map_expansion_options options;
        options.keep_enumeration = true;
        const auto expanded = expand_map_input(input, models_of("yard"), options);
        REQUIRE(std::holds_alternative<complete_map_expansion>(expanded));
        const khaoz::fp::FpScope scope;
        check::add_products(facts_, std::get<complete_map_expansion>(expanded), {check::moves_of(*input), false},
                            scope);
        facts_.sort();
    }

    /// The kinds and names of the facts that only one of the two maps has with this content.
    [[nodiscard]] std::vector<std::string> beside(const resolved_map& other) const {
        std::vector<std::string> names;
        const auto add = [&](std::span<const check::fact> mine, std::span<const check::fact> theirs) {
            for (const auto& row : mine)
                if (std::ranges::none_of(theirs, [&](const check::fact& there) {
                        return there.kind == row.kind && there.name == row.name && there.digest == row.digest;
                    }))
                    names.push_back(std::string(check_kind_names.at(static_cast<std::size_t>(row.kind))) + " " +
                                    std::string(row.name));
        };
        add(facts_.rows(), other.facts_.rows());
        add(other.facts_.rows(), facts_.rows());
        for (auto& name : names)
            std::ranges::replace(name, '\n', ' ');
        std::ranges::sort(names);
        names.erase(std::ranges::unique(names).begin(), names.end());
        return names;
    }

  private:
    folder_budget budget_;
    conversion::conversion_memory memory_{budget_};
    check::fact_list facts_{memory_};
};

struct difference {
    check_kind kind;
    std::string_view name;
    std::vector<text_change> changes;
    std::optional<square_place> square{};
    std::uint64_t count = 1;
    /// How many facts of other kinds differ, for a change that several rows have to take together.
    std::vector<std::pair<check_kind, std::uint64_t>> also{};
};

} // namespace

TEST_SUITE_BEGIN("map_folder_check");

TEST_CASE("a row that both formats do not give alike is named with its kind and its square") {
    using enum check_kind;
    constexpr square_place hut{0, -1}, corner{-1, -1};
    const std::vector<difference> rows{
        {settings, "displayName", {{R"("displayName":"")", R"("displayName":"Yard")"}}},
        {medium, "bath/water", {{R"("wadeSpeedScale":1})", R"("wadeSpeedScale":0.5})"}}, hut},
        {plant_layer, "moss", {{R"("seed":23)", R"("seed":24)"}}},
        {area, "green", {{R"("tags":["safe"])", R"("tags":[])"}}},
        {area,
         "green",
         {{R"("regions":[{"name":"green","shape":{"type":"rect","minX":0,"minZ":-16,"maxX":16,"maxZ":0},"tags":["safe"]},)",
           R"("regions":[)"},
          {R"("radius":4},"tags":[]}])",
           R"("radius":4},"tags":[]},{"name":"green","shape":{"type":"rect","minX":0,"minZ":-16,"maxX":16,"maxZ":0},"tags":["safe"]}])"}},
         {},
         2,
         {{square, 4}}},
        {placement, "post", {{R"("x":-2,"z":-2,)", R"("x":-2.5,"z":-2,)"}}, corner},
        {settings,
         "numericIdHighWaterMark",
         {{R"("numericId":"116")", R"("numericId":"118")"},
          {R"("numericIdHighWaterMark":"117")", R"("numericIdHighWaterMark":"118")"}},
         {},
         1,
         {{placement, 1}, {number, 2}}},
        {instance,
         "a",
         {{R"("id":"extra-furniture","kind":"item","x":2.5)", R"("id":"extra-furniture","kind":"item","x":2.25)"}},
         hut},
        {transform,
         "bath/lamp Light",
         {{R"("ownerId":"bath/lamp","transform":{"x":2.25)", R"("ownerId":"bath/lamp","transform":{"x":2.5)"}},
         hut},
        {attachment,
         "b/deck Light glow-light",
         {{R"("ownerLocalPose":{"x":0,"y":0)", R"("ownerLocalPose":{"x":0.25,"y":0)"}},
         hut},
        {light, "beacon", {{R"("radius":6)", R"("radius":7)"}}, hut},
        {marker, "hearth", {{R"("name":"Hearth")", R"("name":"Fire")"}}, hut, 1, {{place, 1}}},
        {spawn, "rat", {{R"("x":5.5,)", R"("x":5.75,)"}}, hut, 1, {{place, 1}}},
        {player_spawn, "gate", {{R"("z":-1.5,"yaw":0)", R"("z":-1.5,"yaw":1)"}}, hut},
        {roof,
         "post",
         {{R"("id":"bath/roof"}])", R"("id":"bath/roof"},{"scope":"World","kind":"Placement","id":"post"}])"}},
         corner,
         1,
         {{square, 1}}},
        {roof_link, "b/roof-link", {{R"("aboveY":3)", R"("aboveY":2.5)"}}, hut},
        {roof_group,
         "shared-huts",
         {{R"("rooms":[{"scope":"World","kind":"Record","id":"a/room"},)", R"("rooms":[)"}},
         hut},
        {storey, "village-storey", {{R"("name":"Village")", R"("name":"Town")"}}, square_place{0, 0}},
        {surface,
         "spare",
         {{R"({"id":"cave-floor","frame")",
           R"({"id":"spare","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},"role":"Ceiling","presencePolicy":"Native","semanticSha256":"9e7765bd7f00f7cda3f1410c3c4143f4e0339bcc98f80ef395eed0b4af2c2a4e"},{"id":"cave-floor","frame")"}},
         {},
         1,
         {{square, 2}}},
        {water, "bath/pool-water", {{R"("surfaceY":0.5)", R"("surfaceY":0.6)"}}, hut},
        {plant_mask, "added moss", {{R"("kind":"Solid")", R"("kind":"Door")"}}},
        {plant_owner,
         "post Placement World moss",
         {{R"("ownerSupports":[{"owner":{"scope":"World","kind":"Placement","id":"post"},"support":{"kind":"Surface","surfaceId":"ledge")",
           R"("ownerSupports":[{"owner":{"scope":"World","kind":"Placement","id":"post"},"support":{"kind":"Surface","surfaceId":"exterior")"}},
         corner},
        {plant_chunk, "moss 0,0", {{R"("density":"//)", R"("density":"/v)"}}},
        {patch, "cave-floor 0,0", {{R"("heights":"DP7//wz+)", R"("heights":"Df7//wz+)"}}},
        {record,
         "village-cave",
         {{R"("domainTags":[],"walls":[{"record":{"id":"village-cave-east")",
           R"("domainTags":["damp"],"walls":[{"record":{"id":"village-cave-east")"}},
         hut},
    };
    const auto files = files_of(yard());
    const auto models = models_of("yard");
    for (const auto& row : rows) {
        CAPTURE(row.name);
        folder_budget budget;
        const auto failure = refused(checked(with(row.changes), files, models, budget));
        CAPTURE(static_cast<int>(failure.reason.value_or(refusal_reason{})));
        CAPTURE(failure.kind.view());
        CAPTURE(failure.name.view());
        CHECK_FALSE(failure.source);
        CHECK(failure.kind.view() == check_kind_names.at(static_cast<std::size_t>(row.kind)));
        CHECK(failure.name.view() == row.name);
        CHECK(failure.square == row.square);
        CHECK(failure.report.of(row.kind).different == row.count);
        auto all = row.count;
        for (const auto& [kind, count] : row.also) {
            CAPTURE(static_cast<int>(kind));
            CHECK(failure.report.of(kind).different == count);
            all += count;
        }
        CHECK(failure.report.sum().different == all);
        CHECK(budget.used() == 0);
    }
}

TEST_CASE("a row of a list arrives with all its values, and each of them is compared") {
    using enum check_kind;
    constexpr text_change post{
        R"("y":0,"yaw":0,"scale":1,"tags":[],"numericId":"117")",
        R"("yaw":0.5,"scale":1.5,"tags":["old"],"displayName":"Post","supportBinding":{"kind":"Surface",)"
        R"("surfaceId":"ledge","referenceY":1,"searchBelow":2,"searchAbove":3},"numericId":"117")"};
    constexpr text_change rat{R"("z":-12,"enabled":true,"tags":[])", R"("z":-12,"enabled":false,"tags":["night"])"};
    constexpr text_change gate{R"("yaw":0,"enabled":true,"tags":[])", R"("yaw":1.5,"enabled":false,"tags":["north"])"};
    constexpr text_change moss{
        R"("excludeIndoors":false,"excludeSolidObjects":false,"doorClearance":0,"edgeFade":0)",
        R"("excludeIndoors":true,"excludeSolidObjects":true,"doorClearance":0.5,"edgeFade":0.25)"};
    const std::vector<text_change> full{post, rat, gate, moss};
    struct value {
        check_kind kind;
        std::string_view name;
        text_change change;
    };
    const std::array values{
        value{placement, "post", {R"("yaw":0.5,"scale":1.5)", R"("yaw":0.25,"scale":1.5)"}},
        value{placement, "post", {R"("scale":1.5,"tags":["old"])", R"("scale":1.25,"tags":["old"])"}},
        value{placement, "post", {R"("tags":["old"])", R"("tags":["old","new"])"}},
        value{placement, "post", {R"("displayName":"Post")", R"("displayName":"Pole")"}},
        value{placement, "post", {R"("referenceY":1,"searchBelow":2)", R"("referenceY":1.5,"searchBelow":2)"}},
        value{placement, "post", {R"("searchBelow":2)", R"("searchBelow":2.5)"}},
        value{placement, "post", {R"("searchAbove":3)", R"("searchAbove":3.5)"}},
        value{spawn, "rat", {R"("archetypeId":"rat")", R"("archetypeId":"owl")"}},
        value{spawn, "rat", {R"("enabled":false,"tags":["night"])", R"("enabled":true,"tags":["night"])"}},
        value{spawn, "rat", {R"("tags":["night"])", R"("tags":["day"])"}},
        value{player_spawn, "gate", {R"("yaw":1.5,)", R"("yaw":1.25,)"}},
        value{player_spawn, "gate", {R"("enabled":false,"tags":["north"])", R"("enabled":true,"tags":["north"])"}},
        value{player_spawn, "gate", {R"("tags":["north"])", R"("tags":[])"}},
        value{plant_layer, "moss", {R"("edgeFade":0.25)", R"("edgeFade":0.5)"}},
    };
    // The converter holds its own files against the map, so a value that it loses is refused here.
    const auto files = files_of(with(full));
    const auto models = models_of("yard");
    for (const auto& row : values) {
        CAPTURE(row.change.to);
        auto changes = full;
        changes.push_back(row.change);
        folder_budget budget;
        const auto failure = refused(checked(with(changes), files, models, budget));
        CHECK_FALSE(failure.source);
        CHECK(failure.report.of(row.kind).different == 1);
        CHECK(failure.kind.view() == check_kind_names.at(static_cast<std::size_t>(row.kind)));
        CHECK(failure.name.view() == row.name);
    }
}

TEST_CASE("an agreed difference covers nothing else about the same thing") {
    // The outline moved, so its anchor and its pin may differ, and a floor has no digest over the whole map any more.
    constexpr text_change pin{
        R"({"kind":"Record","ownerId":"b/door-bottom")",
        R"({"kind":"Record","ownerId":"beside-outline","transform":{"x":12.25,"y":0.5,"z":-3.125,)"
        R"("yawRadians":0.3709999918937683,"scale":1.2000000476837158},)"
        R"("sourceDigest":"19a450f9119bc800d5c3552b0e54186ea001857ddbb5be6ae0d7843dd70cb1d8"},)"
        R"({"kind":"Record","ownerId":"b/door-bottom")"};
    struct hidden {
        check_kind kind;
        std::string_view name;
        text_change change;
    };
    const std::array pinned{
        hidden{check_kind::surface, "ledge", {R"("upperOffsetUnits":300)", R"("upperOffsetUnits":290)"}},
        hidden{check_kind::transform,
               "beside-outline Record",
               {R"("ownerId":"beside-outline","transform":{"x":12.25)",
                R"("ownerId":"beside-outline","transform":{"x":12.5)"}},
        hidden{check_kind::transform,
               "beside-outline Record",
               {"19a450f9119bc800d5c3552b0e54186ea001857ddbb5be6ae0d7843dd70cb1d8",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}},
    };
    // A digest that did not fit before is carried over byte for byte.
    constexpr text_change stale{"19a450f9119bc800d5c3552b0e54186ea001857ddbb5be6ae0d7843dd70cb1d8",
                                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"};
    const std::array unpinned{
        hidden{check_kind::transform,
               "beside-outline Record",
               {stale.to, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}},
    };
    const std::array plain{
        hidden{check_kind::record,
               "beside-outline",
               {R"("slotCells":[60,61,124,125],"lower":{"kind":0,"surfaceId":"ledge")",
                R"("slotCells":[60,61,124],"lower":{"kind":0,"surfaceId":"ledge")"}},
    };
    const auto models = models_of("yard");
    const auto look = [&](const std::string& map, std::span<const hidden> rows) {
        const auto files = files_of(map);
        folder_budget budget;
        const auto same = checked(map, files, models, budget);
        REQUIRE(std::holds_alternative<check_report>(same));
        for (const auto& row : rows) {
            CAPTURE(row.name);
            const auto failure = refused(checked(changed(map, row.change), files, models, budget));
            CHECK(failure.kind.view() == check_kind_names.at(static_cast<std::size_t>(row.kind)));
            CHECK(failure.name.view() == row.name);
            const auto &now = failure.report.of(row.kind), &before = std::get<check_report>(same).of(row.kind);
            CHECK(now.different == 1);
            CHECK(now.equal + now.approved == before.equal + before.approved - 1);
        }
    };
    look(with({pin}), pinned);
    look(with({pin, stale}), unpinned);
    look(yard(), plain);
}

TEST_CASE("what a map resolves to differs in the things that a change reaches") {
    struct change {
        text_change text;
        std::vector<std::string> names;
    };
    const std::vector<change> rows{
        {{R"("x":-2,"z":-2,)", R"("x":-2.5,"z":-2,)"},
         {"object post Placement", "object post Placement pose", "seat post"}},
        {{R"("id":"crate","kind":"item","x":3,)", R"("id":"crate","kind":"item","x":3.25,)"},
         {"object crate Placement", "object crate Placement pose", "seat crate"}},
        {{R"("id":"hearth","name":"Hearth","position":{"x":3.25)",
          R"("id":"hearth","name":"Hearth","position":{"x":3)"},
         {"seat hearth Marker"}},
        {{R"("id":"beacon","owner":null,"position":{"x":30)", R"("id":"beacon","owner":null,"position":{"x":31)"},
         {"seat beacon Light"}},
        {{R"("surfaceY":0.5)", R"("surfaceY":0.6)"}, {"seat bath/pool-water WaterBody"}},
        {{R"("aboveY":3)", R"("aboveY":2.5)"}, {"roofPlan b/roof-link RoofLink"}},
        {{R"("rooms":[{"scope":"World","kind":"Record","id":"a/room"},)", R"("rooms":[)"},
         {"roofPlan shared-huts RoofGroup"}},
        {{R"("upperOffsetUnits":300)", R"("upperOffsetUnits":290)"}, {"floor ledge"}},
        {{R"("ownerId":"b/room-portal","transform":{"x":12.25)", R"("ownerId":"b/room-portal","transform":{"x":12.5)"},
         {"floor b/room-portal Record", "object b/room-portal Record pose"}},
        {{R"("ownerId":"b/lower","transform":{"x":12.25)", R"("ownerId":"b/lower","transform":{"x":12.5)"},
         {"object b/lower Storey pose"}},
        {{R"("presence":"BwAAAAAAAAA=")", R"("presence":"AwAAAAAAAAA=")"}, {"paint exterior"}},
    };
    const resolved_map original(yard());
    for (const auto& row : rows) {
        CAPTURE(row.text.to);
        CHECK(resolved_map(with({row.text})).beside(original) == row.names);
    }
}

namespace {

/// Changes a file and lets every page up to the start page name it as a save would.
void edit(std::vector<written_file>& files, const folder_file& name, const text_change& change) {
    const auto file = std::ranges::find(files, name, &written_file::name);
    REQUIRE(file != files.end());
    const auto before = reference(file->text);
    file->text = changed(std::move(file->text), change);
    if (name.kind == folder_kind::world)
        return;
    const auto after = reference(file->text);
    const bool of_square = name.kind == folder_kind::things || name.kind == folder_kind::ground;
    const folder_file region{folder_kind::region, of_square ? region_of(name.place) : name.place};
    edit(files, of_square || name.kind == folder_kind::plants ? region : folder_file{folder_kind::world},
         {before, after});
}

} // namespace

TEST_CASE("a row in another square and a page that says something else are named") {
    constexpr folder_file post_square{folder_kind::things, {-1, -1}}, hut_square{folder_kind::things, {0, -1}};
    constexpr folder_file ids{folder_kind::ids}, numbers{folder_kind::numbers}, settings{folder_kind::settings};
    constexpr folder_file places{folder_kind::places, {0, -1}};
    struct edited {
        std::string_view kind;
        std::string_view name;
        std::vector<std::pair<folder_file, text_change>> changes;
    };
    const auto files = files_of(yard());
    const std::string_view post_rows = std::ranges::find(files, post_square, &written_file::name)->text;
    const auto mask_at = post_rows.find(R"({"plantMask")");
    REQUIRE(mask_at != std::string_view::npos);
    const auto mask = post_rows.substr(mask_at, post_rows.find(R"({"end")") - mask_at);
    const auto with_mask = std::string(mask) + R"({"end":true})";
    // Both areas would have the same place among the others, and a reader that keeps the first one sees nothing.
    constexpr std::string_view green = R"("maxX":16,"maxZ":0},"tags":["safe"]}})";
    const auto two_areas = std::string(green) + "\n\n" +
                           R"({"area":{"order":1,"name":"extra","shape":{"type":"disc","centerX":2,"centerZ":-20,)"
                           R"("radius":1},"tags":[]}})";
    const std::vector<edited> rows{
        {"square", "added plantMask moss", {{post_square, {mask, ""}}, {hut_square, {R"({"end":true})", with_mask}}}},
        {"square", "extra area 1", {{hut_square, {green, two_areas}}}},
        {"plantLayer", "moss raster", {{settings, {R"("firstX": 0)", R"("firstX": 1)"}}}},
        {"id", "a/deck placement", {{ids, {R"(["a/deck","placement",0,-1])", R"(["a/deck","placement",0,0])"}}}},
        {"id",
         "a/deck placement",
         {{ids, {R"(["a/deck","placement",0,-1])", R"(["a/deck","placement",0,-1,"kept"])"}}}},
        {"id", "a light", {{ids, {R"(["a","instance",0,-1])", "[\"a\",\"instance\",0,-1]\n[\"a\",\"light\",0,-1]"}}}},
        {"number", "post 117", {{numbers, {R"("post",-1,-1])", R"("post",-1,0])"}}}},
        {"number", "post 117", {{numbers, {R"("placement","post")", R"("light","post")"}}}},
        {"place", "hearth marker", {{places, {R"(true,3.25,0,-4,)", R"(true,3.5,0,-4,)"}}}},
        {"place", "hearth marker", {{places, {R"("Hearth","landmark")", R"("Hearth","entrance")"}}}},
        {"place", "gate playerSpawn", {{places, {R"("gate","","",null,true)", R"("gate","","",null,false)"}}}},
    };
    const auto models = models_of("yard");
    for (const auto& row : rows) {
        CAPTURE(row.name);
        auto damaged = files;
        for (const auto& [file, change] : row.changes)
            edit(damaged, file, change);
        folder_budget budget;
        const auto failure = refused(checked(yard(), damaged, models, budget));
        CHECK_FALSE(failure.source);
        CHECK(failure.kind.view() == row.kind);
        CHECK(failure.name.view() == row.name);
    }
}

TEST_CASE("a finished folder that does not open as a whole is refused with the file") {
    struct damage {
        folder_fault fault;
        std::string_view file;
        void (*change)(std::vector<written_file>& files);
    };
    const std::array rows{
        damage{folder_fault::missing, "world.jsonl",
               [](std::vector<written_file>& files) { files.erase(first_of(files, folder_kind::world)); }},
        damage{folder_fault::missing, "pieces/s_-1_-1.things.jsonl",
               [](std::vector<written_file>& files) { files.erase(first_of(files, folder_kind::things)); }},
        damage{folder_fault::wrong_length, "pieces/s_0_-4.ground.jsonl",
               [](std::vector<written_file>& files) { first_of(files, folder_kind::ground)->text.push_back('\n'); }},
        damage{folder_fault::wrong_hash, "map.json",
               [](std::vector<written_file>& files) { first_of(files, folder_kind::settings)->text.back() = ' '; }},
        damage{folder_fault::other_owner, "pieces/s_9_9.things.jsonl",
               [](std::vector<written_file>& files) {
                   auto lost = *first_of(files, folder_kind::things);
                   lost.name.place = {9, 9};
                   files.push_back(std::move(lost));
               }},
    };
    const auto files = files_of(yard());
    const auto models = models_of("yard");
    for (const auto& row : rows) {
        CAPTURE(row.file);
        auto damaged = files;
        row.change(damaged);
        folder_budget budget;
        const auto failure = refused(checked(yard(), damaged, models, budget));
        CHECK_FALSE(failure.source);
        CHECK(failure.kind.view() == "file");
        CHECK(failure.name.view() == row.file);
        CHECK(failure.file.value_or(folder_failure{}).fault == row.fault);
        CHECK(budget.used() == 0);
    }
}

TEST_CASE("a map that format 9 does not open is no source and gives its reason") {
    constexpr text_change off_the_floor{R"("supportBinding":{"kind":"Space","spaceId":"a/room")",
                                        R"("supportBinding":{"kind":"Space","spaceId":"bath/pool")"};
    folder_budget budget;
    const auto failure = refused(checked(with({off_the_floor}), files_of(yard()), models_of("yard"), budget));
    CHECK(failure.source);
    CHECK(failure.name.view() == "crate");
    CHECK(failure.reason == refusal_reason::support_unresolved);
    REQUIRE(failure.cause != nullptr);
    CHECK(failure.cause->reason == refusal_reason::support_unresolved);
    CHECK(failure.report.sum() == check_count{});
}

TEST_SUITE_END();
