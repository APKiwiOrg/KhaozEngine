#include "khaoz/khaoz_producers.h"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <limits>

namespace {

/// Three instances of one mesh, in two cells of eight metres.
struct foliage_call {
    std::array<khaoz_producers_foliage_mesh, 1> meshes{};
    std::array<khaoz_producers_foliage_instance, 3> instances{};
    std::array<khaoz_producers_foliage_packed, 3> packed{};
    std::array<uint32_t, 3> order{};
    std::array<khaoz_producers_foliage_patch, 3> patches{};
    khaoz_producers_foliage_desc desc{};
    khaoz_producers_foliage_buffers buffers{};
    khaoz_producers_foliage_result result{};
    khaoz_producers_foliage_refusal refusal{};

    foliage_call() {
        meshes[0].index = 1;
        meshes[0].generation = 1;
        meshes[0].bounds_max[0] = meshes[0].bounds_max[1] = meshes[0].bounds_max[2] = 1.0f;
        const std::array along{9.0f, 1.0f, 2.0f};
        for (size_t at = 0; at < instances.size(); ++at) {
            auto& instance = instances[at];
            instance.transform[0] = instance.transform[5] = instance.transform[10] = instance.transform[15] = 1.0f;
            instance.transform[12] = along[at];
            instance.rank = 0.5f;
        }
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.patch_size = 8.0f;
        desc.instance_count = static_cast<uint32_t>(instances.size());
        desc.instance_stride = sizeof(khaoz_producers_foliage_instance);
        desc.mesh_count = static_cast<uint32_t>(meshes.size());
        desc.mesh_stride = sizeof(khaoz_producers_foliage_mesh);
        desc.instances = instances.data();
        desc.meshes = meshes.data();
        buffers.packed = packed.data();
        buffers.input_order = order.data();
        buffers.patches = patches.data();
        buffers.instance_capacity = static_cast<uint32_t>(packed.size());
        buffers.patch_capacity = static_cast<uint32_t>(patches.size());
        buffers.instance_stride = sizeof(khaoz_producers_foliage_packed);
        buffers.patch_stride = sizeof(khaoz_producers_foliage_patch);
    }

    khaoz_status run() { return khaoz_producers_foliage_patches(&desc, &buffers, &result, &refusal); }

    bool wrote_no_output() const {
        const auto packed_bytes = std::bit_cast<std::array<std::byte, sizeof(packed)>>(packed);
        const auto patch_bytes = std::bit_cast<std::array<std::byte, sizeof(patches)>>(patches);
        return packed_bytes == std::array<std::byte, sizeof(packed)>{} &&
               patch_bytes == std::array<std::byte, sizeof(patches)>{} && order == std::array<uint32_t, 3>{};
    }
};

} // namespace

TEST_SUITE("RenderProducersFoliage") {
    TEST_CASE("a short buffer answers the instance count before the layout starts") {
        foliage_call call;
        SUBCASE("too few instances") { call.buffers.instance_capacity = 2; }
        // The layout would need no more than two.
        SUBCASE("too few patches") { call.buffers.patch_capacity = 2; }
        // The layout would refuse this one.
        call.instances[1].rank = 1.0f;

        CHECK(call.run() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(call.result.instance_count == 3);
        CHECK(call.result.patch_count == 3);
        CHECK(call.refusal.reason == KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE);
        CHECK(call.wrote_no_output());

        call.instances[1].rank = 0.5f;
        call.buffers.instance_capacity = call.buffers.patch_capacity = 3;
        REQUIRE(call.run() == KHAOZ_OK);
        CHECK(call.result.patch_count == 2);
        CHECK(call.order == std::array<uint32_t, 3>{1, 2, 0});
        CHECK(call.patches[1].first_instance == 2);
    }

    TEST_CASE("a batch with an anchor, roots and an absent mesh is laid out around its instances") {
        foliage_call call;
        // The second mesh is absent, so its instance is left out.
        std::array<khaoz_producers_foliage_mesh, 2> meshes{call.meshes[0], call.meshes[0]};
        meshes[1].index = 2;
        meshes[1].state = KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT;
        meshes[0].alpha_cutoff = 0.25f;
        const std::array<float, 6> roots{1.0f, 1.0f, 17.0f, 1.0f, 2.0f, 1.0f};
        call.desc.meshes = meshes.data();
        call.desc.mesh_count = static_cast<uint32_t>(meshes.size());
        call.desc.roots = roots.data();
        call.desc.anchor_x = 8;
        call.instances[0].casts_shadows = 1;
        call.instances[0].motion[1] = 0.5f;
        call.instances[0].rank = 0.75f;
        call.instances[2].mesh = 1;

        REQUIRE(call.run() == KHAOZ_OK);
        REQUIRE(call.result.instance_count == 2);
        REQUIRE(call.result.patch_count == 2);
        // Cells follow the roots. The anchor alone would put these two the other way round.
        CHECK(call.order[0] == 0);
        CHECK(call.order[1] == 1);
        const auto& caster = call.patches[0];
        CHECK((caster.flags & KHAOZ_PRODUCERS_FOLIAGE_PATCH_CASTS_SHADOWS) != 0);
        CHECK(caster.root_min[0] == call.instances[0].transform[12]);
        CHECK(caster.bounds_min[0] <= call.instances[0].transform[12]);
        CHECK(caster.bounds_max[0] >= call.instances[0].transform[12] + 1.0f);
        CHECK(caster.lean_height > 0);
        CHECK(call.packed[0].model[12] == call.instances[0].transform[12]);
        CHECK(call.packed[0].parameters[0] == 0.75f);
        CHECK(call.packed[0].parameters[3] == 0.25f);
    }

    TEST_CASE("a refused instance writes only the refusal and names the first one") {
        foliage_call call;
        call.instances[1].rank = 1.0f;
        call.instances[2].transform[3] = 0.5f;

        CHECK(call.run() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call.refusal.reason == KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK);
        CHECK(call.refusal.instance == 1);
        CHECK(call.result.instance_count == 0);
        CHECK(call.wrote_no_output());
    }

    TEST_CASE("arguments that do not describe the input are refused without a reason") {
        foliage_call call;
        SUBCASE("a mesh outside the table") { call.instances[2].mesh = 1; }
        SUBCASE("an unknown mesh state") { call.meshes[0].state = 3; }
        SUBCASE("a stride of another layout") { call.desc.instance_stride -= 4; }
        SUBCASE("a patch size of zero") { call.desc.patch_size = 0.0f; }
        SUBCASE("a patch size that is not a number") { call.desc.patch_size = std::numeric_limits<float>::quiet_NaN(); }
        SUBCASE("instances without a pointer") { call.desc.instances = nullptr; }
        SUBCASE("a capacity without a buffer") { call.buffers.patches = nullptr; }

        CHECK(call.run() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call.refusal.reason == KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE);
        CHECK(call.wrote_no_output());
    }
}
