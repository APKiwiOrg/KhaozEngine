#include "map_terrain_admission.hpp"
#include "worlddata/map/terrain_partition.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <memory_resource>
#include <new>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {
namespace map = khaoz::worlddata::map;

map::exact_value exact(std::int64_t numerator, std::int64_t denominator) {
    map::exact_value result;
    REQUIRE(map::exact_value::make(numerator, denominator, result) == map::exact_status::ok);
    return result;
}

class terrain_case {
  public:
    explicit terrain_case(int index) {
        constexpr auto far = static_cast<std::int64_t>(std::uint64_t{1} << 43U);
        const auto wide_index = static_cast<std::int64_t>(index);
        const auto origin = index % 2 == 0 ? -far + wide_index * 17 : far - wide_index * 23;
        const int size = 12 + 4 * (index / 4);
        const auto at = [origin](int x, int z) -> map::exact_point {
            return {exact(2 * origin + x, 2), exact(3 * x - z, 4), exact(-origin + z, 1)};
        };
        wall_ = index % 4 == 3;
        triangle_ = {at(0, 0), at(size, 0), wall_ ? at(size, 0) : at(0, size)};
        if (wall_)
            triangle_[2].y = exact(10, 1);
        if ((index / 4) % 2 != 0)
            std::swap(triangle_[0], triangle_[2]);
        const auto strip = [&](std::string_view id, int low, int high, map::paint_coverage paint) -> map::paint_region {
            return {-1, 2,     static_cast<std::uint16_t>(index),
                    1,  2,     std::string(id),
                    0,  paint, {at(high, size - high), at(high, 0), at(low, 0), at(low, size - low)}};
        };
        inner_ = strip("inner", 2, 4, {10, 11, true, true});
        outer_ = strip("outer", 6, 8, {10, 12, false, true});
        if (index >= 16) {
            const map::exact_point start{exact(0, 1), exact(0, 1), exact(0, 1)};
            const map::exact_point east{exact(454987294411, 1048576), exact(0, 1), exact(-260508358029, 1048576)};
            const map::exact_point north{exact(260508358029, 1048576), exact(0, 1), exact(454987294411, 1048576)};
            triangle_ = {north, east, index == 18 ? north : start};
            if (index == 17) {
                inner_ = {0,
                          0,
                          17,
                          1,
                          2,
                          "turned",
                          7,
                          {12, 0, false, false},
                          {start, east, {exact(260508358029, 2097152), exact(0, 1), exact(454987294411, 2097152)}}};
                regions_.push_back(&inner_);
            }
        } else if (index % 4 == 1) {
            regions_.push_back(&inner_);
        } else if (index % 4 >= 2) {
            regions_.push_back(&outer_);
            regions_.push_back(&inner_);
        }
    }

    [[nodiscard]] map::terrain_partition_input input() const noexcept {
        return {triangle_, {5, 6, true, false}, regions_, wall_};
    }

  private:
    map::surface_triangle triangle_{};
    map::paint_region inner_{};
    map::paint_region outer_{};
    std::vector<const map::paint_region*> regions_;
    bool wall_ = false;
};

void value(std::ostream& into, map::exact_value input) { into << input.numerator() << '/' << input.denominator(); }

void describe(std::ostream& into, const map::terrain_partition& row) {
    const auto paint = row.material;
    into << (row.source.present ? row.source.id : std::string_view("-")) << ':' << paint.underlay << ','
         << paint.overlay << ',' << paint.overlay_covers << ',' << paint.feather << ':';
    bool separator = false;
    for (const auto& point : row.polygon) {
        if (separator)
            into << ';';
        separator = true;
        value(into, point.x);
        into << ',';
        value(into, point.y);
        into << ',';
        value(into, point.z);
    }
}

std::string describe_partitions(const map::terrain_partitions& partitions) {
    std::ostringstream actual;
    bool separator = false;
    for (const auto& row : partitions.rows) {
        if (separator)
            actual << '|';
        separator = true;
        describe(actual, row);
    }
    return actual.str();
}

class fail_partition_allocation final : public std::pmr::memory_resource {
  public:
    explicit fail_partition_allocation(std::size_t fail_at = std::numeric_limits<std::size_t>::max())
        : fail_at_(fail_at) {}

    [[nodiscard]] std::size_t attempts() const noexcept { return attempts_; }
    [[nodiscard]] std::size_t live() const noexcept { return live_; }

  private:
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): std::pmr::memory_resource defines this order.
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (attempts_++ == fail_at_)
            throw std::bad_alloc{};
        auto* data = std::pmr::new_delete_resource()->allocate(bytes, alignment);
        live_ += bytes;
        return data;
    }

    void do_deallocate(void* data, std::size_t bytes, std::size_t alignment) override {
        live_ -= bytes;
        std::pmr::new_delete_resource()->deallocate(data, bytes, alignment);
    }

    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

    std::size_t fail_at_;
    std::size_t attempts_ = 0;
    std::size_t live_ = 0;
};

} // namespace

TEST_CASE("terrain partitions match the ordered managed paint and complement" *
          doctest::test_suite("map_terrain_partition")) {
    std::ifstream fixture("fixtures/map/terrain-partitions.tsv", std::ios::binary);
    REQUIRE(fixture.is_open());
    std::string row;
    REQUIRE(std::getline(fixture, row));
    int count = 0;
    while (std::getline(fixture, row)) {
        if (row.ends_with('\r'))
            row.pop_back();
        INFO(row);
        std::istringstream columns(row);
        int index{};
        std::string status, expected;
        std::uint64_t limit = 0, already_prepared = 0, managed_bytes = 0, managed_retained = 0;
        REQUIRE(static_cast<bool>(columns >> index >> limit >> already_prepared >> status >> managed_bytes >>
                                  managed_retained >> expected));
        const terrain_case fixture(index);
        if (status == "ok")
            limit = managed_bytes;
        const auto scene = map_terrain_trace::admission({.bytes = limit});
        auto earlier = scene.begin();
        earlier.reserve(already_prepared);
        const auto result = map::partition_terrain(fixture.input(), scene);
        if (status == "ok") {
            REQUIRE(std::holds_alternative<map::terrain_partitions>(result));
            const auto& partitions = std::get<map::terrain_partitions>(result);
            CHECK(partitions.peak_bytes <= managed_bytes);
            CHECK(describe_partitions(partitions) == expected);
        } else {
            REQUIRE(std::holds_alternative<map::refusal>(result));
            const auto& failure = std::get<map::refusal>(result);
            if (status == "Invalid") {
                CHECK(failure.reason == map::refusal_reason::geometry_not_representable);
            } else {
                CHECK(failure.reason == map::refusal_reason::work_capacity_exceeded);
                CHECK(failure.budget().view() == status);
                CHECK(failure.limit() == static_cast<std::int64_t>(limit));
            }
        }
        ++count;
    }
    CHECK(count == 25);
}

TEST_CASE("interrupted terrain partitions release scratch and committed rows" *
          doctest::test_suite("map_terrain_partition_allocations")) {
    constexpr std::uint64_t budget = 67'108'864;
    const terrain_case fixture(17);
    fail_partition_allocation measured;
    {
        const auto scene = map_terrain_trace::admission({.bytes = budget});
        const auto first = map::partition_terrain(fixture.input(), scene, measured);
        REQUIRE(std::holds_alternative<map::terrain_partitions>(first));
    }
    REQUIRE(measured.live() == 0);
    REQUIRE(measured.attempts() > 0);
    for (std::size_t allocation = 0; allocation < measured.attempts(); ++allocation) {
        CAPTURE(allocation);
        fail_partition_allocation memory(allocation);
        const auto scene = map_terrain_trace::admission({.bytes = budget});
        auto caller = scene.begin();
        caller.reserve(256);
        const auto result = map::partition_terrain(fixture.input(), scene, memory);
        REQUIRE(std::holds_alternative<map::refusal>(result));
        CHECK(std::get<map::refusal>(result).reason == map::refusal_reason::out_of_memory);
        CHECK(memory.live() == 0);
        CHECK(scene.counts().transient_bytes == 256);
        CHECK(scene.counts().retained_bytes == 0);
        const auto retry = map::partition_terrain(fixture.input(), scene);
        REQUIRE(std::holds_alternative<map::terrain_partitions>(retry));
        CHECK(scene.counts().retained_bytes == std::get<map::terrain_partitions>(retry).retained_bytes);
    }
}
