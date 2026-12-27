#include "sha256.hpp"

#include "hacl_sha256.h"
#include "sha256_internal.hpp"

#include <algorithm>
#include <atomic>
#include <bit>
#include <stdexcept>

#if defined(__APPLE__)
#include <TargetConditionals.h>
#endif

#if defined(__linux__) && !defined(__ANDROID__) && defined(__aarch64__)
#include <sys/auxv.h>
#endif

#if defined(_WIN32) && defined(_M_X64)
#include <intrin.h>
#elif defined(__linux__) && !defined(__ANDROID__) && defined(__x86_64__)
#include <cpuid.h>
#endif

namespace khaoz::worlddata {
namespace {

using detail::sha256_backend;

#if (defined(__linux__) && !defined(__ANDROID__) && (defined(__aarch64__) || defined(__x86_64__))) ||                  \
    (defined(_WIN32) && defined(_M_X64))
sha256_backend detect_sha256_backend() noexcept {
#if defined(__aarch64__)
    constexpr unsigned long required = HWCAP_ASIMD | HWCAP_SHA2;
    if (std::endian::native == std::endian::little && (getauxval(AT_HWCAP) & required) == required)
        return sha256_backend::arm_sha2;
#elif defined(_WIN32)
    constexpr auto sse_features = (1U << 9U) | (1U << 19U);
    constexpr auto sha_feature = 1U << 29U;
    std::array<int, 4> registers{};
    __cpuid(registers.data(), 0);
    if (registers[0] >= 7) {
        __cpuid(registers.data(), 1);
        if ((static_cast<unsigned>(registers[2]) & sse_features) == sse_features) {
            __cpuidex(registers.data(), 7, 0);
            if ((static_cast<unsigned>(registers[1]) & sha_feature) != 0)
                return sha256_backend::x86_sha;
        }
    }
#else
    unsigned eax{}, ebx{}, ecx{}, edx{};
    constexpr unsigned sse_features = bit_SSSE3 | bit_SSE4_1;
    if (__get_cpuid(1, &eax, &ebx, &ecx, &edx) && (ecx & sse_features) == sse_features &&
        __get_cpuid_count(7, 0, &eax, &ebx, &ecx, &edx) && (ebx & bit_SHA) != 0)
        return sha256_backend::x86_sha;
#endif
    return sha256_backend::portable;
}

enum class sha256_probe : std::uint8_t { pending, running, portable, arm_sha2, x86_sha };
constinit std::atomic<sha256_probe> sha256_selection{sha256_probe::pending};
static_assert(decltype(sha256_selection)::is_always_lock_free);

sha256_backend probe_sha256_once() noexcept {
    auto selection = sha256_selection.load(std::memory_order_relaxed);
    if (selection == sha256_probe::pending &&
        sha256_selection.compare_exchange_strong(selection, sha256_probe::running, std::memory_order_relaxed)) {
        const auto backend = detect_sha256_backend();
        const auto resolved = backend == sha256_backend::arm_sha2  ? sha256_probe::arm_sha2
                              : backend == sha256_backend::x86_sha ? sha256_probe::x86_sha
                                                                   : sha256_probe::portable;
        sha256_selection.store(resolved, std::memory_order_relaxed);
        return backend;
    }
    if (selection == sha256_probe::arm_sha2)
        return sha256_backend::arm_sha2;
    if (selection == sha256_probe::x86_sha)
        return sha256_backend::x86_sha;
    // Calls racing the feature probe can use the portable backend without waiting.
    return sha256_backend::portable;
}
#endif

template <typename UInt> void store_sha256_word(std::span<std::byte, sizeof(UInt)> bytes, UInt value) noexcept {
    for (auto index = bytes.size(); index != 0; --index) {
        bytes[index - 1] = static_cast<std::byte>(value & 0xffU);
        value >>= 8U;
    }
}

[[maybe_unused]] digest256 hash_accelerated(std::span<const std::byte> input,
                                            detail::sha256_compress compress) noexcept {
    constexpr auto block_bytes = detail::sha256_block_bytes;
    constexpr auto length_bytes = sizeof(std::uint64_t);
    detail::sha256_state state{0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
                               0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
    const auto tail_size = input.size() % block_bytes;
    const auto full_size = input.size() - tail_size;
    if (full_size != 0)
        compress(state, input.first(full_size));

    std::array<std::byte, 2 * block_bytes> padding{};
    std::ranges::copy(input.last(tail_size), padding.begin());
    padding[tail_size] = std::byte{0x80};
    const auto padded_size = tail_size < block_bytes - length_bytes ? block_bytes : padding.size();
    auto tail = std::span(padding).first(padded_size);
    store_sha256_word(tail.last<length_bytes>(), static_cast<std::uint64_t>(input.size()) * 8U);
    compress(state, tail);

    digest256 digest{};
    for (std::size_t index = 0; index < state.size(); ++index) {
        constexpr auto word_bytes = sizeof(std::uint32_t);
        store_sha256_word(std::span(digest).subspan(index * word_bytes).first<word_bytes>(), state[index]);
    }
    return digest;
}

} // namespace

detail::sha256_backend detail::selected_sha256_backend() noexcept {
#if defined(__APPLE__) && TARGET_OS_OSX && defined(__aarch64__)
    return sha256_backend::arm_sha2;
#elif (defined(__linux__) && !defined(__ANDROID__) && (defined(__aarch64__) || defined(__x86_64__))) ||                \
    (defined(_WIN32) && defined(_M_X64))
    return probe_sha256_once();
#else
    return sha256_backend::portable;
#endif
}

void detail::check_sha256_length(std::uint64_t length) {
    if (length >= (std::uint64_t{1} << 61u))
        throw std::length_error("SHA-256 input length exceeds its bit count");
}

digest256 sha256(std::span<const std::byte> input) {
    detail::check_sha256_length(input.size());
#if defined(__aarch64__) && (defined(__APPLE__) || defined(__linux__))
    if (detail::selected_sha256_backend() == sha256_backend::arm_sha2)
        return hash_accelerated(input, detail::compress_sha256_arm);
#elif defined(__x86_64__) || defined(_M_X64)
    if (detail::selected_sha256_backend() == sha256_backend::x86_sha)
        return hash_accelerated(input, detail::compress_sha256_x86);
#endif
    digest256 digest{};
    khaoz_hacl_sha256(input.data(), input.size(), digest.data(), false);
    return digest;
}

} // namespace khaoz::worlddata
