#include "counted_allocations.hpp"
#include "khaoz/khaoz_animation.h"
#include "render/animation/pose_math.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>

namespace {

constexpr khaoz_animation_pose resting{{0, 1, 0}, {0, 0, 0, 1}, {1, 1, 1}};

// A root and one child, both joints.
struct two_nodes {
    std::array<khaoz_animation_node, 2> nodes{{{-1, resting}, {0, resting}}};
    std::array<int32_t, 2> joints{0, 1};

    [[nodiscard]] khaoz_animation_skeleton_desc desc() const {
        return {sizeof(khaoz_animation_skeleton_desc),
                KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                nodes.data(),
                joints.data(),
                2,
                sizeof(khaoz_animation_node),
                2,
                0};
    }
};

// Moves node 1 along x from 0 to 4 over one second.
struct slide {
    std::array<khaoz_animation_track, 1> tracks{{{1, KHAOZ_ANIMATION_CHANNEL_TRANSLATION, {0, 0, 2, 0}, {}, {}}}};
    std::array<float, 2> times{0, 1};
    std::array<float, 6> vectors{0, 0, 0, 4, 0, 0};

    [[nodiscard]] khaoz_animation_clip_desc desc() const {
        return {sizeof(khaoz_animation_clip_desc),
                KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                tracks.data(),
                times.data(),
                vectors.data(),
                nullptr,
                1,
                sizeof(khaoz_animation_track),
                2,
                2,
                0,
                0};
    }
};

khaoz_animation_token make_skeleton() {
    khaoz_animation_token token{};
    const two_nodes rig;
    const auto desc = rig.desc();
    REQUIRE(khaoz_animation_skeleton_create(&desc, &token, nullptr) == KHAOZ_OK);
    return token;
}

khaoz_animation_token make_clip() {
    khaoz_animation_token token{};
    const slide keys;
    const auto desc = keys.desc();
    REQUIRE(khaoz_animation_clip_create(&desc, &token, nullptr) == KHAOZ_OK);
    return token;
}

khaoz_animation_token make_animator(khaoz_animation_token skeleton) {
    khaoz_animation_token token{};
    const khaoz_animation_animator_desc desc{sizeof(desc), KHAOZ_ANIMATION_DESCRIPTOR_VERSION, skeleton, 0, 0};
    REQUIRE(khaoz_animation_animator_create(&desc, &token, nullptr) == KHAOZ_OK);
    return token;
}

struct played_clip {
    khaoz_animation_token animator;
    khaoz_animation_token clip;
};

// One player advancing a quarter second, with room for its locals and palette.
struct player_call {
    khaoz_animation_step step{};
    std::array<khaoz_animation_pose, 2> locals{};
    std::array<float, 32> palette{};

    explicit player_call(const played_clip& played) {
        step.animator = played.animator;
        step.operation = KHAOZ_ANIMATION_ADVANCE;
        step.outputs = KHAOZ_ANIMATION_OUTPUT_LOCALS | KHAOZ_ANIMATION_OUTPUT_PALETTE;
        step.source = KHAOZ_ANIMATION_SOURCE_PLAYER;
        step.dt = 0.25F;
        step.speed_multiplier = 1.0F;
        step.first_base = KHAOZ_ANIMATION_NONE;
        step.player.to_clip = played.clip;
        step.player.to_duration = 1.0F;
        step.player.blend = 1.0F;
        step.player.flags = KHAOZ_ANIMATION_PLAYER_LOOPS;
    }

    [[nodiscard]] khaoz_animation_batch batch() {
        khaoz_animation_batch result{};
        result.size = sizeof(result);
        result.version = KHAOZ_ANIMATION_DESCRIPTOR_VERSION;
        result.steps = &step;
        result.step_count = 1;
        result.step_stride = sizeof(step);
        result.locals = locals.data();
        result.palette = palette.data();
        result.local_capacity = 2;
        result.joint_capacity = 2;
        return result;
    }

    khaoz_status run(khaoz_animation_refusal* refusal = nullptr) {
        const auto values = batch();
        return khaoz_animation_step_batch(&values, refusal);
    }
};

// Values that separate one order or one form of a floating point operation from another.
struct special_values {
    using limits = std::numeric_limits<float>;
    std::array<float, 16> values{
        0.0F,   -0.0F,   1.0F,  -1.0F,  0.5F,          -0.70710677F,       limits::denorm_min(), -limits::denorm_min(),
        1e-30F, -1e-30F, 1e30F, -1e30F, limits::max(), limits::infinity(), -limits::infinity(),  limits::quiet_NaN()};
    std::uint32_t state{20261228U};

    [[nodiscard]] std::uint32_t count() const { return static_cast<std::uint32_t>(values.size()); }

    float pick(std::uint32_t choices) {
        state = state * 1664525U + 1013904223U;
        return values[(state >> 16U) % choices];
    }
};

// Equal bits, or a NaN on both sides: which of two NaN payloads wins is the compiler's choice of operand order.
template <class Lanes> bool same(const Lanes& got, const Lanes& want) {
    for (std::size_t lane = 0; lane < got.size(); ++lane)
        if (std::bit_cast<std::uint32_t>(got[lane]) != std::bit_cast<std::uint32_t>(want[lane]) &&
            !(std::isnan(got[lane]) && std::isnan(want[lane])))
            return false;
    return true;
}

} // namespace

TEST_SUITE("RenderAnimation") {
    TEST_CASE("RefusedDescriptorsLeaveNoToken") {
        khaoz_animation_refusal refusal{};
        khaoz_animation_token token{7};
        two_nodes forward;
        forward.nodes[0].parent = 1;
        const auto bent = forward.desc();
        CHECK(khaoz_animation_skeleton_create(&bent, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_TOPOLOGY);
        CHECK(refusal.element == 0);
        CHECK(refusal.actual == 1);
        CHECK(token == 0);

        const slide keys;
        auto short_times = keys.desc();
        short_times.time_count = 1;
        CHECK(khaoz_animation_clip_create(&short_times, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_RANGE);
        CHECK(refusal.field == KHAOZ_ANIMATION_FIELD_TIMES);
        CHECK(refusal.expected == 1);
        CHECK(refusal.actual == 2);

        auto wrong_size = keys.desc();
        --wrong_size.size;
        CHECK(khaoz_animation_clip_create(&wrong_size, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE);
        CHECK(token == 0);
    }

    TEST_CASE("ATokenAnswersOnlyWhileLiveAndForItsKind") {
        const auto skeleton = make_skeleton();
        const auto clip = make_clip();
        std::array<khaoz_animation_pose, 2> poses{};
        khaoz_animation_refusal refusal{};
        CHECK(khaoz_animation_sample(clip, clip, 0.5F, 0, poses.data(), 2, &refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_WRONG_KIND);
        CHECK(khaoz_animation_sample(skeleton, clip, 0.5F, 0, poses.data(), 2, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_NONE);
        CHECK(poses[1].translation[0] == 2.0F);

        CHECK(khaoz_animation_release(clip, nullptr) == KHAOZ_OK);
        CHECK(khaoz_animation_release(clip, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_STALE_TOKEN);
        // A later token never brings the released one back.
        const auto next = make_clip();
        CHECK(next != clip);
        CHECK(khaoz_animation_sample(skeleton, clip, 0.5F, 0, poses.data(), 2, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_animation_release(next, nullptr) == KHAOZ_OK);
        CHECK(khaoz_animation_release(skeleton, nullptr) == KHAOZ_OK);
    }

    TEST_CASE("ARefusedBatchMovesNothing") {
        const auto skeleton = make_skeleton();
        const auto clip = make_clip();
        player_call first({.animator = make_animator(skeleton), .clip = clip});
        player_call second({.animator = make_animator(skeleton), .clip = clip});
        second.step.first_local = 2;
        second.step.first_joint = 2;

        std::array<khaoz_animation_step, 2> steps{first.step, second.step};
        std::array<khaoz_animation_pose, 3> locals{};
        std::array<float, 64> palette{};
        auto batch = first.batch();
        batch.steps = steps.data();
        batch.step_count = 2;
        batch.locals = locals.data();
        batch.palette = palette.data();
        batch.local_capacity = 3;
        batch.joint_capacity = 4;

        khaoz_animation_refusal refusal{};
        CHECK(khaoz_animation_step_batch(&batch, &refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_CAPACITY);
        CHECK(refusal.step == 1);
        CHECK(refusal.expected == 4);
        CHECK(refusal.actual == 3);
        CHECK(steps[0].player.to_time == 0.0F);
        CHECK(steps[0].revision == 0);
        CHECK(palette[13] == 0.0F);

        std::array<khaoz_animation_pose, 4> room{};
        batch.locals = room.data();
        batch.local_capacity = 4;
        CHECK(khaoz_animation_step_batch(&batch, &refusal) == KHAOZ_OK);
        CHECK(steps[0].player.to_time == 0.25F);
        CHECK(steps[1].player.to_time == 0.25F);
        CHECK(steps[0].revision == 1);
        CHECK(room[1].translation[0] == 1.0F);
        CHECK(room[3].translation[0] == 1.0F);
        // The child stands one along x from a root that stands one up.
        CHECK(palette[16 + 12] == 1.0F);
        CHECK(palette[16 + 13] == 1.0F);
    }

    TEST_CASE("AStaleRevisionAndARepeatedAnimatorAreRefused") {
        const auto skeleton = make_skeleton();
        player_call call({.animator = make_animator(skeleton), .clip = make_clip()});
        REQUIRE(call.run() == KHAOZ_OK);
        call.step.revision = 0;
        khaoz_animation_refusal refusal{};
        CHECK(call.run(&refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_STALE_REVISION);
        CHECK(refusal.expected == 1);
        CHECK(call.step.player.to_time == 0.25F);

        call.step.revision = 1;
        std::array<khaoz_animation_step, 2> twice{call.step, call.step};
        auto batch = call.batch();
        batch.steps = twice.data();
        batch.step_count = 2;
        CHECK(khaoz_animation_step_batch(&batch, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_DUPLICATE_ANIMATOR);
        // Both refusals let the animator go.
        CHECK(call.run(&refusal) == KHAOZ_OK);
        CHECK(call.step.player.to_time == 0.5F);
    }

    TEST_CASE("AWarmStepAllocatesNothingAndAFailedAllocationMovesNothing") {
        const auto skeleton = make_skeleton();
        const auto clip = make_clip();
        player_call warm({.animator = make_animator(skeleton), .clip = clip});
        REQUIRE(warm.run() == KHAOZ_OK);
        REQUIRE(warm.run() == KHAOZ_OK);
        const auto before = khaoz::test::scalar_allocations();
        REQUIRE(warm.run() == KHAOZ_OK);
        CHECK(khaoz::test::scalar_allocations() == before);

        player_call cold({.animator = make_animator(skeleton), .clip = clip});
        khaoz_animation_refusal refusal{};
        khaoz::test::fail_allocation_after(0);
        const auto status = cold.run(&refusal);
        CHECK_FALSE(khaoz::test::allocation_failure_pending());
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.reason == KHAOZ_ANIMATION_REASON_HOST_ALLOCATION);
        CHECK(cold.step.player.to_time == 0.0F);
        CHECK(cold.run() == KHAOZ_OK);
        CHECK(cold.step.player.to_time == 0.25F);

        khaoz_animation_token token{7};
        const slide keys;
        const auto desc = keys.desc();
        khaoz::test::fail_allocation_after(0);
        const auto created = khaoz_animation_clip_create(&desc, &token, &refusal);
        CHECK(created == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(token == 0);
    }

    // The written-out joint matrix has to carry every bit of the two full products, the sign of a zero included.
    TEST_CASE("TheWrittenOutJointMatrixHasTheBitsOfTheFullProducts") {
        using namespace khaoz::render::animation;
        special_values values;
        int different = 0;
        for (int draw = 0; draw < 200000; ++draw) {
            // Every third draw keeps to finite values, so that most of them take the written-out form.
            const std::uint32_t choices = draw % 3 == 0 ? 6U : (draw % 3 == 1 ? 12U : values.count());
            const pose local{{values.pick(choices), values.pick(choices), values.pick(choices)},
                             {values.pick(choices), values.pick(choices), values.pick(choices), values.pick(choices)},
                             {values.pick(choices), values.pick(choices), values.pick(choices)}};
            for (const bool fused : {false, true}) {
                const matrix written = to_matrix(local, fused);
                const matrix full = to_matrix_by_products(local, fused);
                using words = std::array<std::uint32_t, 16>;
                different += std::bit_cast<words>(written) != std::bit_cast<words>(full) ? 1 : 0;
            }
        }
        CHECK(different == 0);
    }

    // Four lanes at once have to carry the bits of the scalar operations they stand for, in both fused forms.
    TEST_CASE("TheLanesHaveTheBitsOfTheScalarOperations") {
        using namespace khaoz::render::animation;
        special_values values;
        int different = 0;
        for (int draw = 0; draw < 100000; ++draw) {
            const std::uint32_t choices = draw % 2 == 0 ? 12U : values.count();
            matrix left{};
            matrix right{};
            for (std::size_t element = 0; element < left.size(); ++element) {
                left[element] = values.pick(choices);
                right[element] = values.pick(choices);
            }
            const khaoz::render::frame_vec3 from{left[0], left[1], left[2]};
            const khaoz::render::frame_vec3 to{right[0], right[1], right[2]};
            const float amount = left[3];
            const auto lerped = [&](bool fused) {
                khaoz::render::frame_vec3 want{};
                for (std::size_t lane = 0; lane < want.size(); ++lane)
                    want[lane] = khaoz::render::frame_multiply_add(from[lane], 1.0F - amount, to[lane] * amount, fused);
                return want;
            };
            const matrix twice = khaoz::render::frame_multiply(left, right, false);
            const matrix once = khaoz::render::frame_multiply(left, right, true);
            different += same(product<form::two_step>(left, right), twice) ? 0 : 1;
            different += same(product<form::fused_slow>(left, right), once) ? 0 : 1;
            different += same(lerp<form::two_step>(from, to, amount), lerped(false)) ? 0 : 1;
            different += same(lerp<form::fused_slow>(from, to, amount), lerped(true)) ? 0 : 1;
            if (lanes::processor_has_fused_multiply_add()) {
                different += same(product<form::fused_fast>(left, right), once) ? 0 : 1;
                different += same(lerp<form::fused_fast>(from, to, amount), lerped(true)) ? 0 : 1;
            }

            const quaternion a{left[4], left[5], left[6], left[7]};
            const quaternion b{right[4], right[5], right[6], right[7]};
            const std::array<float, 4> product_of_two{
                b[3] * a[0] * 1.0F + b[0] * a[3], b[2] * a[0] * -1.0F + b[1] * a[3], b[1] * a[0] * 1.0F + b[2] * a[3],
                b[0] * a[0] * -1.0F + b[3] * a[3]};
            const std::array<float, 4> second{b[2], b[3], b[0], b[1]};
            const std::array<float, 4> third{b[1], b[0], b[3], b[2]};
            const std::array<float, 4> second_signs{1.0F, 1.0F, -1.0F, -1.0F};
            const std::array<float, 4> third_signs{-1.0F, 1.0F, 1.0F, -1.0F};
            quaternion want_product{};
            for (std::size_t lane = 0; lane < want_product.size(); ++lane) {
                const float two = (second[lane] * a[1]) * second_signs[lane] + product_of_two[lane];
                want_product[lane] = (third[lane] * a[2]) * third_signs[lane] + two;
            }
            different += same(multiply(a, b), want_product) ? 0 : 1;

            const float length = std::sqrt((a[0] * a[0] + a[1] * a[1]) + (a[2] * a[2] + a[3] * a[3]));
            const quaternion want_unit{a[0] / length, a[1] / length, a[2] / length, a[3] / length};
            different += same(normalize(a), want_unit) ? 0 : 1;
        }
        CHECK(different == 0);
    }
}
