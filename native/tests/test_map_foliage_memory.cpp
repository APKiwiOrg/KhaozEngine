#include "counted_allocations.hpp"
#include "map_foliage_cases.hpp"

#include "worlddata/map/foliage.hpp"
#include "worlddata/map/map_root.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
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

// Each list entry owns at least two source bytes. Reserves and vector growth take at most 96N,
// text 80N, validation and pack indexes 32N, and growing decoded density 8N.
constexpr std::size_t bytes_per_input_byte = 216;
constexpr std::size_t fixed_bytes = 64 * 1024;

static_assert(sizeof(foliage::stored_chunk) + sizeof(foliage::chunk) + sizeof(foliage::coord) +
                  sizeof(std::string_view) <=
              128);
static_assert(sizeof(foliage::mask) <= 128 && sizeof(foliage::owner_support) <= 128 &&
              sizeof(foliage::compatibility_ordinal) <= 128 && sizeof(foliage::pack) <= 128);
static_assert(sizeof(foliage::layer) <= 512);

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
    } catch (const refusal_error& error) {
        failure = error.detail.reason;
    }
    const auto peak = counted::peak_bytes() - baseline;
    CHECK(failure.has_value() != accepted);
    if (!accepted)
        CHECK(failure == refusal_reason::schema_object_required);
    CHECK(counted::live_bytes() == baseline);
    CHECK(static_cast<std::size_t>(peak) <= bytes_per_input_byte * text.size() + fixed_bytes);
}

} // namespace

TEST_SUITE_BEGIN("map_foliage_allocations");

TEST_CASE("foliage decode memory is bounded on complete and deceptively short records") {
    check_peak(rich(false), false, true);
    check_peak(rich(true), true, true);

    const auto input = map_foliage_cases::load();
    struct empty_rows {
        std::string_view member;
        bool stored;
        std::size_t count;
    };
    constexpr std::array cases{
        empty_rows{"chunks", false, foliage::max_chunks},
        empty_rows{"chunks", true, foliage::max_chunks},
        empty_rows{"packs", true, foliage::max_document_chunks},
        empty_rows{"compatibilityOrdinals", false, 65'536},
        empty_rows{"exceptionMasks", false, foliage::max_masks},
        empty_rows{"ownerSupports", false, foliage::max_owners},
    };
    for (const auto& row : cases) {
        CAPTURE(row.member);
        const map_foliage_cases::recipe recipe{
            "tiny rows", "", 1, {"@COUNT@", std::string(row.member), std::to_string(row.count)}};
        check_peak(map_foliage_cases::make(input, recipe, 0, row.stored), row.stored, false);
    }

    std::string value(R"("id":"a\u0020)");
    value.append(65'536, 'x').push_back('"');
    const map_foliage_cases::recipe long_name{"retained escaped text", "", 1, {R"("id":"@L0@")", value}};
    check_peak(map_foliage_cases::make(input, long_name, 0, false), false, true);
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
