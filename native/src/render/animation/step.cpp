#include "step.hpp"

#include "clocks.hpp"
#include "evaluate.hpp"
#include "failure.hpp"
#include "registry.hpp"

#include <algorithm>
#include <cstring>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::render::animation {
namespace {

constexpr uint32_t output_bits = KHAOZ_ANIMATION_OUTPUT_LOCALS | KHAOZ_ANIMATION_OUTPUT_PALETTE;

struct bound_step {
    std::shared_ptr<animator_data> animator;
    std::shared_ptr<const skeleton_data> skeleton;
};

// Per thread and grown to its high water mark, so a warm step allocates nothing.
struct workspace {
    std::vector<khaoz_animation_step> steps;
    std::vector<khaoz_animation_layer> layers;
    std::vector<khaoz_animation_action> actions;
    std::vector<bound_step> bound;
    std::vector<const animator_data*> seen;
    std::vector<animator_data*> claimed;
    // Keeps a clip and a mask alive while a layer is sampled.
    std::shared_ptr<const clip_data> clip;
    std::shared_ptr<const mask_data> mask;

    void clear() noexcept {
        for (animator_data* animator : claimed)
            animator->busy.clear(std::memory_order_release);
        claimed.clear();
        bound.clear();
        seen.clear();
        clip.reset();
        mask.reset();
    }
};

struct release_workspace {
    workspace& work;
    ~release_workspace() { work.clear(); }
};

void require_table(const void* rows, uint32_t count, uint32_t field) {
    if (rows == nullptr && count != 0)
        refuse(KHAOZ_ANIMATION_REASON_SLICE, {field}, {count, 0}, "An animation table has a count and no rows");
}

void require_stride(uint32_t stride, size_t size, uint32_t count, where at) {
    if (count != 0 && stride != size)
        refuse(KHAOZ_ANIMATION_REASON_SLICE, at, {size, stride}, "An animation table has the wrong stride");
}

// The rows one step takes from a table of the batch.
struct row_range {
    uint32_t first;
    uint32_t count;
};

void require_range(row_range rows, uint32_t limit, where at) {
    const uint64_t end = uint64_t{rows.first} + rows.count;
    if (end > limit)
        refuse(KHAOZ_ANIMATION_REASON_RANGE, at, {limit, end}, "An animation range ends outside its table");
}

void require_capacity(uint32_t first, size_t count, uint32_t capacity, const void* out, where at) {
    const uint64_t end = uint64_t{first} + count;
    if (end > capacity || (count != 0 && out == nullptr))
        refuse(KHAOZ_ANIMATION_REASON_CAPACITY, at, {end, out == nullptr ? 0 : capacity},
               "An animation output is too short", KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
}

void require_batch(const khaoz_animation_batch& batch) {
    if (batch.size != sizeof(khaoz_animation_batch))
        refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR},
               {sizeof(khaoz_animation_batch), batch.size}, "The animation batch has the wrong size");
    if (batch.version != KHAOZ_ANIMATION_DESCRIPTOR_VERSION)
        refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR},
               {KHAOZ_ANIMATION_DESCRIPTOR_VERSION, batch.version}, "The animation batch has an unknown version");
    require_table(batch.steps, batch.step_count, KHAOZ_ANIMATION_FIELD_STEPS);
    require_stride(batch.step_stride, sizeof(khaoz_animation_step), batch.step_count, {KHAOZ_ANIMATION_FIELD_STEPS});
    require_table(batch.layers, batch.layer_count, KHAOZ_ANIMATION_FIELD_LAYERS);
    require_stride(batch.layer_stride, sizeof(khaoz_animation_layer), batch.layer_count,
                   {KHAOZ_ANIMATION_FIELD_LAYERS});
    require_table(batch.order, batch.order_count, KHAOZ_ANIMATION_FIELD_ORDER);
    require_table(batch.actions, batch.action_count, KHAOZ_ANIMATION_FIELD_ACTIONS);
    require_stride(batch.action_stride, sizeof(khaoz_animation_action), batch.action_count,
                   {KHAOZ_ANIMATION_FIELD_ACTIONS});
    require_table(batch.poses, batch.pose_count, KHAOZ_ANIMATION_FIELD_POSES);
}

void require_step(const khaoz_animation_batch& batch, const khaoz_animation_step& step, uint32_t index) {
    const where at{KHAOZ_ANIMATION_FIELD_STEPS, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index};
    if ((step.operation != KHAOZ_ANIMATION_ADVANCE && step.operation != KHAOZ_ANIMATION_EVALUATE) ||
        (step.source != KHAOZ_ANIMATION_SOURCE_PLAYER && step.source != KHAOZ_ANIMATION_SOURCE_STACK) ||
        (step.outputs & ~output_bits) != 0)
        refuse(KHAOZ_ANIMATION_REASON_RANGE, at, {output_bits, step.outputs},
               "An animation step asks for no known work");

    require_range({step.first_layer, step.layer_count}, batch.layer_count,
                  {KHAOZ_ANIMATION_FIELD_LAYERS, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index});
    require_range({step.first_order, step.order_count}, batch.order_count,
                  {KHAOZ_ANIMATION_FIELD_ORDER, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index});
    require_range({step.first_action, step.action_count}, batch.action_count,
                  {KHAOZ_ANIMATION_FIELD_ACTIONS, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index});
    for (uint32_t place = 0; place < step.order_count; ++place) {
        const uint32_t layer = batch.order[step.first_order + place];
        if (layer >= step.layer_count)
            refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_ORDER, place, KHAOZ_ANIMATION_NONE, index},
                   {step.layer_count, layer}, "The layer order names no layer of the step");
    }
    for (uint32_t row = 0; row < step.action_count; ++row) {
        const uint32_t layer = batch.actions[step.first_action + row].layer;
        if (layer != KHAOZ_ANIMATION_NONE && layer >= step.layer_count)
            refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_ACTIONS, row, KHAOZ_ANIMATION_NONE, index},
                   {step.layer_count, layer}, "An action names no layer of the step");
    }
}

// Claims every animator of the batch, or refuses before any of them moves.
void claim_animators(const khaoz_animation_batch& batch, workspace& work) {
    auto& tokens = registry::shared();
    for (uint32_t index = 0; index < batch.step_count; ++index) {
        const khaoz_animation_step& step = work.steps[index];
        const where at{KHAOZ_ANIMATION_FIELD_ANIMATOR, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index};
        work.bound.push_back({tokens.get<animator_data>(step.animator, token_kind::animator, at), {}});
        bound_step& bound = work.bound.back();
        bound.skeleton = tokens.get<skeleton_data>(
            bound.animator->skeleton, token_kind::skeleton,
            {KHAOZ_ANIMATION_FIELD_SKELETON, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index});
        work.seen.push_back(bound.animator.get());
    }

    std::ranges::sort(work.seen);
    if (std::ranges::adjacent_find(work.seen) != work.seen.end())
        refuse(KHAOZ_ANIMATION_REASON_DUPLICATE_ANIMATOR, {KHAOZ_ANIMATION_FIELD_ANIMATOR}, {},
               "A batch steps one animator twice");

    for (uint32_t index = 0; index < batch.step_count; ++index) {
        animator_data& animator = *work.bound[index].animator;
        const khaoz_animation_step& step = work.steps[index];
        const where at{KHAOZ_ANIMATION_FIELD_ANIMATOR, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index};
        if (animator.busy.test_and_set(std::memory_order_acquire))
            refuse(KHAOZ_ANIMATION_REASON_BUSY, at, {0, 0, step.animator}, "An animator is already stepping",
                   KHAOZ_ERROR_FAULTED);
        work.claimed.push_back(&animator);
        if (step.revision != animator.revision)
            refuse(KHAOZ_ANIMATION_REASON_STALE_REVISION, at, {animator.revision, step.revision, step.animator},
                   "An animator has moved since the caller saw it");
    }
}

void pose_player(const khaoz_animation_step& step, const bound_step& bound, workspace& work, uint32_t index) {
    animator_data& animator = *bound.animator;
    const skeleton_data& skeleton = *bound.skeleton;
    const khaoz_animation_player& player = step.player;
    const auto clip_of = [&](khaoz_animation_token token, uint32_t row) {
        const where at{KHAOZ_ANIMATION_FIELD_CLIP, row, KHAOZ_ANIMATION_NONE, index};
        work.clip = registry::shared().get<clip_data>(token, token_kind::clip, at);
        if (work.clip->node_limit > skeleton.rest.size())
            refuse(KHAOZ_ANIMATION_REASON_RANGE, at, {skeleton.rest.size(), work.clip->node_limit, token},
                   "A clip poses a node the skeleton does not have");
    };

    clip_of(player.to_clip, 0);
    sample(skeleton, *work.clip, player.to_time, animator.math, animator.next_locals);
    if ((player.flags & KHAOZ_ANIMATION_PLAYER_BLENDING) == 0 || !(player.blend < 1.0F))
        return;
    clip_of(player.from_clip, 1);
    animator.layer_scratch.resize(skeleton.rest.size());
    sample(skeleton, *work.clip, player.from_time, animator.math, animator.layer_scratch);
    blend_from(animator.layer_scratch, player.blend, animator.math, animator.next_locals);
}

void pose_stack(const khaoz_animation_batch& batch, const khaoz_animation_step& step, const bound_step& bound,
                workspace& work, uint32_t index) {
    animator_data& animator = *bound.animator;
    const skeleton_data& skeleton = *bound.skeleton;
    const auto nodes = static_cast<uint32_t>(skeleton.rest.size());
    static_assert(sizeof(pose) == sizeof(khaoz_animation_pose));
    const auto read_poses = [&](uint32_t first, std::span<pose> out, uint32_t row) {
        require_range({first, nodes}, batch.pose_count,
                      {KHAOZ_ANIMATION_FIELD_POSES, row, KHAOZ_ANIMATION_NONE, index});
        if (nodes != 0)
            std::memcpy(static_cast<void*>(out.data()), batch.poses + first, size_t{nodes} * sizeof(pose));
    };

    if (step.first_base == KHAOZ_ANIMATION_NONE)
        std::ranges::copy(skeleton.rest, animator.next_locals.begin());
    else
        read_poses(step.first_base, animator.next_locals, KHAOZ_ANIMATION_NONE);

    // The first half holds the layer's sample, the second its additive reference.
    animator.layer_scratch.resize(size_t{nodes} * 2U);
    const std::span<pose> sampled(animator.layer_scratch.data(), nodes);
    const std::span<pose> reference(animator.layer_scratch.data() + nodes, nodes);
    for (uint32_t place = 0; place < step.order_count; ++place) {
        const uint32_t row = batch.order[step.first_order + place];
        const khaoz_animation_layer& layer = work.layers[step.first_layer + row];
        if (layer.weight <= 0.0F)
            continue;

        const where at{KHAOZ_ANIMATION_FIELD_CLIP, row, KHAOZ_ANIMATION_NONE, index};
        work.clip = registry::shared().get<clip_data>(layer.clip, token_kind::clip, at);
        if (work.clip->node_limit > nodes)
            refuse(KHAOZ_ANIMATION_REASON_RANGE, at, {nodes, work.clip->node_limit, layer.clip},
                   "A clip poses a node the skeleton does not have");
        layer_input input{sampled, {}, nullptr, layer.weight};
        if (layer.mask != 0) {
            const where mask_at{KHAOZ_ANIMATION_FIELD_MASK, row, KHAOZ_ANIMATION_NONE, index};
            work.mask = registry::shared().get<mask_data>(layer.mask, token_kind::mask, mask_at);
            if (work.mask->weights.size() < nodes)
                refuse(KHAOZ_ANIMATION_REASON_RANGE, mask_at, {nodes, work.mask->weights.size(), layer.mask},
                       "A mask is shorter than the skeleton");
            input.mask = work.mask.get();
        }
        sample(skeleton, *work.clip, layer.time, animator.math, sampled);
        if (layer.mode == KHAOZ_ANIMATION_LAYER_ADDITIVE) {
            read_poses(layer.first_reference, reference, row);
            input.reference = reference;
        }
        composite(input, animator.math, animator.next_locals);
    }
}

void compute(const khaoz_animation_batch& batch, workspace& work, uint32_t index) {
    khaoz_animation_step& step = work.steps[index];
    const bound_step& bound = work.bound[index];
    animator_data& animator = *bound.animator;
    const skeleton_data& skeleton = *bound.skeleton;

    if (step.operation == KHAOZ_ANIMATION_ADVANCE) {
        if (step.source == KHAOZ_ANIMATION_SOURCE_PLAYER)
            advance_player(step.player, step.dt, step.speed_multiplier);
        else
            advance_stack({work.layers.data() + step.first_layer, step.layer_count},
                          {batch.order + step.first_order, step.order_count},
                          {work.actions.data() + step.first_action, step.action_count}, step.dt);
    }

    // The next vectors keep their size from step to step, so a warm step fills nothing it is about to overwrite.
    if (step.outputs == 0) {
        animator.next_locals.clear();
        animator.next_world.clear();
        animator.next_joints.clear();
        return;
    }

    const size_t nodes = skeleton.rest.size();
    const where locals_at{KHAOZ_ANIMATION_FIELD_LOCALS, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index};
    const where palette_at{KHAOZ_ANIMATION_FIELD_PALETTE, KHAOZ_ANIMATION_NONE, KHAOZ_ANIMATION_NONE, index};
    if ((step.outputs & KHAOZ_ANIMATION_OUTPUT_LOCALS) != 0)
        require_capacity(step.first_local, nodes, batch.local_capacity, batch.locals, locals_at);
    if ((step.outputs & KHAOZ_ANIMATION_OUTPUT_PALETTE) != 0)
        require_capacity(step.first_joint, skeleton.joints.size(), batch.joint_capacity, batch.palette, palette_at);

    animator.next_locals.resize(nodes);
    if (step.source == KHAOZ_ANIMATION_SOURCE_PLAYER)
        pose_player(step, bound, work, index);
    else
        pose_stack(batch, step, bound, work, index);
    if ((step.outputs & KHAOZ_ANIMATION_OUTPUT_PALETTE) != 0) {
        animator.next_world.resize(nodes);
        animator.next_joints.resize(skeleton.joints.size());
        compose(skeleton, animator.next_locals, animator.math, animator.next_world, animator.next_joints);
    } else {
        animator.next_world.clear();
        animator.next_joints.clear();
    }
}

// Cannot fail: every output was measured by compute.
void commit(const khaoz_animation_batch& batch, workspace& work) noexcept {
    for (uint32_t index = 0; index < batch.step_count; ++index) {
        khaoz_animation_step& step = work.steps[index];
        animator_data& animator = *work.bound[index].animator;
        animator.locals.swap(animator.next_locals);
        animator.world.swap(animator.next_world);
        animator.joints.swap(animator.next_joints);
        step.revision = ++animator.revision;
        if ((step.outputs & KHAOZ_ANIMATION_OUTPUT_LOCALS) != 0 && !animator.locals.empty())
            std::memcpy(batch.locals + step.first_local, animator.locals.data(), animator.locals.size() * sizeof(pose));
        if ((step.outputs & KHAOZ_ANIMATION_OUTPUT_PALETTE) != 0 && !animator.joints.empty())
            std::memcpy(batch.palette + size_t{step.first_joint} * 16U, animator.joints.data(),
                        animator.joints.size() * sizeof(matrix));
    }
    if (batch.step_count != 0)
        std::memcpy(batch.steps, work.steps.data(), work.steps.size() * sizeof(khaoz_animation_step));
    if (batch.layer_count != 0)
        std::memcpy(batch.layers, work.layers.data(), work.layers.size() * sizeof(khaoz_animation_layer));
    if (batch.action_count != 0)
        std::memcpy(batch.actions, work.actions.data(), work.actions.size() * sizeof(khaoz_animation_action));
}

} // namespace

void step_batch(const khaoz_animation_batch& batch) {
    require_batch(batch);
    thread_local workspace work;
    const release_workspace releasing{work};

    work.steps.assign(batch.steps, batch.steps + batch.step_count);
    work.layers.assign(batch.layers, batch.layers + batch.layer_count);
    work.actions.assign(batch.actions, batch.actions + batch.action_count);
    for (uint32_t index = 0; index < batch.step_count; ++index)
        require_step(batch, work.steps[index], index);
    claim_animators(batch, work);
    for (uint32_t index = 0; index < batch.step_count; ++index)
        compute(batch, work, index);
    commit(batch, work);
}

} // namespace khaoz::render::animation
