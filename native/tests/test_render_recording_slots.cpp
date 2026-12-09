#include "doctest/doctest.h"
#include "render/recording_slots.hpp"

namespace {

using namespace khaoz::render;
using enum recording_slot;
using enum frame_target;

constexpr std::array scene_color{recording_target{color}};
constexpr std::array host_color{recording_target{host}};
constexpr std::array post_color{recording_target{ping_a}};

} // namespace

TEST_SUITE("RenderRecordingSlots") {
    TEST_CASE("PassesRecordInManagedSlotOrder") {
        const std::array steps{
            recording_step{after_lines, {host_color, host_color}},
            recording_step{display_lines, {host_color, host_color}},
            recording_step{after_blit, {host_color, host_color}},
            recording_step{final_blit, {post_color, host_color}},
            recording_step{post_chain, {scene_color, post_color}},
            recording_step{after_opaque, {scene_color, scene_color}},
            recording_step{opaque, {.writes = scene_color}},
            recording_step{before_opaque, {}},
            recording_step{frame_begin, {}},
        };
        std::vector<recording_slot> recorded;
        record_slots(steps, [](size_t) {}, [] {}, [&](size_t index) { recorded.push_back(steps[index].slot); });
        const std::vector expected{frame_begin, before_opaque, opaque,        after_opaque, post_chain,
                                   final_blit,  after_blit,    display_lines, after_lines};
        CHECK(recorded == expected);
    }

    TEST_CASE("AReadWithoutAnEarlierWriterRefusesBeforeRecording") {
        const std::array steps{
            recording_step{frame_begin, {}},
            recording_step{opaque, {.writes = scene_color, .active = false}},
            recording_step{after_opaque, {scene_color, scene_color}},
            recording_step{post_chain, {.writes = scene_color}},
        };
        std::vector<recording_slot> recorded;
        try {
            record_slots(steps, [](size_t) {}, [] {}, [&](size_t index) { recorded.push_back(steps[index].slot); });
            FAIL("Expected a missing recording input");
        } catch (const recording_dependency_failure& failure) {
            CHECK(failure.slot == after_opaque);
            CHECK(failure.target == recording_target{color});
        }
        CHECK(recorded.empty());
    }
}
