#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "worlddata/tiles/refusal.hpp"

#include <algorithm>
#include <array>
#include <cfenv>
#include <cstddef>
#include <cstring>
#include <new>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata::tiles;

constexpr auto abi_version = KHAOZ_NATIVE_ABI_VERSION;
constexpr uint32_t byte_view_size = sizeof(khaoz_tiles_byte_view);
constexpr khaoz_tiles_refusal missing_region{.present = 1,
                                             .family = KHAOZ_TILES_FAMILY_WORLD,
                                             .has_reason = 1,
                                             .reserved = 0,
                                             .reason = KHAOZ_TILES_REASON_REGION_MISSING,
                                             .scalar_presence = KHAOZ_TILES_HAS_REGION,
                                             .rx = 0,
                                             .rz = 0,
                                             .plane = 0,
                                             .reserved2 = 0,
                                             .object_id = 0,
                                             .detail = 0};
constexpr std::array<uint8_t, 3> source{'a', 0, 'b'};
constexpr refusal_field source_field{KHAOZ_TILES_FIELD_SOURCE, KHAOZ_TILES_WIRE_UTF8, true, source};

struct owned_detail {
    khaoz_tiles_refusal value{};

    ~owned_detail() {
        if (value.detail != 0)
            khaoz_tiles_release_refusal(value.detail);
    }
};

} // namespace

TEST_SUITE("tiles_wire") {
    TEST_CASE("ByteHashAcceptsCountedBytesAndRestoresHostileFp") {
        constexpr auto source_count = static_cast<uint32_t>(source.size());
        const khaoz_tiles_byte_view input{byte_view_size, abi_version, source.data(), source_count, 0};
        khaoz_tiles_digest256 result{};
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_upward_with_flush();
        const auto before = khaoz::test::observe_fp();
        const auto flags = khaoz::test::seed_fp_exceptions();

        REQUIRE(khaoz_tiles_hash_bytes(&input, &result) == KHAOZ_OK);
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
        const auto after = khaoz::test::observe_fp();
        CHECK(after.rounding == before.rounding);
        CHECK(after.midpoint == before.midpoint);
        CHECK(after.subnormal_input == before.subnormal_input);
        CHECK(after.subnormal_output == before.subnormal_output);

        constexpr std::array<uint8_t, 32> expected{
            0x59, 0xb2, 0x71, 0xae, 0x1b, 0xbc, 0xb1, 0xd3, 0x1d, 0x41, 0x92, 0x98, 0x17, 0xf4, 0xb1, 0x6f,
            0xb4, 0x39, 0xeb, 0x4f, 0x31, 0x52, 0x0b, 0x5a, 0xd1, 0xd5, 0xce, 0x98, 0x92, 0x0a, 0x71, 0x38,
        };
        CHECK(std::ranges::equal(result.bytes, expected));
    }

    TEST_CASE("InvalidHashDescriptorClearsDigest") {
        khaoz_tiles_byte_view input{byte_view_size, abi_version, nullptr, 0, 0};
        khaoz_tiles_digest256 digest{};
        REQUIRE(khaoz_tiles_hash_bytes(&input, &digest) == KHAOZ_OK);
        REQUIRE_FALSE(std::ranges::equal(digest.bytes, khaoz_tiles_digest256{}.bytes));

        SUBCASE("digest overlaps source bytes") {
            const auto before = digest.bytes[17];
            input.bytes = digest.bytes + 17;
            input.count = 1;
            CHECK(khaoz_tiles_hash_bytes(&input, &digest) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(digest.bytes[17] == before);
        }
        SUBCASE("digest overlaps descriptor") {
            alignas(khaoz_tiles_byte_view) std::array<std::byte, sizeof(digest)> storage{};
            std::memcpy(storage.data(), &input, sizeof(input));
            const auto before = storage;
            void* data = storage.data();
            CHECK(khaoz_tiles_hash_bytes(static_cast<khaoz_tiles_byte_view*>(data),
                                         static_cast<khaoz_tiles_digest256*>(data)) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(storage == before);
        }
        SUBCASE("disjoint invalid descriptor") {
            auto status = KHAOZ_ERROR_INVALID_ARGUMENT;
            SUBCASE("descriptor size") { --input.byte_size; }
            SUBCASE("descriptor version") {
                --input.abi_version;
                status = KHAOZ_ERROR_UNSUPPORTED;
            }
            SUBCASE("descriptor reserved bits") { input.reserved = 1; }
            SUBCASE("missing nonempty bytes") { input.count = 1; }

            CHECK(khaoz_tiles_hash_bytes(&input, &digest) == status);
            CHECK(std::ranges::equal(digest.bytes, khaoz_tiles_digest256{}.bytes));
        }
    }

    TEST_CASE("OwnedDetailIsAtomicAcrossSizingFillAndRelease") {
        std::array<uint8_t, 3> borrowed_source = source;
        const std::array<uint8_t, 2> malformed_text{0x00, 0xd8};
        const std::array<uint8_t, 4> expected_count{1, 0, 0, 0};
        const std::array<uint8_t, 8> foliage_expected_count{2, 0, 0, 0, 1, 0, 0, 0};
        const std::array fields{
            refusal_field{KHAOZ_TILES_FIELD_SOURCE, KHAOZ_TILES_WIRE_UTF8, true, borrowed_source},
            refusal_field{KHAOZ_TILES_FIELD_FIELD, KHAOZ_TILES_WIRE_UTF8, false, {}},
            refusal_field{KHAOZ_TILES_FIELD_EXPECTED_HASH, KHAOZ_TILES_WIRE_UTF8, true, {}},
            refusal_field{KHAOZ_TILES_FIELD_ACTUAL_HASH, KHAOZ_TILES_WIRE_RAW_UTF16_LE, true, malformed_text},
            refusal_field{KHAOZ_TILES_FIELD_EXPECTED_COUNT, KHAOZ_TILES_WIRE_I32, true, expected_count},
            refusal_field{KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT, KHAOZ_TILES_WIRE_I64, true, foliage_expected_count},
        };
        constexpr std::array<uint8_t, 69> expected{
            6, 0, 0,  0, 1, 0, 11, 1,   3, 0, 0,  0, 'a', 0, 'b', 2, 0,    11,   0,  0, 0, 0, 0,
            3, 0, 11, 1, 0, 0, 0,  0,   4, 0, 16, 1, 2,   0, 0,   0, 0x00, 0xd8, 37, 0, 7, 1, 4,
            0, 0, 0,  1, 0, 0, 0,  101, 0, 8, 1,  8, 0,   0, 0,   2, 0,    0,    0,  1, 0, 0, 0,
        };
        owned_detail refusal;
        REQUIRE(khaoz::abi::guard([&] { return build_refusal(refusal.value, missing_region, fields); }) == KHAOZ_OK);
        borrowed_source.fill('x');
        CHECK(refusal.value.present == 1);
        CHECK(refusal.value.has_reason == 1);
        CHECK(refusal.value.reason == 0);
        CHECK(refusal.value.reserved == 0);
        CHECK(refusal.value.reserved2 == 0);
        const auto detail = refusal.value.detail;
        REQUIRE(detail != 0);
        uint32_t required = 0;
        CHECK(khaoz_tiles_read_refusal(detail, nullptr, 0, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(required == expected.size());

        auto untouched = expected;
        untouched.fill(0xa5);
        auto dst = untouched;
        const auto capacity = static_cast<uint32_t>(dst.size());
        required = 0;
        CHECK(khaoz_tiles_read_refusal(detail, dst.data(), capacity - 1, &required) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(required == expected.size());
        CHECK(dst == untouched);
        REQUIRE(khaoz_tiles_read_refusal(detail, dst.data(), capacity, &required) == KHAOZ_OK);
        CHECK(required == expected.size());
        CHECK(dst == expected);

        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The byte span aliases the output word.
        auto* aliased = reinterpret_cast<uint8_t*>(&required);
        required = 0xa5a5a5a5U;
        CHECK(khaoz_tiles_read_refusal(detail, aliased, static_cast<uint32_t>(sizeof(required)), &required) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(required == 0xa5a5a5a5U);
        CHECK(khaoz_tiles_read_refusal(detail, aliased + 1, 1, &required) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(required == 0xa5a5a5a5U);
        CHECK(khaoz_tiles_read_refusal(detail, nullptr, 1, &required) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(required == 0);

        const auto wrong_kind = detail ^ (uint64_t{1} << 36u);
        required = 1;
        CHECK(khaoz_tiles_read_refusal(wrong_kind, dst.data(), capacity, &required) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(required == 0);
        CHECK(khaoz_tiles_release_refusal(wrong_kind) == KHAOZ_ERROR_WRONG_KIND);
        REQUIRE(khaoz_tiles_release_refusal(detail) == KHAOZ_OK);
        refusal.value.detail = 0;
        required = 1;
        CHECK(khaoz_tiles_read_refusal(detail, dst.data(), capacity, &required) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(required == 0);
        CHECK(dst == expected);
        CHECK(khaoz_tiles_release_refusal(detail) == KHAOZ_ERROR_STALE_HANDLE);

        const refusal_field wrong_width{KHAOZ_TILES_FIELD_EXPECTED_COUNT, KHAOZ_TILES_WIRE_I64, true,
                                        foliage_expected_count};
        owned_detail rejected{missing_region};
        const auto status = khaoz::abi::guard(
            [&] { return build_refusal(rejected.value, missing_region, std::span{&wrong_width, 1}); });
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        const khaoz_tiles_refusal empty{};
        CHECK(std::memcmp(&rejected.value, &empty, sizeof(empty)) == 0);
    }

    TEST_CASE("WorldRefusalRequiresAPresentDefinedReason") {
        const auto build_summary = [](owned_detail& refusal, const khaoz_tiles_refusal& summary) {
            return khaoz::abi::guard([&] { return build_refusal(refusal.value, summary, {}); });
        };

        owned_detail world;
        REQUIRE(build_summary(world, missing_region) == KHAOZ_OK);
        CHECK(world.value.present == 1);
        CHECK(world.value.has_reason == 1);
        CHECK(world.value.reason == 0);
        CHECK(world.value.detail == 0);

        auto no_admission_reason = missing_region;
        no_admission_reason.family = KHAOZ_TILES_FAMILY_ADMISSION;
        no_admission_reason.has_reason = 0;
        owned_detail admission;
        REQUIRE(build_summary(admission, no_admission_reason) == KHAOZ_OK);
        CHECK(admission.value.present == 1);
        CHECK(admission.value.has_reason == 0);

        auto invalid = missing_region;
        SUBCASE("reason absent") { invalid.has_reason = 0; }
        SUBCASE("reason undefined") { invalid.reason = 146; }
        owned_detail rejected{missing_region};
        CHECK(build_summary(rejected, invalid) == KHAOZ_ERROR_INVALID_ARGUMENT);
        const khaoz_tiles_refusal empty{};
        CHECK(std::memcmp(&rejected.value, &empty, sizeof(empty)) == 0);
    }

    TEST_CASE("FailedDetailAllocationLeavesNoPartialRefusal") {
        const khaoz::fp::FpScope scope;
        const auto fail = [](refusal_bytes&&) -> refusal_owner { throw std::bad_alloc(); };
        owned_detail refusal{missing_region};
        refusal.value.reason = 1;
        const auto status = khaoz::abi::guard(
            [&] { return build_refusal(refusal.value, missing_region, std::span{&source_field, 1}, fail); });
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        const khaoz_tiles_refusal empty{};
        CHECK(std::memcmp(&refusal.value, &empty, sizeof(empty)) == 0);
    }
}
