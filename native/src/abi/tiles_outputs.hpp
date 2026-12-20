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
template <class T>
[[nodiscard]] bool clear_outputs(T* value, khaoz_tiles_refusal* refusal,
                                 std::initializer_list<output_range> inputs = {}) noexcept {
    const bool valid = valid_span(value, 1);
    const bool other = valid_span(refusal, 1);
    const bool shared = valid && other && output_range(value).intersects(output_range(refusal));
    const auto writable = [&](bool usable, output_range target) {
        return usable && !shared &&
               std::ranges::none_of(inputs, [&](output_range input) { return target.intersects(input); });
    };
    const bool clear_value = writable(valid, output_range(value));
    const bool clear_refusal = writable(other, output_range(refusal));
    if (clear_value)
        *value = {};
    if (clear_refusal)
        *refusal = {};
    return clear_value && clear_refusal;
}

} // namespace khaoz::worlddata::tiles
