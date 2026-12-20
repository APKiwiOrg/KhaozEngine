#pragma once

#include "khaoz/khaoz_tiles.h"
#include "worlddata/tiles/wire.hpp"

#include <algorithm>
#include <initializer_list>

namespace khaoz::worlddata::tiles {

struct refusal_detail;
[[nodiscard]] khaoz_status input_result(khaoz_status status, const refusal_detail& error, khaoz_tiles_refusal& out);

struct output_range {
    uintptr_t start, end;
    template <class T>
    explicit output_range(const T* ptr, size_t count = 1)
        : start(std::bit_cast<uintptr_t>(ptr)), end(start + count * sizeof(T)) {}
    bool intersects(output_range other) const {
        return start != end && other.start != other.end && start < other.end && other.start < end;
    }
};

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

[[nodiscard]] inline bool clear_refusal(khaoz_tiles_refusal* refusal,
                                        std::initializer_list<output_range> inputs) noexcept {
    if (!valid_span(refusal, 1) ||
        std::ranges::any_of(inputs, [&](output_range input) { return output_range(refusal).intersects(input); }))
        return false;
    *refusal = {};
    return true;
}
} // namespace khaoz::worlddata::tiles
