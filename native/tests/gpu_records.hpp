#pragma once

#include "khaoz/khaoz_gpu.h"

namespace khaoz::gpu::test {

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

} // namespace khaoz::gpu::test
