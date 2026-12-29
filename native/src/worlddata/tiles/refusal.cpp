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
constexpr uint16_t last_field = KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR;
constexpr uint32_t field_header_bytes = 8;

template <std::unsigned_integral T> void write_le(std::span<uint8_t>& bytes, T value) noexcept {
    for (auto& byte : bytes.first<sizeof(T)>()) {
        byte = static_cast<uint8_t>(value);
        value = static_cast<T>(uint32_t{value} >> 8u);
    }
    bytes = bytes.subspan(sizeof(T));
}

bool valid_summary(const khaoz_tiles_refusal& summary) noexcept {
    if (summary.family == KHAOZ_TILES_FAMILY_WORLD &&
        (summary.has_reason != 1 || summary.reason > KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH))
        return false;
    if (summary.family == KHAOZ_TILES_FAMILY_WRITE &&
        (summary.reason == 0 || summary.reason > KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING))
        return false;

    const auto scalars = summary.scalar_presence;
    return summary.present == 1 && summary.family >= KHAOZ_TILES_FAMILY_WORLD &&
           summary.family <= KHAOZ_TILES_FAMILY_WRITE && summary.has_reason <= 1 &&
           (summary.has_reason != 0 || summary.reason == 0) && summary.reserved == 0 && summary.reserved2 == 0 &&
           summary.detail == 0 && (scalars & ~scalar_mask) == 0 &&
           ((scalars & KHAOZ_TILES_HAS_REGION) != 0 || (summary.rx == 0 && summary.rz == 0)) &&
           ((scalars & KHAOZ_TILES_HAS_PLANE) != 0 || summary.plane == 0) &&
           ((scalars & KHAOZ_TILES_HAS_OBJECT_ID) != 0 || summary.object_id == 0);
}

constexpr uint8_t declared_wire_type(uint16_t tag) noexcept {
    switch (tag) {
    case KHAOZ_TILES_FIELD_SOURCE:
    case KHAOZ_TILES_FIELD_FIELD:
    case KHAOZ_TILES_FIELD_EXPECTED_HASH:
    case KHAOZ_TILES_FIELD_ACTUAL_HASH:
    case KHAOZ_TILES_FIELD_FIRST_SOURCE:
    case KHAOZ_TILES_FIELD_WORLD_DIRECTORY:
    case KHAOZ_TILES_FIELD_ARCHETYPE_ID:
    case KHAOZ_TILES_FIELD_MARKER_NAME:
    case KHAOZ_TILES_FIELD_LAYER_NAME:
    case KHAOZ_TILES_FIELD_RESOURCE_NAME:
    case KHAOZ_TILES_FIELD_WORLD_ID:
    case KHAOZ_TILES_FIELD_PREFAB_NAME:
    case KHAOZ_TILES_FIELD_MATERIAL_NAME:
    case KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_NAME:
    case KHAOZ_TILES_FIELD_TEXTURE_PATH:
    case KHAOZ_TILES_FIELD_COLOUR_TEXT:
    case KHAOZ_TILES_FIELD_MIN_FIELD:
    case KHAOZ_TILES_FIELD_MAX_FIELD:
    case KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME:
    case KHAOZ_TILES_FIELD_EXPECTED_MAGIC:
    case KHAOZ_TILES_FIELD_MESH_ROOT:
    case KHAOZ_TILES_FIELD_RESOLVED_MESH_ROOT:
    case KHAOZ_TILES_FIELD_WAIVER_TAG:
    case KHAOZ_TILES_FIELD_RULE_NAME:
    case KHAOZ_TILES_FIELD_TAG:
    case KHAOZ_TILES_FIELD_LAYER_ID:
    case KHAOZ_TILES_FIELD_PARAM_NAME:
        return KHAOZ_TILES_WIRE_UTF8;
    case KHAOZ_TILES_FIELD_SCHEMA_FIELDS:
    case KHAOZ_TILES_FIELD_SCHEMA_FINDINGS:
    case KHAOZ_TILES_FIELD_INNER_CAUSE:
    case KHAOZ_TILES_FIELD_ARCHETYPE_IDS:
    case KHAOZ_TILES_FIELD_ISSUES:
    case KHAOZ_TILES_FIELD_OVERLAPS:
    case KHAOZ_TILES_FIELD_REQUIRED_TOOLS:
    case KHAOZ_TILES_FIELD_DISK_ADDED_REGIONS:
    case KHAOZ_TILES_FIELD_DISK_REMOVED_REGIONS:
    case KHAOZ_TILES_FIELD_DISK_CHANGED_REGIONS:
        return KHAOZ_TILES_WIRE_ROWS;
    case KHAOZ_TILES_FIELD_TILE_X:
    case KHAOZ_TILES_FIELD_TILE_Z:
    case KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT:
    case KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT:
    case KHAOZ_TILES_FIELD_COLLISION_KIND:
    case KHAOZ_TILES_FIELD_PLANE_COUNT:
    case KHAOZ_TILES_FIELD_FORMAT_VERSION:
    case KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION:
    case KHAOZ_TILES_FIELD_MIGRATION_FROM:
    case KHAOZ_TILES_FIELD_MIGRATION_TO:
    case KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT:
    case KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT:
    case KHAOZ_TILES_FIELD_ISSUE_COUNT:
    case KHAOZ_TILES_FIELD_WIDTH:
    case KHAOZ_TILES_FIELD_HEIGHT:
    case KHAOZ_TILES_FIELD_ACTUAL_COUNT:
    case KHAOZ_TILES_FIELD_EXPECTED_COUNT:
    case KHAOZ_TILES_FIELD_MATERIAL_COUNT:
    case KHAOZ_TILES_FIELD_MAXIMUM_MATERIAL_COUNT:
    case KHAOZ_TILES_FIELD_EXPECTED_WIDTH:
    case KHAOZ_TILES_FIELD_EXPECTED_HEIGHT:
    case KHAOZ_TILES_FIELD_CHARACTER_INDEX:
    case KHAOZ_TILES_FIELD_SURFACE_INDEX:
    case KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX:
    case KHAOZ_TILES_FIELD_MAX_VALUE:
    case KHAOZ_TILES_FIELD_BYTE_OFFSET:
    case KHAOZ_TILES_FIELD_BITS_PER_SAMPLE:
    case KHAOZ_TILES_FIELD_RULE_COUNT:
    case KHAOZ_TILES_FIELD_RULE_INDEX:
    case KHAOZ_TILES_FIELD_TAG_COUNT:
    case KHAOZ_TILES_FIELD_TAG_INDEX:
    case KHAOZ_TILES_FIELD_LAYER_INDEX:
    case KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT:
    case KHAOZ_TILES_FIELD_ARCHETYPE_COUNT:
    case KHAOZ_TILES_FIELD_ARCHETYPE_INDEX:
        return KHAOZ_TILES_WIRE_I32;
    case KHAOZ_TILES_FIELD_REQUIRED_BYTE_COUNT:
    case KHAOZ_TILES_FIELD_AVAILABLE_BYTE_COUNT:
    case KHAOZ_TILES_FIELD_PARSED_VALUE:
    case KHAOZ_TILES_FIELD_SAMPLE_COUNT:
    case KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT:
    case KHAOZ_TILES_FIELD_LIMIT:
    case KHAOZ_TILES_FIELD_ACTUAL:
    case KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR:
        return KHAOZ_TILES_WIRE_I64;
    case KHAOZ_TILES_FIELD_MATERIAL_ID:
    case KHAOZ_TILES_FIELD_REFERENCE_MATERIAL_ID:
    case KHAOZ_TILES_FIELD_CHARACTER:
    case KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID:
        return KHAOZ_TILES_WIRE_U16;
    case KHAOZ_TILES_FIELD_TILE_SIZE:
    case KHAOZ_TILES_FIELD_VALUE:
    case KHAOZ_TILES_FIELD_MINIMUM:
    case KHAOZ_TILES_FIELD_MAXIMUM:
    case KHAOZ_TILES_FIELD_FROM_DEGREES:
    case KHAOZ_TILES_FIELD_TO_DEGREES:
    case KHAOZ_TILES_FIELD_CELL_SIZE:
    case KHAOZ_TILES_FIELD_TOLERANCE:
    case KHAOZ_TILES_FIELD_ORIGIN_X:
    case KHAOZ_TILES_FIELD_ORIGIN_Z:
    case KHAOZ_TILES_FIELD_SPACING:
    case KHAOZ_TILES_FIELD_SCALE_MIN:
    case KHAOZ_TILES_FIELD_SCALE_MAX:
    case KHAOZ_TILES_FIELD_ROOT_OFFSET:
    case KHAOZ_TILES_FIELD_DOOR_CLEARANCE:
    case KHAOZ_TILES_FIELD_EDGE_FADE:
    case KHAOZ_TILES_FIELD_WEIGHT:
    case KHAOZ_TILES_FIELD_TOTAL_WEIGHT:
        return KHAOZ_TILES_WIRE_F32;
    case KHAOZ_TILES_FIELD_FROM_IS_DEFAULT:
    case KHAOZ_TILES_FIELD_TO_IS_DEFAULT:
    case KHAOZ_TILES_FIELD_DISK_OTHER_MANIFEST:
    case KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE:
        return KHAOZ_TILES_WIRE_BOOL;
    case KHAOZ_TILES_FIELD_ACTUAL_MAGIC:
        return KHAOZ_TILES_WIRE_BYTES;
    case KHAOZ_TILES_FIELD_ACTUAL_REGION:
        return KHAOZ_TILES_WIRE_REGION_COORD;
    case KHAOZ_TILES_FIELD_TILE:
        return KHAOZ_TILES_WIRE_TILE_COORD;
    default:
        return 0;
    }
}

static_assert([] {
    for (uint16_t tag = 1; tag <= last_field; ++tag) {
        if (declared_wire_type(tag) == 0)
            return false;
    }
    return true;
}());

bool valid_field_payload(const refusal_field& field) noexcept {
    const auto declared = declared_wire_type(field.tag);
    const bool matches =
        field.type == declared || (declared == KHAOZ_TILES_WIRE_UTF8 && field.type == KHAOZ_TILES_WIRE_RAW_UTF16_LE);
    return matches && valid_payload(field.type, field.present, field.bytes);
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
        if (field.tag < 1 || field.tag > last_field || seen.test(field.tag) || !valid_field_payload(field))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        seen.set(field.tag);
        encoded_size += field_header_bytes + static_cast<uint32_t>(field.bytes.size());
    }

    bytes.resize(encoded_size);
    std::span<uint8_t> remaining{bytes};
    write_le(remaining, static_cast<uint32_t>(fields.size()));
    for (const auto& field : fields) {
        if (remaining.size() < field_header_bytes || field.bytes.size() > remaining.size() - field_header_bytes)
            return KHAOZ_ERROR_INTERNAL;
        write_le(remaining, field.tag);
        write_le(remaining, field.type);
        write_le(remaining, static_cast<uint8_t>(field.present));
        write_le(remaining, static_cast<uint32_t>(field.bytes.size()));
        std::ranges::copy(field.bytes, remaining.begin());
        remaining = remaining.subspan(field.bytes.size());
    }
    return remaining.empty() ? KHAOZ_OK : KHAOZ_ERROR_INTERNAL;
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
    if (!owner)
        return KHAOZ_ERROR_STALE_HANDLE;
    required = static_cast<uint32_t>(owner->size());
    if (dst.size() < required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    std::ranges::copy(*owner, dst.begin());
    return KHAOZ_OK;
}

khaoz_status release_detail(khaoz_worldstore_token token) { return details.erase(token); }

reserved_refusal_detail::~reserved_refusal_detail() {
    if (token_ != 0)
        static_cast<void>(details.erase(token_));
}

khaoz_status reserved_refusal_detail::reserve(std::size_t capacity) {
    bytes_ = std::make_shared<refusal_bytes>();
    bytes_->reserve(capacity);
    return details.insert({}, token_);
}

void reserved_refusal_detail::publish(khaoz_tiles_refusal& reply, std::span<const refusal_field> fields) {
    if (token_ == 0 || !valid_summary(reply) || encode_detail(fields, *bytes_) != KHAOZ_OK)
        return;
    if (details.fill_reserved(token_, bytes_) == KHAOZ_OK)
        reply.detail = std::exchange(token_, 0);
}

} // namespace khaoz::worlddata::tiles
