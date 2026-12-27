#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_water_cases.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/water_block.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <memory>
#include <new>
#include <optional>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

static_assert(sizeof(water_body) <= 160);
static_assert(sizeof(water_medium) <= 160);
static_assert(sizeof(water_ring) <= 160);
static_assert(sizeof(water_rect) <= 160);
static_assert(sizeof(lattice_address) <= 160);
static_assert(sizeof(record_ref) <= 160);

// Each reserved row consumes a distinct token byte. Nonempty list nodes and interned strings each
// consume a distinct input token. Transient string copies, paths and sort pointers fit in the remainder.
constexpr std::size_t heap_multiple = 384;
constexpr std::size_t heap_fixed = 32'768;

std::string repeated(std::string_view row, std::size_t count) {
    std::string result("[");
    for (std::size_t index = 0; index < count; ++index) {
        if (index != 0)
            result += ',';
        result += row;
    }
    result += ']';
    return result;
}

void check_peak(std::string_view text, std::optional<refusal_reason> expected) {
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    std::optional<refusal_reason> failed;
    try {
        const auto block = read_water(json_value::document(text), "$.water");
        CHECK(block != nullptr);
    } catch (const refusal_error& error) {
        failed = error.detail.reason;
    }
    CHECK(failed == expected);
    CHECK(counted::peak_bytes() - baseline <= heap_multiple * text.size() + heap_fixed);
    CHECK(counted::live_bytes() == baseline);
}

} // namespace

TEST_SUITE_BEGIN("map_water_allocations");

TEST_CASE("water preflights every allocation and stays within a linear live heap bound") {
    constexpr std::size_t count = 16'384;
    const auto zeros = repeated("0", count);
    check_peak(std::string(R"({"media":)").append(zeros).append(R"(,"bodies":[]})"),
               refusal_reason::schema_object_required);
    check_peak(std::string(R"({"media":[],"bodies":)").append(zeros).append("}"),
               refusal_reason::schema_object_required);
    const auto media = repeated(R"({"key":"shared","kind":"Water","wadeSpeedScale":1})", count);
    check_peak(std::string(R"({"media":)").append(media).append(R"(,"bodies":[]})"), std::nullopt);

    const auto bytes = map_water_cases::input("valid", 3);
    bool clean = true;
    bool complete = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const bool reported = [&] {
                                          const auto result = read_map_root(bytes);
                                          if (const auto* error = std::get_if<refusal>(&result))
                                              return error->reason == refusal_reason::out_of_memory;
                                          complete &=
                                              std::get<std::shared_ptr<const map_root>>(result)->water() != nullptr;
                                          return false;
                                      }();
                                      clean &= counted::live_bytes() == baseline;
                                      return reported;
                                  });
    CHECK(complete);
    CHECK(clean);
}

TEST_SUITE_END();
