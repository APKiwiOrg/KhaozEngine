#include "map_leased_ground.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/composed_source.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <array>
#include <ostream>

namespace {

using namespace map_prefab_inventory_trace;

struct record_column {
    std::vector<std::string> ids;
    std::vector<topology_record> records;
    std::array<std::int32_t, 4> heights{};
    std::array<surface_cell, 1> cells{};
    std::array<std::uint64_t, 1> presence{1};
    surface_patch patch;

    record_column(std::string_view id, std::size_t count) : patch(build(id, count)) {}

    surface_patch build(std::string_view id, std::size_t count) {
        ids.reserve(count);
        records.reserve(count);
        for (std::size_t i = 0; i < count; ++i)
            records.push_back({ids.emplace_back(std::string(id) + "-" + std::to_string(i)),
                               space_record{space_kind::cave, {}, {}, {}, {}, {}, {}}});
        return patch_storage::retain_view({{id, 0, 0}, {0, 0, 1, 1}, heights, cells, presence, {}, {}, records});
    }
};

struct window_records {
    static constexpr std::string_view digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    static constexpr auto floor = static_cast<std::uint8_t>(surface_role::support_floor);
    static constexpr auto policy = static_cast<std::uint8_t>(presence_policy::native);
    const std::array<effective_surface, 2> surfaces{
        effective_surface{{"ledger-a", imported_metre_centimetre, floor, policy, 0}, {}, {}, {}, digest},
        effective_surface{{"ledger-b", imported_metre_centimetre, floor, policy, 0}, {}, {}, {}, digest}};
    record_column first{"ledger-a", 768};
    record_column second;
    const std::array<effective_patch_input, 2> patches;

    explicit window_records(bool over)
        : second("ledger-b", over ? 769 : 768), patches{{{&first.patch, digest}, {&second.patch, digest}}} {}

    effective_source_input input() const { return {surfaces, patches, {}, digest}; }
};

std::unique_ptr<acquisition_source> session(effective_session_result result) {
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(result));
    return std::get<std::unique_ptr<acquisition_source>>(std::move(result));
}

void record_refusal(const refusal& detail) {
    CHECK(detail.reason == refusal_reason::work_capacity_exceeded);
    CHECK(detail.budget().view() == "MaxWindowRecords");
    CHECK(detail.actual_count() == 1537);
    CHECK(detail.limit() == 1536);
}

template <typename Source> void check_served_records(const Source& source, const space_scope& scope, bool over) {
    const auto read = session(source.open(scope));
    constexpr patch_key_view first{"ledger-a", 0, 0};
    constexpr patch_key_view second{"ledger-b", 0, 0};
    const auto single = session(source.open(scope));
    REQUIRE(std::holds_alternative<patch_answer>(single->read(second).value));
    for (int attempt = 0; attempt < 2; ++attempt)
        REQUIRE(std::holds_alternative<patch_answer>(read->read(first).value));
    for (int attempt = 0; attempt < 2; ++attempt) {
        const auto observed = read->read(second).value;
        if (over) {
            REQUIRE(std::holds_alternative<refusal>(observed));
            record_refusal(std::get<refusal>(observed));
        } else {
            CHECK(std::holds_alternative<patch_answer>(observed));
        }
    }

    const auto discovery = session(source.open(scope));
    const auto requested = discovery->find().value;
    REQUIRE(std::holds_alternative<acquisition_discovery>(requested));
    const auto& found = std::get<acquisition_discovery>(requested).found;
    if (over) {
        CHECK(found.status == find_status::capacity_exceeded);
        REQUIRE(found.capacity);
        record_refusal(filled(found.capacity));
    } else {
        CHECK(found.status == find_status::complete);
    }
}

} // namespace

TEST_CASE("effective and composed sources charge carried records once per served patch" *
          doctest::test_suite("map_effective")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/rooms/whole.json"));
    constexpr std::array roles{surface_role::support_floor};
    space_scope scope{};
    scope.minimum = {-1, -1};
    scope.maximum = {1, 1};
    scope.roles = roles;
    scope.limits.record_reads = 1;
    for (const bool over : {false, true}) {
        CAPTURE(over);
        const auto owner = std::make_shared<const window_records>(over);
        const auto effective = effective_source::build(owner->input(), owner);
        REQUIRE(std::holds_alternative<effective_source>(effective));
        check_served_records(std::get<effective_source>(effective), scope, over);
        const auto composed =
            map_leased_ground::composed(map->lease(), owner->input(), owner, std::span<const std::size_t>{});
        REQUIRE(std::holds_alternative<composed_source>(composed));
        check_served_records(std::get<composed_source>(composed), scope, over);
    }
}
