#include "sha256_internal.hpp"

#if defined(__x86_64__) || defined(_M_X64)

#include <cstring>
#include <immintrin.h>

#if defined(_MSC_VER) && !defined(__clang__)
#define KHAOZ_X86_SHA_TARGET
#else
#define KHAOZ_X86_SHA_TARGET [[gnu::target("sha,ssse3,sse4.1")]]
#endif

namespace khaoz::worlddata::detail {
namespace {

__m128i load_sha_vector(const void* source) noexcept {
    __m128i vector{};
    std::memcpy(&vector, source, sizeof(vector));
    return vector;
}

KHAOZ_X86_SHA_TARGET
__m128i load_sha_words(const std::byte* bytes) noexcept {
    const auto big_endian = _mm_setr_epi8(3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12);
    return _mm_shuffle_epi8(load_sha_vector(bytes), big_endian);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The four words go by age, oldest first.
KHAOZ_X86_SHA_TARGET __m128i schedule_sha_words(__m128i oldest, __m128i second, __m128i third,
                                                __m128i newest) noexcept {
    const auto minus_seven = _mm_alignr_epi8(newest, third, 4);
    const auto partial = _mm_add_epi32(_mm_sha256msg1_epu32(oldest, second), minus_seven);
    return _mm_sha256msg2_epu32(partial, newest);
}

KHAOZ_X86_SHA_TARGET
void sha_rounds(__m128i& abef, __m128i& cdgh, __m128i words, std::size_t round) noexcept {
    const auto input = _mm_add_epi32(words, load_sha_vector(sha256_round_constants.data() + round));
    cdgh = _mm_sha256rnds2_epu32(cdgh, abef, input);
    abef = _mm_sha256rnds2_epu32(abef, cdgh, _mm_srli_si128(input, 8));
}

} // namespace

KHAOZ_X86_SHA_TARGET
void compress_sha256_x86(sha256_state& state, std::span<const std::byte> blocks) noexcept {
    constexpr int reverse_lanes = _MM_SHUFFLE(0, 1, 2, 3);
    const auto dcba = _mm_shuffle_epi32(load_sha_vector(state.data()), reverse_lanes);
    const auto hgfe = _mm_shuffle_epi32(load_sha_vector(state.data() + 4), reverse_lanes);
    // SHA256RNDS2 reads ABEF and CDGH from high to low lanes.
    auto abef = _mm_unpackhi_epi64(hgfe, dcba);
    auto cdgh = _mm_unpacklo_epi64(hgfe, dcba);
    for (std::size_t offset = 0; offset < blocks.size(); offset += sha256_block_bytes) {
        const auto* bytes = blocks.data() + offset;
        auto first = load_sha_words(bytes);
        auto second = load_sha_words(bytes + 16);
        auto third = load_sha_words(bytes + 32);
        auto fourth = load_sha_words(bytes + 48);
        const auto previous_abef = abef;
        const auto previous_cdgh = cdgh;

        sha_rounds(abef, cdgh, first, 0);
        sha_rounds(abef, cdgh, second, 4);
        sha_rounds(abef, cdgh, third, 8);
        sha_rounds(abef, cdgh, fourth, 12);
        for (std::size_t round = 16; round < sha256_round_constants.size(); round += 16) {
            first = schedule_sha_words(first, second, third, fourth);
            sha_rounds(abef, cdgh, first, round);
            second = schedule_sha_words(second, third, fourth, first);
            sha_rounds(abef, cdgh, second, round + 4);
            third = schedule_sha_words(third, fourth, first, second);
            sha_rounds(abef, cdgh, third, round + 8);
            fourth = schedule_sha_words(fourth, first, second, third);
            sha_rounds(abef, cdgh, fourth, round + 12);
        }
        abef = _mm_add_epi32(abef, previous_abef);
        cdgh = _mm_add_epi32(cdgh, previous_cdgh);
    }
    const auto abcd = _mm_shuffle_epi32(_mm_unpackhi_epi64(cdgh, abef), reverse_lanes);
    const auto efgh = _mm_shuffle_epi32(_mm_unpacklo_epi64(cdgh, abef), reverse_lanes);
    std::memcpy(state.data(), &abcd, sizeof(abcd));
    std::memcpy(state.data() + 4, &efgh, sizeof(efgh));
}

} // namespace khaoz::worlddata::detail

#undef KHAOZ_X86_SHA_TARGET
#endif
