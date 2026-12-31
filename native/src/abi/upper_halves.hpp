#pragma once

#if defined(_M_X64) && !defined(__clang__)
#include <immintrin.h>
#endif

namespace khaoz::abi {

#if defined(__x86_64__) || defined(_M_X64)
extern const bool processor_has_avx;
#endif

// .NET 10 can enter with the upper halves in use, which slows SSE code beside the VEX code of the C library many times.
// No caller may rely on them after a call. Goes with .NET 12, https://github.com/dotnet/runtime/issues/133784
inline void clear_upper_halves() noexcept {
#if defined(_M_X64) && !defined(__clang__)
    if (processor_has_avx)
        _mm256_zeroupper();
#elif defined(__x86_64__)
    if (processor_has_avx)
        __asm__ volatile("vzeroupper");
#endif
}

} // namespace khaoz::abi
