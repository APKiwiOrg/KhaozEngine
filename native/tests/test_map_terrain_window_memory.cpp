#include "map_terrain_admission.hpp"
#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <memory_resource>
#include <new>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;

class window_memory final : public std::pmr::memory_resource {
  public:
    explicit window_memory(std::size_t failure = std::numeric_limits<std::size_t>::max()) noexcept
        : failure_(failure) {}

    [[nodiscard]] std::size_t attempts() const noexcept { return attempts_; }
    [[nodiscard]] std::size_t live() const noexcept { return live_; }
    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

  private:
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): std::pmr::memory_resource defines this order.
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (attempts_++ == failure_)
            throw std::bad_alloc{};
        auto* storage = std::pmr::new_delete_resource()->allocate(bytes, alignment);
        live_ += bytes;
        peak_ = std::max(peak_, live_);
        return storage;
    }

    void do_deallocate(void* storage, std::size_t bytes, std::size_t alignment) override {
        live_ -= bytes;
        std::pmr::new_delete_resource()->deallocate(storage, bytes, alignment);
    }

    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

    std::size_t failure_;
    std::size_t attempts_ = 0;
    std::size_t live_ = 0;
    std::size_t peak_ = 0;
};

template <typename T, typename Run> void sweep(Run run) {
    window_memory counted;
    {
        const auto result = run(counted);
        REQUIRE(std::holds_alternative<T>(result));
    }
    REQUIRE(counted.live() == 0);
    REQUIRE(counted.attempts() > 0);
    for (std::size_t i = 0; i < counted.attempts(); ++i) {
        CAPTURE(i);
        window_memory memory(i);
        const auto result = run(memory);
        REQUIRE(std::holds_alternative<map::refusal>(result));
        CHECK(std::get<map::refusal>(result).reason == map::refusal_reason::out_of_memory);
        CHECK(memory.live() == 0);
    }
    CHECK(std::holds_alternative<T>(run(counted)));
}

} // namespace

TEST_CASE("each terrain window allocation can fail without publishing a partial input or mesh" *
          doctest::test_suite("map_terrain_window_allocations")) {
    const auto patch = map::decode_surface_patch(
        R"({"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"fQAAAH0AAAB9AAAAfQAAAA==","cells":"CgALAAAAEAE=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})",
        {"ground", 0, 0});
    REQUIRE(std::holds_alternative<map::surface_patch>(patch));
    const auto& payload = std::get<map::surface_patch>(patch);
    const std::array surfaces{map::effective_surface{{"ground", map::imported_metre_centimetre}, {}, {}}};
    const std::array reads{map::space_patch_read{payload.data().key, map::surface_patch_status::present, &payload, {}}};
    map::map_effective_view view{};
    view.reads = reads;
    view.surfaces = surfaces;
    view.witness.complete = true;
    window_memory measured;
    {
        const auto scene = map_terrain_trace::admission();
        const auto prepared = map::prepare_terrain_window(view, {}, scene, measured);
        REQUIRE(std::holds_alternative<map::terrain_window_input>(prepared));
        const auto mesh = map::mesh_terrain_window(std::get<map::terrain_window_input>(prepared), scene, measured);
        REQUIRE(std::holds_alternative<map::terrain_window_mesh>(mesh));
        CHECK(measured.peak() <= scene.counts().peak_bytes);
        CHECK(measured.live() <= scene.counts().retained_bytes);
    }
    CHECK(measured.live() == 0);
    sweep<map::terrain_window_input>([&](auto& memory) {
        const auto scene = map_terrain_trace::admission();
        return map::prepare_terrain_window(view, {}, scene, memory);
    });
    sweep<map::terrain_window_mesh>([&](auto& memory) {
        const auto scene = map_terrain_trace::admission();
        const auto started = map::prepare_terrain_window(view, {}, scene);
        REQUIRE(std::holds_alternative<map::terrain_window_input>(started));
        const auto& input = std::get<map::terrain_window_input>(started);
        return map::mesh_terrain_window(input, scene, memory);
    });
}
