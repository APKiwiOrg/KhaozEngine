#include "map_terrain_admission.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <limits>
#include <memory_resource>
#include <new>
#include <variant>

namespace {
class fail_canonical_allocation final : public std::pmr::memory_resource {
  public:
    explicit fail_canonical_allocation(std::size_t fail_at = std::numeric_limits<std::size_t>::max())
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

TEST_CASE("canonical terrain discards draft faces on every allocation refusal" *
          doctest::test_suite("map_terrain_canonical_allocations")) {
    namespace map = khaoz::worlddata::map;
    const auto patch = map::decode_surface_patch(
        R"({"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"FAAAACgAAAA8AAAAUAAAAA==","cells":"CgAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})",
        {"ground", 0, 0});
    REQUIRE(std::holds_alternative<map::surface_patch>(patch));
    const auto& payload = std::get<map::surface_patch>(patch);
    const std::array surfaces{map::effective_surface{{"ground", map::imported_metre_centimetre}, {}, {}}};
    const std::array reads{map::space_patch_read{payload.data().key, map::surface_patch_status::present, &payload, {}}};
    map::map_effective_view view{};
    view.surfaces = surfaces;
    view.reads = reads;
    view.witness.complete = true;
    fail_canonical_allocation counted;
    {
        const auto admission = map_terrain_trace::admission();
        const auto result = map::capture_terrain(view, admission, true, counted);
        REQUIRE(std::holds_alternative<map::terrain_canonical>(result));
        CHECK(std::get<map::terrain_canonical>(result).rows.size() == 2);
    }
    REQUIRE(counted.live() == 0);
    REQUIRE(counted.attempts() > 0);
    for (std::size_t at = 0; at < counted.attempts(); ++at) {
        CAPTURE(at);
        fail_canonical_allocation memory(at);
        const auto admission = map_terrain_trace::admission();
        const auto result = map::capture_terrain(view, admission, true, memory);
        REQUIRE(std::holds_alternative<map::refusal>(result));
        CHECK(std::get<map::refusal>(result).reason == map::refusal_reason::out_of_memory);
        CHECK(memory.live() == 0);
    }
    const auto admission = map_terrain_trace::admission();
    CHECK(std::holds_alternative<map::terrain_canonical>(map::capture_terrain(view, admission)));
}
