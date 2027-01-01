#include "failing_allocations.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_convert_rows.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_settings.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

namespace counted = khaoz::test;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::optional<convert_fault> fault_of(const convert_answer& answer) {
    const auto* failure = std::get_if<convert_failure>(&answer);
    return failure == nullptr ? std::nullopt : std::optional(failure->fault);
}

constexpr std::ptrdiff_t small_text = 4096;

} // namespace

TEST_SUITE_BEGIN("map_folder_convert_allocations");

TEST_CASE("conversion accounts for the complete temporary and returned products") {
    const auto opened = open_map::from_folder("fixtures/map/maps/yard/tiled");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto models = models_of("yard");
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    // An open map keeps a small block for each tile and patch that was read once.
    folder_budget warm;
    REQUIRE_FALSE(fault_of(convert_folder(map, models, warm)).has_value());
    folder_budget full;
    const auto live = counted::live_bytes();
    counted::reset_peak_bytes();
    {
        const auto result = convert_folder(map, models, full);
        REQUIRE_FALSE(fault_of(result).has_value());
        CHECK(counted::peak_bytes() - live <= static_cast<std::ptrdiff_t>(full.peak()) + small_text);
        const auto kept = static_cast<std::ptrdiff_t>(full.used());
        CHECK(counted::live_bytes() - live <= kept + small_text);
        CHECK(counted::live_bytes() - live >= kept - small_text);
    }
    CHECK(counted::live_bytes() == live);

    folder_budget limited(full.peak() - 1);
    CHECK(fault_of(convert_folder(map, models, limited)) == convert_fault::over_budget);
    CHECK(limited.used() == 0);
    CHECK(counted::live_bytes() == live);
}

TEST_CASE("conversion reports each failed allocation and keeps no product") {
    const auto river = canonical_line(read_bytes("fixtures/map/maps/river/whole.json"));
    const auto map = R"({"formatVersion":9,"id":"conversion-allocation-control",)"
                     R"("bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"supportRecipe":"AuthoredBindingsV2",)"
                     R"("spawns":[{"id":"rat-spawn-on-western-edge","archetypeId":"rat","x":1,"z":2,"enabled":true,)"
                     R"("tags":[]}],"numericIdHighWaterMark":"0","nativeAssets":)" +
                     std::string(value_of(river, "nativeAssets")) + "}";
    const auto opened = open_map::from_memory(map);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto models = models_of("river");
    const auto& source = *std::get<std::unique_ptr<open_map>>(opened);
    folder_budget warm;
    REQUIRE_FALSE(fault_of(convert_folder(source, models, warm)).has_value());
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto before = counted::live_bytes();
                                      folder_budget budget;
                                      const auto result = convert_folder(source, models, budget);
                                      const auto fault = fault_of(result);
                                      if (fault && fault != convert_fault::out_of_memory) {
                                          counted::cancel_allocation_failure();
                                          const auto& failure = std::get<convert_failure>(result);
                                          CAPTURE(static_cast<int>(*fault));
                                          CAPTURE(failure.kind.view());
                                          CAPTURE(failure.name());
                                          CAPTURE(static_cast<int>(failure.reason.value_or(refusal_reason{})));
                                          FAIL("conversion changed the answer for a failed allocation");
                                      }
                                      const auto remaining = budget.used();
                                      const auto live_change = counted::live_bytes() - before;
                                      if (fault && (remaining != 0 || live_change != 0)) {
                                          counted::cancel_allocation_failure();
                                          CAPTURE(remaining);
                                          CAPTURE(live_change);
                                          FAIL("conversion kept memory after a failed allocation");
                                      }
                                      return fault.has_value();
                                  });
}

TEST_CASE("retained routed rows have their allocator debit") {
    std::string text = R"({"formatVersion":9,"id":"routes","spawns":[)";
    for (std::int32_t index = 0; index < 128; ++index) {
        if (index != 0)
            text.append(",");
        text.append(R"({"id":"spawn-)")
            .append(std::to_string(index))
            .append(R"(","archetypeId":"rat","x":)")
            .append(std::to_string(index))
            .append(R"(,"z":0,"enabled":true,"tags":[]})");
    }
    text.append("]}");
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
    const auto& root = *lease.picture().root;
    const auto lists = read_map_document_lists(root);
    REQUIRE(std::holds_alternative<map_tile_lists>(lists));
    const khaoz::fp::FpScope scope;
    folder_budget budget;
    conversion::rows retained(scope, budget, root);
    const auto live = counted::live_bytes();
    const auto charged = budget.used();
    retained.route_tiles(std::get<map_tile_lists>(lists));
    CHECK(counted::live_bytes() - live <= static_cast<std::ptrdiff_t>(budget.used() - charged));
}

TEST_CASE("settings indentation measures the exact written bytes before reserving them") {
    for (const std::string_view line : {
             R"({})",
             R"({"id":"map","bounds":{"minX":0,"minZ":0},"surfaces":[]})",
             R"({"water":{"media":[{"key":"clear","kind":"Water"}]},"quoted":"a\u0022b"})",
         }) {
        const auto expected = indented_form(line);
        folder_budget exact(expected.size() + 1);
        CHECK(indented_form(line, exact) == expected);
        CHECK(exact.used() == expected.size() + 1);
        folder_budget one_short(expected.size());
        const auto failure = folder_guarded(folder_file{folder_kind::settings}, [&]() -> folder_answer<std::string> {
            return indented_form(line, one_short);
        });
        const auto* refused = std::get_if<folder_failure>(&failure);
        REQUIRE(refused != nullptr);
        CHECK(refused->fault == folder_fault::over_budget);
        CHECK(one_short.used() == 0);
    }
    const auto settings_limit = folder_limit(folder_kind::settings);
    constexpr std::size_t added_by_indent_and_id = 15;
    const auto payload = static_cast<std::size_t>(settings_limit) - added_by_indent_and_id + 1;
    const auto above = std::string(R"({"id":")") + std::string(payload, 'a') + R"("})";
    folder_budget nothing(0);
    const auto failure = folder_guarded(folder_file{folder_kind::settings},
                                        [&]() -> folder_answer<std::string> { return indented_form(above, nothing); });
    const auto* refused = std::get_if<folder_failure>(&failure);
    REQUIRE(refused != nullptr);
    CHECK(refused->fault == folder_fault::over_limit);
    CHECK(refused->found_bytes == settings_limit + 1);
    CHECK(nothing.used() == 0);
}

TEST_SUITE_END();
