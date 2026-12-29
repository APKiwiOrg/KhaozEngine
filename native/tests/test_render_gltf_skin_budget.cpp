#include "gltf_test_tables.hpp"
#include "render/gltf/skin_budget.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>

namespace {

using namespace khaoz::test::gltf;

} // namespace

TEST_SUITE("RenderGltfSkinBudget") {
    TEST_CASE("SkinBudgetChargesEachPrimitiveEvenWithOneSharedAccessor") {
        skinned_triangle source;
        source.row(source.position).view.reset();
        std::erase_if(source.primitive().attributes, [](const auto& attribute) {
            return attribute.semantic == attribute_semantic::normal ||
                   attribute.semantic == attribute_semantic::tangent;
        });
        source.row(source.joints).view.reset();
        source.row(source.weights).view.reset();
        for (const auto& attribute : source.primitive().attributes)
            source.row(attribute.accessor).count = 64;
        const auto primitive = source.primitive();
        source.tables.meshes[0].primitives.assign(65'536, primitive);

        work_count admission;
        const auto content = source.check(admission);
        work_count work;
        const auto budget = budget_skin(source.tables, content.accessors, work, true);
        CHECK(budget.vertices == 4'194'304);
        CHECK(budget.corners == 196'608);
        CHECK(work.elements() == 4'390'912);

        source.row(source.position).count = 65;
        source.row(source.joints).count = 65;
        source.row(source.weights).count = 65;
        const auto larger = source.check(admission);
        CHECK_REFUSAL(
            refusal_of([&] { static_cast<void>(budget_skin(source.tables, larger.accessors, work, true)); }),
            (refusal{refusal_reason::vertices_over_budget, gltf_table::primitives, 64'527, 4'194'320, 4'194'304}));
        const auto indices = budget_skin(source.tables, larger.accessors, work, false);
        CHECK(indices.vertices == 0);
        CHECK(indices.corners == 196'608);
        CHECK(work.elements() == 4'587'520);
    }

    TEST_CASE("AnimationBudgetChargesEveryUseOfASharedSamplerAcrossClips") {
        skinned_triangle source;
        source.row(source.times).view.reset();
        source.row(source.moves).view.reset();
        source.row(source.times).count = 128;
        source.row(source.moves).count = 128;
        const channel_row translation{0, node(source, 2), animated_property::translation};
        const channel_row morph{0, node(source, 2), animated_property::weights};
        auto& animations = source.tables.animations;
        animations.resize(2);
        for (auto& animation : animations) {
            animation.sampler_count = 1;
            animation.channels.assign(32'768, translation);
            animation.channels.push_back(morph);
        }

        work_count admission;
        const auto content = source.check(admission);
        work_count work;
        budget_animation_keys(source.tables, content.accessors, work);
        CHECK(work.elements() == 8'388'608);
        animations.back().channels.push_back(translation);
        CHECK_REFUSAL(refusal_of([&] { budget_animation_keys(source.tables, content.accessors, work); }),
                      (refusal{refusal_reason::keys_over_budget, gltf_table::animations, 1, 8'388'736, 8'388'608}));
        CHECK(work.elements() == 8'388'608);
    }
}
