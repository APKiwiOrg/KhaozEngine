#include "gpu_uniform_scene.hpp"

#include <future>

namespace khaoz::gpu::test {
namespace {

constexpr uniform_scene::picture shown{red, green, blue, white};

std::span<const std::byte> bytes_of(const uniform_color& value) { return std::as_bytes(std::span(value)); }

} // namespace

void check_writes_ahead_of_their_draws(const uniform_scene& scene, const pass_reader& passes) {
    const auto list = scene.begin();
    const auto before = passes(list);
    scene.clear(list);
    for (uint32_t column = 0; column < uniform_scene::columns; ++column) {
        scene.write(list, column, shown.at(column));
        scene.draw(list, column, column);
    }
    CHECK(passes(list) - before == 1);
    scene.submit(list);
    CHECK(scene.painted() == shown);
}

void check_writes_behind_a_use(const uniform_scene& scene) {
    const auto list = scene.begin();
    scene.write(list, 0, red);
    SUBCASE("A draw read the range") {
        scene.draw(list, 0, 0);
        scene.write(list, 0, green);
        scene.draw(list, 1, 0);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
    }
    SUBCASE("A draw read a part of the range") {
        scene.draw(list, 0, 0);
        constexpr uniform_color magenta{1, 0, 1, 1};
        scene.write(list, 2 * sizeof(float), bytes_of(magenta).subspan(2 * sizeof(float)));
        scene.draw(list, 1, 0);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == magenta);
    }
    SUBCASE("A draw read the range through a set without a dynamic offset") {
        scene.write(list, 1, green);
        scene.draw_fixed(list, 0, 0);
        scene.draw_fixed(list, 1, 1);
        scene.write(list, 1, blue);
        scene.draw_fixed(list, 2, 1);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
        CHECK(seen[2] == blue);
    }
    SUBCASE("A dispatch read the range") {
        scene.dispatch(list, 0, 0);
        scene.write(list, 0, green);
        scene.dispatch(list, 1, 0);
        scene.submit(list);
        const auto seen = scene.copied();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
    }
    SUBCASE("A copy read the range") {
        scene.copy(list, 0, 0);
        scene.write(list, 0, green);
        scene.copy(list, 1, 0);
        scene.submit(list);
        const auto seen = scene.copied();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
    }
    SUBCASE("A copy wrote the range") {
        scene.fill(list, 0, green);
        scene.write(list, 0, blue);
        scene.draw(list, 0, 0);
        scene.submit(list);
        CHECK(scene.painted()[0] == blue);
    }
    SUBCASE("A write behind a use covered the range") {
        scene.draw(list, 0, 0);
        std::array<uniform_color, 1 + uniform_scene::slot_bytes / sizeof(uniform_color)> both{};
        both.front() = both.back() = green;
        scene.write(list, 0, std::as_bytes(std::span(both)));
        scene.write(list, 1, blue);
        scene.draw(list, 1, 0);
        scene.draw(list, 2, 1);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
        CHECK(seen[2] == blue);
    }
}

void check_overlapping_writes(const uniform_scene& scene) {
    const auto list = scene.begin();
    uniform_color expected = red;
    SUBCASE("The whole range again") {
        scene.write(list, 0, green);
        scene.write(list, 0, red);
    }
    SUBCASE("A part of the range") {
        constexpr uint32_t shift = sizeof(float);
        scene.write(list, 0, bytes_of(white).first(sizeof(white) - shift));
        scene.write(list, shift, bytes_of(blue).subspan(shift));
        expected = {1, 0, 1, 1};
    }
    SUBCASE("Bytes inside a word") {
        constexpr uint32_t shift = 2;
        scene.write(list, 0, black);
        scene.write(list, shift, bytes_of(white).subspan(shift, 2));
    }
    scene.draw(list, 0, 0);
    scene.submit(list);
    CHECK(scene.painted()[0] == expected);
}

void check_device_writes_around_a_list(const uniform_scene& scene) {
    SUBCASE("A device write before the list") {
        scene.write_now(0, green);
        const auto list = scene.begin();
        scene.write(list, 0, red);
        scene.draw(list, 0, 0);
        scene.submit(list);
    }
    SUBCASE("A device write between the recorded write and the submit") {
        const auto list = scene.begin();
        scene.write(list, 0, red);
        scene.draw(list, 0, 0);
        scene.write_now(0, green);
        scene.submit(list);
    }
    CHECK(scene.painted()[0] == red);
}

void check_dropped_list(const uniform_scene& scene) {
    scene.write_now(0, red);
    const auto dropped = scene.begin();
    scene.write(dropped, 0, green);
    ok(khaoz_gpu_commands_end(scene.owner, dropped, nullptr));
    ok(khaoz_gpu_resource_destroy(scene.owner, dropped, nullptr));
    // One list more than a device has segments reaches the one the dropped list held.
    for (uint32_t column = 0; column < uniform_scene::columns; ++column) {
        const auto list = scene.begin();
        scene.draw(list, column, 0);
        scene.submit(list);
    }
    CHECK(scene.painted() == uniform_scene::picture{red, red, red, red});
}

void check_lists_recorded_together(const uniform_scene& scene) {
    std::array<std::future<khaoz_gpu_handle>, uniform_scene::columns> recordings;
    for (uint32_t column = 0; column < uniform_scene::columns; ++column) {
        recordings.at(column) = std::async(std::launch::async, [&scene, column] {
            const auto list = scene.begin();
            scene.write(list, 0, shown.at(column));
            scene.draw(list, column, 0);
            return list;
        });
    }
    std::array<khaoz_gpu_handle, uniform_scene::columns> lists{};
    for (uint32_t column = 0; column < uniform_scene::columns; ++column)
        lists.at(column) = recordings.at(column).get();
    for (const auto list : lists)
        scene.submit(list);
    CHECK(scene.painted() == shown);
}

} // namespace khaoz::gpu::test
