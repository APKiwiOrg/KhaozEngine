#include "worlddata/map/prefab_input.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <fstream>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::prefab_wire;

struct budget_field {
    std::string_view name;
    std::int64_t limits::* field;
};

constexpr std::array fields{
    budget_field{"instances", &limits::instances},   budget_field{"children", &limits::children},
    budget_field{"references", &limits::references}, budget_field{"patches", &limits::patches},
    budget_field{"records", &limits::records},       budget_field{"geometry", &limits::geometry},
    budget_field{"entries", &limits::entries},       budget_field{"overrides", &limits::overrides},
    budget_field{"transfers", &limits::transfers},   budget_field{"payload", &limits::payload_bytes},
};

} // namespace

TEST_CASE("prefab capacity admits each boundary and reports its first excess" *
          doctest::test_suite("map_prefab_blocks")) {
    std::ifstream fixture("fixtures/map/prefab-capacity.tsv");
    REQUIRE(fixture.is_open());
    std::size_t cases = 0;
    for (std::string line; std::getline(fixture, line);) {
        std::array<std::string, 6> row;
        std::istringstream cells(line);
        for (auto& cell : row)
            REQUIRE(static_cast<bool>(std::getline(cells, cell, '\t')));
        const auto& [name, maximum, budget, path, exact, excess] = row;
        CAPTURE(budget);
        const auto found = std::ranges::find(fields, name, &budget_field::name);
        REQUIRE(found != fields.end());
        const auto limit = std::stoll(maximum);
        limits bounds;
        bounds.*found->field = limit;
        CHECK_NOTHROW(preflight(json_value::document(exact), bounds));
        try {
            preflight(json_value::document(excess), bounds);
            FAIL_CHECK("the excess was accepted");
        } catch (const refusal_error& error) {
            const auto& detail = error.detail;
            CHECK(detail.reason == refusal_reason::work_capacity_exceeded);
            CHECK(detail.budget().view() == budget);
            CHECK(detail.field_path().view() == path);
            CHECK(detail.limit() == limit);
            CHECK((name == "payload" ? detail.actual_byte_count() : detail.actual_count()) == limit + 1);
            CHECK(detail.operation().view() == "MapPrefabCapacity");
        }
        ++cases;
    }
    CHECK(cases > 0);
}

TEST_CASE("production prefab capacity ceilings match the managed reference" *
          doctest::test_suite("map_prefab_blocks")) {
    std::ifstream fixture("fixtures/map/prefab-production-limits.tsv");
    REQUIRE(fixture.is_open());
    constexpr limits actual;
    for (const auto& field : fields) {
        std::int64_t expected{};
        REQUIRE(static_cast<bool>(fixture >> expected));
        CAPTURE(field.name);
        CHECK(actual.*field.field == expected);
    }
    std::string extra;
    CHECK_FALSE(static_cast<bool>(fixture >> extra));
}
