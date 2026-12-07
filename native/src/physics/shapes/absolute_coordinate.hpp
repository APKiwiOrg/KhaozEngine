#pragma once

namespace khaoz::physics {

struct AbsoluteCoordinate {
    double head;
    double tail;

    static AbsoluteCoordinate sum(float a, float b) {
        // A binary64 sum can lose the smaller binary32 addend when their exponents are far apart.
        const double head = double(a) + b;
        const double offset = head - a;
        return {head, (double(a) - (head - offset)) + (double(b) - offset)};
    }

    bool operator==(const AbsoluteCoordinate&) const = default;
};

} // namespace khaoz::physics
