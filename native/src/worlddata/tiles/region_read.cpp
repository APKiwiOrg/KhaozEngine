#include "region_read.hpp"

#include "../common/ordinal_fold.hpp"
#include "byte_codec.hpp"
#include "common/fp_scope.hpp"

#include <span>
#include <variant>

namespace khaoz::worlddata::tiles {

khaoz_status parse_region(const fp::FpScope& scope, const region_input& input, const manifest_entry& entry,
                          std::int32_t planes, region_block& result, refusal_detail& refusal) {
    result = {};
    refusal = {};
    if (input.requested != region_coord{entry.rx, entry.rz} || planes < 1 ||
        (entry.hash && !std::holds_alternative<std::string>(*entry.hash)))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const auto actual = digest_hex(sha256(std::as_bytes(std::span(input.bytes))));
    const auto expected = file_text(entry.hash);
    if (!expected || folded_member_name(*expected) != actual) {
        refusal.reason = KHAOZ_TILES_REASON_REGION_HASH_MISMATCH;
        refusal.source_name.emplace(input.source_name);
        refusal.rx = entry.rx;
        refusal.rz = entry.rz;
        refusal.actual_hash = actual;
        refusal.expected_hash = expected;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return decode_region_body(scope, input, planes, result, refusal);
}

} // namespace khaoz::worlddata::tiles
