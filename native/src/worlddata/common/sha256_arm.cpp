#include "sha256_internal.hpp"

#if defined(__aarch64__) && (defined(__APPLE__) || defined(__linux__))

#include <arm_neon.h>
#include <cstring>

#if defined(__clang__)
#define KHAOZ_ARM_SHA_TARGET [[gnu::target("sha2")]]
#else
#define KHAOZ_ARM_SHA_TARGET [[gnu::target("+sha2")]]
#endif

namespace khaoz::worlddata::detail {
namespace {

uint32x4_t load_sha_words(const std::byte* bytes) noexcept {
    uint8x16_t words{};
    std::memcpy(&words, bytes, sizeof(words));
    return vreinterpretq_u32_u8(vrev32q_u8(words));
}

KHAOZ_ARM_SHA_TARGET
uint32x4_t schedule_sha_words(uint32x4_t oldest, uint32x4_t second, uint32x4_t third, uint32x4_t newest) noexcept {
    return vsha256su1q_u32(vsha256su0q_u32(oldest, second), third, newest);
}

KHAOZ_ARM_SHA_TARGET
void sha_rounds(uint32x4_t& abcd, uint32x4_t& efgh, uint32x4_t words, std::size_t round) noexcept {
    const auto input = vaddq_u32(words, vld1q_u32(sha256_round_constants.data() + round));
    const auto previous_abcd = abcd;
    abcd = vsha256hq_u32(abcd, efgh, input);
    efgh = vsha256h2q_u32(efgh, previous_abcd, input);
}

} // namespace

KHAOZ_ARM_SHA_TARGET
void compress_sha256_arm(sha256_state& state, std::span<const std::byte> blocks) noexcept {
    auto abcd = vld1q_u32(state.data());
    auto efgh = vld1q_u32(state.data() + 4);
    for (std::size_t offset = 0; offset < blocks.size(); offset += sha256_block_bytes) {
        const auto* bytes = blocks.data() + offset;
        auto first = load_sha_words(bytes);
        auto second = load_sha_words(bytes + 16);
        auto third = load_sha_words(bytes + 32);
        auto fourth = load_sha_words(bytes + 48);
        const auto previous_abcd = abcd;
        const auto previous_efgh = efgh;

        sha_rounds(abcd, efgh, first, 0);
        sha_rounds(abcd, efgh, second, 4);
        sha_rounds(abcd, efgh, third, 8);
        sha_rounds(abcd, efgh, fourth, 12);
        for (std::size_t round = 16; round < sha256_round_constants.size(); round += 16) {
            first = schedule_sha_words(first, second, third, fourth);
            sha_rounds(abcd, efgh, first, round);
            second = schedule_sha_words(second, third, fourth, first);
            sha_rounds(abcd, efgh, second, round + 4);
            third = schedule_sha_words(third, fourth, first, second);
            sha_rounds(abcd, efgh, third, round + 8);
            fourth = schedule_sha_words(fourth, first, second, third);
            sha_rounds(abcd, efgh, fourth, round + 12);
        }
        abcd = vaddq_u32(abcd, previous_abcd);
        efgh = vaddq_u32(efgh, previous_efgh);
    }
    vst1q_u32(state.data(), abcd);
    vst1q_u32(state.data() + 4, efgh);
}

} // namespace khaoz::worlddata::detail

#undef KHAOZ_ARM_SHA_TARGET
#endif
