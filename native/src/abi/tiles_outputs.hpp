#pragma once

#include "worlddata/tiles/wire.hpp"

namespace khaoz::worlddata::tiles {

struct output_range {
    uintptr_t start, end;
    template <class T>
    explicit output_range(const T* ptr, size_t count = 1)
        : start(std::bit_cast<uintptr_t>(ptr)), end(start + count * sizeof(T)) {}
    bool intersects(output_range other) const {
        return start != end && other.start != other.end && start < other.end && other.start < end;
    }
};

template <class T> [[nodiscard]] bool clear_outputs(T* value, khaoz_tiles_refusal* refusal) noexcept {
    const bool valid = valid_span(value, 1);
    const bool other = valid_span(refusal, 1);
    if (valid)
        *value = {};
    if (other)
        *refusal = {};
    return valid && other && !output_range(value).intersects(output_range(refusal));
}

} // namespace khaoz::worlddata::tiles
