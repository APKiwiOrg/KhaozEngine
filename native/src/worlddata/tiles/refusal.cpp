#include "refusal.hpp"

#include "abi/tiles_handles.hpp"
#include "wire.hpp"

#include <algorithm>
#include <bitset>
#include <concepts>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {

namespace {

detail_handle_table<const refusal_bytes> details;
constexpr uint64_t scalar_mask =
    uint64_t{KHAOZ_TILES_HAS_REGION} | uint64_t{KHAOZ_TILES_HAS_PLANE} | uint64_t{KHAOZ_TILES_HAS_OBJECT_ID};
constexpr uint16_t last_field = KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT;
constexpr uint32_t field_header_bytes = 8;

template <std::unsigned_integral T> void append_le(refusal_bytes& bytes, T value) {
    for (unsigned i = 0; i < sizeof(T); ++i) {
        bytes.push_back(static_cast<uint8_t>(value));
        value = static_cast<T>(uint32_t{value} >> 8u);
    }
}

bool valid_summary(const khaoz_tiles_refusal& summary) noexcept {
    const auto scalars = summary.scalar_presence;
    return summary.present == 1 && summary.family >= KHAOZ_TILES_FAMILY_WORLD &&
           summary.family <= KHAOZ_TILES_FAMILY_INPUT_CONTRACT && summary.has_reason <= 1 &&
           (summary.has_reason != 0 || summary.reason == 0) && summary.reserved == 0 && summary.reserved2 == 0 &&
           summary.detail == 0 && (scalars & ~scalar_mask) == 0 &&
           ((scalars & KHAOZ_TILES_HAS_REGION) != 0 || (summary.rx == 0 && summary.rz == 0)) &&
           ((scalars & KHAOZ_TILES_HAS_PLANE) != 0 || summary.plane == 0) &&
           ((scalars & KHAOZ_TILES_HAS_OBJECT_ID) != 0 || summary.object_id == 0);
}

khaoz_status encode_detail(std::span<const refusal_field> fields, refusal_bytes& bytes) {
    if (fields.size() > last_field)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    uint32_t encoded_size = sizeof(uint32_t);
    std::bitset<last_field + 1> seen;
    for (const auto& field : fields) {
        constexpr auto limit = std::numeric_limits<uint32_t>::max();
        if (field.bytes.size() > limit || uint64_t{encoded_size} + field_header_bytes + field.bytes.size() > limit)
            return KHAOZ_ERROR_UNSUPPORTED;
        if (field.tag < 1 || field.tag > last_field || seen.test(field.tag) ||
            !valid_payload(field.type, field.present, field.bytes))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        seen.set(field.tag);
        encoded_size += field_header_bytes + static_cast<uint32_t>(field.bytes.size());
    }

    bytes.reserve(encoded_size);
    append_le(bytes, static_cast<uint32_t>(fields.size()));
    for (const auto& field : fields) {
        append_le(bytes, field.tag);
        bytes.push_back(field.type);
        bytes.push_back(field.present ? 1 : 0);
        append_le(bytes, static_cast<uint32_t>(field.bytes.size()));
        bytes.insert(bytes.end(), field.bytes.begin(), field.bytes.end());
    }
    return KHAOZ_OK;
}

} // namespace

refusal_owner allocate_detail(refusal_bytes&& bytes) { return std::make_shared<const refusal_bytes>(std::move(bytes)); }

khaoz_status build_refusal(khaoz_tiles_refusal& result, khaoz_tiles_refusal summary,
                           std::span<const refusal_field> fields, detail_allocator allocate) {
    result = {};
    if (!valid_summary(summary))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!fields.empty()) {
        refusal_bytes bytes;
        if (const auto status = encode_detail(fields, bytes); status != KHAOZ_OK)
            return status;
        if (const auto status = details.insert(allocate(std::move(bytes)), summary.detail); status != KHAOZ_OK)
            return status;
    }
    result = summary;
    return KHAOZ_OK;
}

khaoz_status read_detail(khaoz_worldstore_token token, std::span<uint8_t> dst, uint32_t& required) {
    refusal_owner owner;
    if (const auto status = details.acquire(token, owner); status != KHAOZ_OK)
        return status;
    required = static_cast<uint32_t>(owner->size());
    if (dst.size() < required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    std::ranges::copy(*owner, dst.begin());
    return KHAOZ_OK;
}

khaoz_status release_detail(khaoz_worldstore_token token) { return details.erase(token); }

} // namespace khaoz::worlddata::tiles
