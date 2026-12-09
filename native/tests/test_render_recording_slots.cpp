#include "doctest/doctest.h"
#include "render/recording_slots.hpp"
#include "render/rigid_binding_table.hpp"

#include <vector>

namespace {
using namespace khaoz::render;
using enum recording_slot;
using enum frame_target;

struct trace {
    std::vector<recording_slot> slots;

    template <recording_slot Slot> void append() { slots.push_back(Slot); }
};

constexpr std::array scene_color{color};
constexpr std::array host_color{host};
constexpr std::array post_color{ping_a};
using pass = recording_pass<trace>;
} // namespace

TEST_SUITE("RenderRecordingSlots") {
    TEST_CASE("PassesRecordInManagedSlotOrder") {
        const std::array passes{
            pass{after_lines, host_color, host_color, &trace::append<after_lines>},
            pass{display_lines, host_color, host_color, &trace::append<display_lines>},
            pass{after_blit, host_color, host_color, &trace::append<after_blit>},
            pass{final_blit, post_color, host_color, &trace::append<final_blit>},
            pass{post_chain, scene_color, post_color, &trace::append<post_chain>},
            pass{after_opaque, scene_color, scene_color, &trace::append<after_opaque>},
            pass{opaque, {}, scene_color, &trace::append<opaque>},
            pass{before_opaque, {}, {}, &trace::append<before_opaque>},
            pass{frame_begin, {}, {}, &trace::append<frame_begin>},
        };
        trace recorded;
        record_slots(std::span{passes}, recorded);
        const std::vector expected{frame_begin, before_opaque, opaque,        after_opaque, post_chain,
                                   final_blit,  after_blit,    display_lines, after_lines};
        CHECK(recorded.slots == expected);
    }

    TEST_CASE("AReadWithoutAnEarlierWriterRefusesBeforeRecording") {
        const std::array passes{
            pass{frame_begin, {}, {}, &trace::append<frame_begin>},
            pass{opaque, {}, scene_color, &trace::append<opaque>, false},
            pass{after_opaque, scene_color, scene_color, &trace::append<after_opaque>},
            pass{post_chain, {}, scene_color, &trace::append<post_chain>},
        };
        trace recorded;
        try {
            record_slots(std::span{passes}, recorded);
            FAIL("Expected a missing recording input");
        } catch (const recording_dependency_failure& failure) {
            CHECK(failure.slot == after_opaque);
            CHECK(failure.target == color);
        }
        CHECK(recorded.slots.empty());
    }
}

TEST_SUITE("RenderOutputLayout") {
    TEST_CASE("EveryRigidSetZeroBindingHasOneOwner") {
        using khaoz::render::rigid_binding_owners;
        std::array<unsigned, 23> owners{};
        for (const auto& binding : rigid_binding_owners) {
            REQUIRE(binding.slot < owners.size());
            ++owners[binding.slot];
        }
        for (const auto count : owners)
            CHECK(count == 1);
    }
}
