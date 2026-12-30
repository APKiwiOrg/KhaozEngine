#pragma once

#include "abi/abi_version.hpp"
#include "khaoz/khaoz_tiles.h"
#include "worlddata/tiles/wire.hpp"

#include <algorithm>
#include <initializer_list>
#include <type_traits>

namespace khaoz::worlddata::tiles {

struct refusal_detail;
[[nodiscard]] khaoz_status input_result(khaoz_status status, const refusal_detail& error, khaoz_tiles_refusal& out);

struct output_range {
    uintptr_t start = 0;
    size_t bytes = 0;
    bool valid = true;

    output_range() = default;

    template <class T>
    explicit output_range(const T* ptr, size_t count = 1) noexcept
        : start(std::bit_cast<uintptr_t>(ptr)), bytes(ptr ? count * sizeof(T) : 0), valid(valid_span(ptr, count)) {}

    bool intersects(output_range other) const noexcept {
        if (bytes == 0 || other.bytes == 0)
            return false;
        return start < other.start ? other.start - start < bytes : start - other.start < other.bytes;
    }
};

template <class T> [[nodiscard]] bool sized_descriptor(const T* value) noexcept {
    return valid_span(value, 1) && value->byte_size == sizeof(T);
}

template <class T> [[nodiscard]] khaoz_status check_descriptor(const T* value) noexcept {
    if (!sized_descriptor(value))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return value->abi_version == current_abi_version() ? KHAOZ_OK : KHAOZ_ERROR_UNSUPPORTED;
}

// A typed write into storage shared with another argument ends that object's lifetime, so overlap is settled first.
template <class T, class Overlap>
[[nodiscard]] bool clear_disjoint_outputs(T* value, khaoz_tiles_refusal* refusal, Overlap overlaps_input) noexcept {
    const bool valid = valid_span(value, 1);
    const bool other = valid_span(refusal, 1);
    const bool shared = value && refusal && output_range(value).intersects(output_range(refusal));
    const auto writable = [&](bool usable, output_range target) {
        return usable && !shared && !overlaps_input(target);
    };
    const bool clear_value = writable(valid, output_range(value));
    const bool clear_refusal = writable(other, output_range(refusal));
    if (clear_value)
        *value = {};
    if (clear_refusal)
        *refusal = {};
    return clear_value && clear_refusal;
}

template <class T>
[[nodiscard]] bool clear_outputs(T* value, khaoz_tiles_refusal* refusal,
                                 std::initializer_list<output_range> inputs = {}) noexcept {
    return clear_disjoint_outputs(value, refusal, [&](output_range target) {
        return std::ranges::any_of(inputs, [&](output_range input) { return target.intersects(input); });
    });
}

template <class T> [[nodiscard]] bool clear_output(T* value, std::initializer_list<output_range> inputs) noexcept {
    if (!valid_span(value, 1) ||
        std::ranges::any_of(inputs, [&](output_range input) { return output_range(value).intersects(input); }))
        return false;
    *value = {};
    return true;
}

template <class Input>
[[nodiscard]] bool clear_source_outputs(const Input* source, khaoz_tiles_publication_info* info,
                                        khaoz_tiles_refusal* refusal) noexcept {
    const bool sized = sized_descriptor(source);
    output_range name, data;
    if (sized) {
        if constexpr (std::is_same_v<Input, khaoz_tiles_catalog_source>)
            name = output_range(source->name, source->name_bytes);
        else
            name = output_range(source->path, source->path_bytes);
        data = output_range(source->bytes, source->count);
    }
    return clear_outputs(info, refusal, {output_range(source), name, data}) && sized;
}

template <class Buffers, class Counts>
[[nodiscard]] bool clear_copy_outputs(const Buffers* buffers, Counts* counts, khaoz_tiles_refusal* refusal,
                                      const khaoz_tiles_read_context* context = nullptr) noexcept {
    const bool readable = valid_span(buffers, 1);
    const output_range descriptor(buffers), owner(context);
    output_range first, second;
    if (readable) {
        if constexpr (std::is_same_v<Buffers, khaoz_tiles_catalog_buffers>) {
            first = output_range(buffers->materials, buffers->material_capacity);
            second = output_range(buffers->archetypes, buffers->archetype_capacity);
        } else {
            first = output_range(buffers->rows, buffers->row_capacity);
            if constexpr (std::is_same_v<Buffers, khaoz_tiles_manifest_buffers>)
                second = output_range(buffers->loaded, buffers->loaded_capacity);
            else
                second = output_range(buffers->hash, buffers->hash_capacity);
        }
    }
    const auto valid = [&](output_range span) {
        return span.valid && !span.intersects(descriptor) && !span.intersects(owner);
    };
    const bool disjoint = readable && valid(first) && valid(second) && !first.intersects(second);
    return clear_outputs(counts, refusal, {descriptor, owner, first, second}) && disjoint;
}
} // namespace khaoz::worlddata::tiles
