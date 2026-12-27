#include "counted_allocations.hpp"
#include "map_foliage_cases.hpp"

#include "worlddata/map/foliage.hpp"
#include "worlddata/map/map_root.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

std::string rich(bool stored) {
    const auto input = map_foliage_cases::load();
    const auto recipe = std::ranges::find(input.recipes, "valid", &map_foliage_cases::recipe::name);
    REQUIRE(recipe != input.recipes.end());
    return map_foliage_cases::make(input, *recipe, 0, stored);
}

void check_peak(std::string_view text, bool stored, bool accepted) {
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    std::optional<refusal_reason> failure;
    try {
        (void)foliage::read(json_value::document(text), stored);
    } catch (const surface_detail::surface_refusal_error& error) {
        failure = error.detail.reason;
    }
    const auto peak = counted::peak_bytes() - baseline;
    CHECK(failure.has_value() != accepted);
    if (!accepted)
        CHECK(failure == refusal_reason::schema_object_required);
    CHECK(counted::live_bytes() == baseline);
    CHECK(static_cast<std::size_t>(peak) <= 64 * text.size() + 32'768);
}

} // namespace

TEST_SUITE_BEGIN("map_foliage_allocations");

TEST_CASE("foliage record storage is bounded even when chunk arrays contain no density") {
    check_peak(rich(false), false, true);
    check_peak(rich(true), true, true);

    const auto input = map_foliage_cases::load();
    std::string text = input.layer;
    std::string chunks = "[0";
    for (std::int32_t count = 1; count < foliage::max_chunks; ++count)
        chunks += ",0";
    chunks += ']';
    text.replace(text.find("@CHUNKS@"), std::string_view("@CHUNKS@").size(), chunks);
    text.replace(text.find("@WEIGHT@"), std::string_view("@WEIGHT@").size(), "1");
    text.replace(text.find("@SEED@"), std::string_view("@SEED@").size(), "0");
    text.replace(text.find("@SUPPORT@"), std::string_view("@SUPPORT@").size(),
                 R"({"kind":"Surface","surfaceId":"ground"})");
    check_peak(R"({"payloadVersion":1,"layers":[)" + text + "]}", false, false);
}

TEST_CASE("each foliage allocation failure leaves the root unpublished and frees its memory") {
    for (bool stored : {false, true}) {
        const auto input = map_foliage_cases::whole_root(rich(stored), stored);
        const root_options options{stored ? root_form::manifest : root_form::document, {}};
        REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read_map_root(input, options)));
        for (std::size_t allowed = 0;; ++allowed) {
            REQUIRE(allowed < 10'000);
            CAPTURE(stored);
            CAPTURE(allowed);
            const auto before = counted::live_allocations();
            bool refused = false;
            counted::fail_allocation_after(allowed);
            {
                const auto result = read_map_root(input, options);
                if (const auto* error = std::get_if<refusal>(&result))
                    refused = error->reason == refusal_reason::out_of_memory;
            }
            const bool failed = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            CHECK(counted::live_allocations() == before);
            REQUIRE(refused == failed);
            if (!failed)
                break;
        }
    }
}

TEST_SUITE_END();
