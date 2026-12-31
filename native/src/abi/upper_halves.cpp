#include "upper_halves.hpp"

#if defined(_M_X64) && !defined(__clang__)
#include <array>
#include <intrin.h>
#endif

namespace khaoz::abi {

#if defined(__x86_64__) || defined(_M_X64)
namespace {

// The system has to save the wide registers too.
bool ask_for_avx() noexcept {
#if defined(_M_X64) && !defined(__clang__)
    std::array<int, 4> registers{};
    __cpuid(registers.data(), 1);
    constexpr int needed = (1 << 27) | (1 << 28);
    return (registers[2] & needed) == needed && (_xgetbv(0) & 6U) == 6U;
#else
    // A static initializer can run before the one that fills this table.
    __builtin_cpu_init();
    return __builtin_cpu_supports("avx") != 0;
#endif
}

} // namespace

const bool processor_has_avx = ask_for_avx();
#endif

} // namespace khaoz::abi
