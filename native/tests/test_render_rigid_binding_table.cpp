#include "doctest/doctest.h"
#include "render/rigid_resources.hpp"

#include <array>
#include <stdexcept>

namespace {

using namespace khaoz::render;

TEST_SUITE("RenderRigidBindingTable") {
    TEST_CASE("EveryRigidSetZeroBindingHasOneOwner") {
        std::array<unsigned, rigid_resources::binding_count> owners{};
        for (const auto& binding : rigid_binding_owners) {
            REQUIRE(binding.slot < owners.size());
            ++owners[binding.slot];
        }
        for (const auto count : owners)
            CHECK(count == 1);
    }

    TEST_CASE("OnlyTheOwnerCanPublishASetZeroBinding") {
        rigid_binding_table table;
        constexpr uint32_t frame_slot = 0;
        constexpr gfx::resource_binding original{1, 0, rigid_resources::frame_uniform_bytes};
        table.publish(rigid_binding_owner::frame, frame_slot, original);
        const auto generation = table.generation();
        CHECK_THROWS_AS(table.publish(rigid_binding_owner::atmosphere, frame_slot, {2}), std::logic_error);
        CHECK(table.generation() == generation);
        CHECK(table.for_material({}, {}).at(frame_slot) == original);
    }
}
} // namespace
