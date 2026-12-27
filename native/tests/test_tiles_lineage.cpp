#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "worldstore_checks.hpp"

#include <ostream>

namespace {
using namespace khaoz::test;

TEST_CASE("PatchUsesOnlyThePreviousPublicationLineage" * doctest::test_suite("tiles_lineage")) {
    OwnedWorldDocument owner, other;
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.tag = static_cast<uint8_t>(KHAOZ_TILES_TRUSTED_LIVE);
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    const auto apply = [&](auto writer) {
        REQUIRE(khaoz_tiles_apply_patch(writer, &patch, &info, &refusal) == KHAOZ_OK);
    };
    apply(other.token);
    REQUIRE_FALSE(refusal.present);
    const auto foreign = info;
    const auto other_head = head_generation(other.token);
    REQUIRE(with_hostile_fp([&] { return khaoz_tiles_apply_patch(foreign.lineage, &patch, &info, &refusal); }) ==
            KHAOZ_ERROR_WRONG_KIND);
    khaoz_tiles_canonical_desc canonical{};
    canonical.byte_size = sizeof(canonical);
    canonical.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    canonical.canonical.byte_size = sizeof(canonical.canonical);
    canonical.canonical.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    REQUIRE(with_hostile_fp([&] { return khaoz_tiles_set_canonical(foreign.lineage, &canonical, &refusal); }) ==
            KHAOZ_ERROR_WRONG_KIND);
    CHECK(head_generation(other.token) == other_head);
    CHECK(head_generation(owner.token) == 0);
    const auto deny = [&](khaoz_tiles_admission_reason reason) {
        const auto before = head_generation(owner.token);
        apply(owner.token);
        REQUIRE(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(refusal.has_reason == 1);
        CHECK(refusal.reason == reason);
        CHECK(info.lineage == 0);
        CHECK(head_generation(owner.token) == before);
    };
    patch.lineage = foreign.lineage;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = 0;
    apply(owner.token);
    REQUIRE_FALSE(refusal.present);
    const auto first = info;
    REQUIRE(first.generation != 0);
    REQUIRE(first.generation == foreign.generation);
    REQUIRE(first.lineage != 0);
    REQUIRE(first.lineage != foreign.lineage);
    deny(KHAOZ_TILES_STALE_BASE);
    patch.expected_base = first.generation;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = foreign.lineage;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = first.lineage;
    apply(owner.token);
    REQUIRE_FALSE(refusal.present);
    CHECK(info.lineage == first.lineage);
    CHECK(info.generation == first.generation);
}

} // namespace
