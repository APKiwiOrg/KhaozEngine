#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_water_cases.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/water_block.hpp"
#include "worlddata/map/water_occupied_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <new>
#include <optional>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

static_assert(sizeof(water_body) <= 160);
static_assert(sizeof(water_medium) <= 160);
static_assert(sizeof(water_ring) <= 160);
static_assert(sizeof(water_rect) <= 160);
static_assert(sizeof(lattice_address) <= 160);
static_assert(sizeof(record_ref) <= 160);
static_assert(sizeof(std::string) <= 32);

// On the supported Release libraries, row arrays charge 160N (one byte per element), list nodes
// and array cookies 64N (per opening '['), and tree nodes 96N (per distinct text token).
// Retained strings charge 17N: raw token bytes plus at most 32 bytes of capacity rounding per
// pair of quotes. Decoding and an unknown-member path can overlap at most two raw-length strings
// and old and new string buffers, within 16N. The six list sentinels, block objects and fixed
// path prefixes and 20-digit indices fit in 32 KiB. This bound covers reading, before the writer.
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

std::string nested_water() {
    constexpr std::string_view domain = R"({"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
        "heightUnitMetres":{"numerator":1,"denominator":2},"rowDirection":"NegativeZ","datum":"WorldY0"},
        "rects":[{"minX":"0","minZ":"0","maxX":"1","maxZ":"1"}],
        "rings":[{"vertices":[{"x":"0","z":"0","d":1},{"x":"1","z":"0","d":1},{"x":"0","z":"1","d":1}]}]})";
    std::string text(R"({"media":[],"bodies":[)");
    for (std::size_t index = 0; index < 256; ++index) {
        if (index != 0)
            text.push_back(',');
        const auto suffix = std::to_string(index);
        constexpr std::string_view escaped = R"(\u00e9\u03b1\u4e00\ud83d\ude00\u0061\u0062\u0063\u0064)";
        text.append(R"({"id":"body-)").append(escaped).append(suffix);
        text.append(R"(","surfaceY":2.5,"medium":"m","renderMaterial":"material-)").append(escaped).append(suffix);
        text.append(R"(","displayName":"label-)").append(escaped).append(suffix);
        text.append(R"(","covers":[{"id":"cover-)").append(escaped).append(suffix);
        text.append(R"(","anchor":{"surfaceId":"surface-)").append(escaped).append(suffix);
        text.append(R"(","slotX":"0","slotZ":"0"}}],"domain":)").append(domain).push_back('}');
    }
    text.append("]}");
    return text;
}

void check_peak(std::string_view text, std::optional<refusal_reason> expected) {
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    std::optional<refusal_reason> failed;
    try {
        (void)read_water(json_value::document(text), "$.water");
    } catch (const refusal_error& error) {
        failed = error.detail.reason;
    }
    const auto peak = counted::peak_bytes() - baseline;
    const auto live = counted::live_bytes();
    CHECK(failed == expected);
    CHECK(static_cast<std::size_t>(peak) <= heap_multiple * text.size() + heap_fixed);
    CHECK(live == baseline);
}

struct ring_input {
    std::int64_t quarter;
    std::int64_t denominator;
    std::int64_t offset;
};

std::vector<wide_xz> rotated_ring(ring_input input) {
    const auto [quarter, denominator, offset] = input;
    std::vector<wide_xz> ring;
    ring.reserve(static_cast<std::size_t>(4 * quarter));
    auto x = offset;
    auto z = offset;
    for (int turn = 0; turn < 4; ++turn) {
        for (std::int64_t i = 0; i < quarter; ++i) {
            exact_value first, second;
            REQUIRE(exact_value::make(x, denominator, first) == exact_status::ok);
            REQUIRE(exact_value::make(z, denominator, second) == exact_status::ok);
            ring.push_back(wide_xz::from({first, second}));
            const auto dx = 300'001 * (quarter - i);
            const auto dz = 300'001 * (i + 1);
            const std::array delta_x{dx, -dz, -dx, dz};
            const std::array delta_z{dz, dx, -dz, -dx};
            x += delta_x[static_cast<std::size_t>(turn)];
            z += delta_z[static_cast<std::size_t>(turn)];
        }
    }
    return ring;
}

std::ptrdiff_t occupied_clip_peak(std::int64_t quarter, scene_acquisition_admission::workspace* work = nullptr) {
    exact_value one, two;
    REQUIRE(exact_value::make(1, 1, one) == exact_status::ok);
    REQUIRE(exact_value::make(2, 1, two) == exact_status::ok);
    const water_occupied_part parent{
        "floor", {{}, exact_value{}}, {{}, two}, rotated_ring({quarter, 1'073'741'789, 0}), {}, {}};
    const auto child = rotated_ring({quarter, 1'073'741'783, quarter * 100'000});
    const water_room_volume room{"room", {"floor", {}}, {{}, exact_value{}}, {{}, one}, child};
    auto& memory = *std::pmr::new_delete_resource();
    water_exact_storage held(memory, work);
    const space_refinement_limits limits;
    water_occupied_collector output(held, limits, work);
    water_pair_budget pairs;
    const auto before = counted::live_bytes();
    counted::reset_peak_bytes();
    intersect_water_room(output, parent, room, pairs);
    const auto peak = counted::peak_bytes() - before;
    REQUIRE_FALSE(output.parts().empty());
    if (work) {
        const auto debit = work->bytes() + output.workspace()->bytes();
        CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(debit));
    }
    return peak;
}

} // namespace

TEST_SUITE_BEGIN("map_water_allocations");

TEST_CASE("room clipping releases wide limbs between half planes") {
    const auto small = occupied_clip_peak(16);
    const auto large = occupied_clip_peak(32);
    CHECK(small > 0);
    CHECK(large <= 3 * small);

    scene_acquisition_admission admission(scene_acquisition_limits{});
    {
        auto work = admission.begin();
        static_cast<void>(occupied_clip_peak(16, &work));
    }
    CHECK(admission.counts().transient_bytes == 0);
}

TEST_CASE("water preflights every allocation and stays within a linear live heap bound") {
    constexpr std::size_t count = 16'384;
    const auto zeros = repeated("0", count);
    check_peak(std::string(R"({"media":)").append(zeros).append(R"(,"bodies":[]})"),
               refusal_reason::schema_object_required);
    check_peak(std::string(R"({"media":[],"bodies":)").append(zeros).append("}"),
               refusal_reason::schema_object_required);
    const auto media = repeated(R"({"key":"shared","kind":"Water","wadeSpeedScale":1})", count);
    check_peak(std::string(R"({"media":)").append(media).append(R"(,"bodies":[]})"), std::nullopt);
    check_peak(nested_water(), std::nullopt);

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
