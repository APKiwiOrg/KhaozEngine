#pragma once

#include "resources.hpp"

namespace khaoz::metal {

inline uint32_t caller_offset(const set_binding& bound, uint32_t binding) noexcept {
    return bound.set->layout->elements[binding].dynamic_offset != 0 ? bound.offset : 0;
}

struct bound_buffer_argument {
    const bound_resource& resource;
    const std::shared_ptr<buffer>& target;
    uint64_t offset;
};

inline bound_buffer_argument buffer_argument(const set_binding& bound, uint32_t binding, uint32_t segment) {
    const auto& resource = bound.set->bindings[binding];
    const auto& value = std::get<std::shared_ptr<buffer>>(resource.object);
    const auto offset = uint64_t{value->stride} * segment + resource.window.offset + caller_offset(bound, binding);
    return {resource, value, offset};
}

// The sets a recording has bound, next to the ones its encoder's argument tables already hold.
class argument_sets {
  public:
    enum class change : uint8_t { none, offset, set };

    const set_binding& operator[](uint32_t slot) const noexcept { return bound_[slot]; }
    void bind(uint32_t slot, set_binding next) noexcept { bound_[slot] = std::move(next); }
    void forget_emitted() noexcept { emitted_.fill({}); }

    change changed(uint32_t slot) const noexcept {
        if (bound_[slot].set != emitted_[slot].set)
            return change::set;
        return bound_[slot].offset != emitted_[slot].offset ? change::offset : change::none;
    }

    void mark_emitted() noexcept {
        for (uint32_t slot = 0; slot < bound_.size(); ++slot)
            if (changed(slot) != change::none)
                emitted_[slot] = bound_[slot];
    }

  private:
    std::array<set_binding, set_limit> bound_;
    std::array<set_binding, set_limit> emitted_;
};

template <class Emit> void changed_runs(std::span<const argument_slot> slots, const argument_sets& sets, Emit emit) {
    const auto rebound = [&](const argument_slot& slot) {
        return sets.changed(slot.set) == argument_sets::change::set;
    };
    while (!slots.empty()) {
        if (!rebound(slots.front())) {
            slots = slots.subspan(1);
            continue;
        }
        std::size_t length = 1;
        while (length < slots.size() && slots[length].index == slots.front().index + length && rebound(slots[length]))
            ++length;
        emit(slots.first(length), NS::Range{slots.front().index, length});
        slots = slots.subspan(length);
    }
}

template <class Buffers, class Offset, class Textures, class Samplers> struct argument_sink {
    Buffers buffers;
    Offset buffer_offset;
    Textures textures;
    Samplers samplers;
};

template <class Sink>
void emit_stage_arguments(const stage_arguments& arguments, const argument_sets& sets, uint32_t segment, Sink sink) {
    for (const auto& slot : arguments.buffers) {
        const auto& bound = sets[slot.set];
        if (sets.changed(slot.set) == argument_sets::change::offset &&
            bound.set->layout->elements[slot.binding].dynamic_offset != 0)
            sink.buffer_offset(buffer_argument(bound, slot.binding, segment).offset, slot.index);
    }
    changed_runs(arguments.buffers, sets, [&](auto slots, auto range) {
        std::array<const MTL::Buffer*, buffer_argument_limit> objects{};
        std::array<NS::UInteger, buffer_argument_limit> offsets{};
        for (std::size_t i = 0; i < slots.size(); ++i) {
            const auto& slot = slots[i];
            const auto argument = buffer_argument(sets[slot.set], slot.binding, segment);
            objects[i] = argument.target->storage.get();
            offsets[i] = argument.offset;
        }
        sink.buffers(objects.data(), offsets.data(), range);
    });
    changed_runs(arguments.textures, sets, [&](auto slots, auto range) {
        std::array<const MTL::Texture*, 128> objects{};
        for (std::size_t i = 0; i < slots.size(); ++i) {
            const auto& slot = slots[i];
            objects[i] =
                std::get<std::shared_ptr<texture>>(sets[slot.set].set->bindings[slot.binding].object)->image.get();
        }
        sink.textures(objects.data(), range);
    });
    changed_runs(arguments.samplers, sets, [&](auto slots, auto range) {
        std::array<const MTL::SamplerState*, 16> objects{};
        for (std::size_t i = 0; i < slots.size(); ++i) {
            const auto& slot = slots[i];
            objects[i] =
                std::get<std::shared_ptr<sampler>>(sets[slot.set].set->bindings[slot.binding].object)->state.get();
        }
        sink.samplers(objects.data(), range);
    });
}

} // namespace khaoz::metal
