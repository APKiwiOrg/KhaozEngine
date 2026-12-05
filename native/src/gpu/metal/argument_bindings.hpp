#pragma once

#include "resources.hpp"

namespace khaoz::metal {

using resource_sets = std::array<set_binding, set_limit>;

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

template <class Emit> void contiguous_runs(std::span<const argument_slot> slots, Emit emit) {
    while (!slots.empty()) {
        std::size_t length = 1;
        while (length < slots.size() && slots[length].index == slots.front().index + length)
            ++length;
        emit(slots.first(length), NS::Range{slots.front().index, length});
        slots = slots.subspan(length);
    }
}

template <class Buffers, class Textures, class Samplers> struct argument_sink {
    Buffers buffers;
    Textures textures;
    Samplers samplers;
};

template <class Sink>
void emit_stage_arguments(const stage_arguments& arguments, const resource_sets& sets, uint32_t segment, Sink sink) {
    contiguous_runs(arguments.buffers, [&](auto slots, auto range) {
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
    contiguous_runs(arguments.textures, [&](auto slots, auto range) {
        std::array<const MTL::Texture*, 128> objects{};
        for (std::size_t i = 0; i < slots.size(); ++i) {
            const auto& slot = slots[i];
            objects[i] =
                std::get<std::shared_ptr<texture>>(sets[slot.set].set->bindings[slot.binding].object)->image.get();
        }
        sink.textures(objects.data(), range);
    });
    contiguous_runs(arguments.samplers, [&](auto slots, auto range) {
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
