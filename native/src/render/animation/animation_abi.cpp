#include "abi/abi_guard.hpp"
#include "evaluate.hpp"
#include "failure.hpp"
#include "khaoz/khaoz_animation.h"
#include "registry.hpp"
#include "step.hpp"

#include <cstddef>
#include <cstring>
#include <memory>
#include <new>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::render::animation;

// Every entry goes through here: refusal is cleared first and filled for a refused call or a failed allocation.
template <class Action> khaoz_status enter(khaoz_animation_refusal* refusal, Action&& action) noexcept {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        try {
            action();
            return KHAOZ_OK;
        } catch (const failure& refused) {
            if (refusal != nullptr)
                *refusal = refused.details();
            khaoz::abi::set_last_error(refused.what());
            return refused.status();
        } catch (const std::bad_alloc& error) {
            if (refusal != nullptr)
                refusal->reason = KHAOZ_ANIMATION_REASON_HOST_ALLOCATION;
            khaoz::abi::set_last_error(error.what());
            return KHAOZ_ERROR_OUT_OF_MEMORY;
        }
    });
}

template <class T> const T& required(const T* value, uint32_t field) {
    if (value == nullptr)
        refuse(KHAOZ_ANIMATION_REASON_ARGUMENT, {field}, {}, "A required animation argument is null");
    return *value;
}

template <class T> T& required_output(T* value, uint32_t field) {
    if (value == nullptr)
        refuse(KHAOZ_ANIMATION_REASON_ARGUMENT, {field}, {}, "A required animation output is null");
    *value = {};
    return *value;
}

template <class Read, class Desc>
khaoz_status create(const Desc* desc, khaoz_animation_token* token, khaoz_animation_refusal* refusal, token_kind kind,
                    Read read) noexcept {
    return enter(refusal, [&] {
        khaoz_animation_token& output = required_output(token, KHAOZ_ANIMATION_FIELD_DESCRIPTOR);
        auto data = read(required(desc, KHAOZ_ANIMATION_FIELD_DESCRIPTOR));
        using data_type = std::remove_const_t<typename decltype(data)::element_type>;
        output = registry::shared().insert(kind, std::const_pointer_cast<data_type>(std::move(data)));
    });
}

template <class Read, class Desc>
khaoz_status replace(khaoz_animation_token token, const Desc* desc, khaoz_animation_refusal* refusal, token_kind kind,
                     uint32_t field, Read read) noexcept {
    return enter(refusal, [&] {
        auto data = read(required(desc, KHAOZ_ANIMATION_FIELD_DESCRIPTOR));
        using data_type = std::remove_const_t<typename decltype(data)::element_type>;
        registry::shared().replace(token, kind, std::const_pointer_cast<data_type>(std::move(data)), {field});
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_animation_skeleton_create(const khaoz_animation_skeleton_desc* desc,
                                                        khaoz_animation_token* skeleton,
                                                        khaoz_animation_refusal* refusal) {
    return create(desc, skeleton, refusal, token_kind::skeleton, read_skeleton);
}

khaoz_status KHAOZ_CALL khaoz_animation_skeleton_replace(khaoz_animation_token skeleton,
                                                         const khaoz_animation_skeleton_desc* desc,
                                                         khaoz_animation_refusal* refusal) {
    return replace(skeleton, desc, refusal, token_kind::skeleton, KHAOZ_ANIMATION_FIELD_SKELETON, read_skeleton);
}

khaoz_status KHAOZ_CALL khaoz_animation_clip_create(const khaoz_animation_clip_desc* desc, khaoz_animation_token* clip,
                                                    khaoz_animation_refusal* refusal) {
    return create(desc, clip, refusal, token_kind::clip, read_clip);
}

khaoz_status KHAOZ_CALL khaoz_animation_clip_replace(khaoz_animation_token clip, const khaoz_animation_clip_desc* desc,
                                                     khaoz_animation_refusal* refusal) {
    return replace(clip, desc, refusal, token_kind::clip, KHAOZ_ANIMATION_FIELD_CLIP, read_clip);
}

khaoz_status KHAOZ_CALL khaoz_animation_mask_create(const khaoz_animation_mask_desc* desc, khaoz_animation_token* mask,
                                                    khaoz_animation_refusal* refusal) {
    return create(desc, mask, refusal, token_kind::mask, read_mask);
}

khaoz_status KHAOZ_CALL khaoz_animation_animator_create(const khaoz_animation_animator_desc* desc,
                                                        khaoz_animation_token* animator,
                                                        khaoz_animation_refusal* refusal) {
    return enter(refusal, [&] {
        khaoz_animation_token& output = required_output(animator, KHAOZ_ANIMATION_FIELD_ANIMATOR);
        const auto& values = required(desc, KHAOZ_ANIMATION_FIELD_DESCRIPTOR);
        if (values.size != sizeof(values))
            refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR},
                   {sizeof(values), values.size}, "An animation descriptor has the wrong size");
        if (values.version != KHAOZ_ANIMATION_DESCRIPTOR_VERSION)
            refuse(KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION, {KHAOZ_ANIMATION_FIELD_DESCRIPTOR},
                   {KHAOZ_ANIMATION_DESCRIPTOR_VERSION, values.version},
                   "An animation descriptor has an unknown version");
        // The animator keeps the token, so it names a live skeleton from the start.
        registry::shared().find(values.skeleton, token_kind::skeleton, {KHAOZ_ANIMATION_FIELD_SKELETON});
        output = registry::shared().insert(
            token_kind::animator, std::make_shared<animator_data>(values.skeleton, lanes::form_for(values.fused != 0)));
    });
}

khaoz_status KHAOZ_CALL khaoz_animation_release(khaoz_animation_token token, khaoz_animation_refusal* refusal) {
    return enter(refusal, [&] { registry::shared().release(token); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_animation_sample(khaoz_animation_token skeleton, khaoz_animation_token clip, float time,
                                               uint32_t fused, khaoz_animation_pose* poses, uint32_t capacity,
                                               khaoz_animation_refusal* refusal) {
    return enter(refusal, [&] {
        auto& tokens = registry::shared();
        const auto bones = tokens.get<skeleton_data>(skeleton, token_kind::skeleton, {KHAOZ_ANIMATION_FIELD_SKELETON});
        const auto keys = tokens.get<clip_data>(clip, token_kind::clip, {KHAOZ_ANIMATION_FIELD_CLIP});
        const size_t nodes = bones->rest.size();
        if (keys->node_limit > nodes)
            refuse(KHAOZ_ANIMATION_REASON_RANGE, {KHAOZ_ANIMATION_FIELD_CLIP}, {nodes, keys->node_limit, clip},
                   "A clip poses a node the skeleton does not have");
        if (nodes > capacity || (nodes != 0 && poses == nullptr))
            refuse(KHAOZ_ANIMATION_REASON_CAPACITY, {KHAOZ_ANIMATION_FIELD_LOCALS},
                   {nodes, poses == nullptr ? 0 : capacity}, "An animation output is too short",
                   KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        static_assert(sizeof(pose) == sizeof(khaoz_animation_pose) && alignof(pose) == alignof(khaoz_animation_pose));
        // The two pose types share a layout but no object, so the result is copied. A warm thread allocates nothing.
        static thread_local std::vector<pose> sampled;
        sampled.resize(nodes);
        sample(*bones, *keys, time, lanes::form_for(fused != 0), sampled);
        if (nodes != 0)
            std::memcpy(poses, sampled.data(), nodes * sizeof(pose));
    });
}

khaoz_status KHAOZ_CALL khaoz_animation_step_batch(const khaoz_animation_batch* batch,
                                                   khaoz_animation_refusal* refusal) {
    return enter(refusal, [&] { step_batch(required(batch, KHAOZ_ANIMATION_FIELD_DESCRIPTOR)); });
}
