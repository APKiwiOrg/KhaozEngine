#include "abi_guard.hpp"
#include "abi_version.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/refusal.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worldstore_document.hpp"

#include <array>
#include <cstring>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct detail_fields {
    std::vector<refusal_field> entries;

    void bytes(uint16_t tag, uint8_t type, const void* ptr, size_t size) {
        entries.push_back({tag, type, true, {static_cast<const uint8_t*>(ptr), size}});
    }

    template <class T> void add(uint16_t tag, const std::optional<T>& value) {
        if (!value)
            return;
        if constexpr (std::is_same_v<T, std::string>)
            bytes(tag, KHAOZ_TILES_WIRE_UTF8, value->data(), value->size());
        else {
            static_assert(std::endian::native == std::endian::little);
            static_assert(row_codec::type_code<T> != row_codec::scalar::invalid);
            bytes(tag, static_cast<uint8_t>(row_codec::type_code<T>), &*value, sizeof(T));
        }
    }
};

template <class Range, class Encode> std::string schema_rows(const Range& entries, Encode encode) {
    std::string bytes;
    const auto word = [&](size_t value) {
        const auto n = row_codec::narrow(value);
        for (unsigned shift = 0; shift < 32; shift += 8)
            bytes.push_back(static_cast<char>((n >> shift) & 0xffU));
    };
    word(entries.size());
    for (const auto& entry : entries) {
        row_codec::writer writer;
        encode(writer, entry);
        auto row = writer.finish();
        word(row.size());
        bytes += row;
    }
    return bytes;
}

std::string coordinate_rows(std::span<const khaoz_tiles_region_coord> entries) {
    static_assert(std::endian::native == std::endian::little);
    std::string bytes;
    const auto word = [&](auto value) {
        const auto data = std::bit_cast<std::array<char, sizeof(value)>>(value);
        bytes.append(data.data(), data.size());
    };
    word(row_codec::narrow(entries.size()));
    for (const auto& entry : entries) {
        word(std::uint32_t{8});
        word(entry.rx);
        word(entry.rz);
    }
    return bytes;
}
} // namespace

khaoz_status khaoz::worlddata::tiles::input_result(khaoz_status status, const refusal_detail& error,
                                                   khaoz_tiles_refusal& out) {
    if (status != KHAOZ_ERROR_INVALID_ARGUMENT)
        return status;
    khaoz_tiles_refusal summary{};
    summary.present = summary.has_reason = 1;
    if (error.admission_reason) {
        summary.family = KHAOZ_TILES_FAMILY_ADMISSION;
        summary.reason = *error.admission_reason;
    } else if (error.reason) {
        summary.family = KHAOZ_TILES_FAMILY_WORLD;
        summary.reason = *error.reason;
    } else if (error.write_reason) {
        summary.family = KHAOZ_TILES_FAMILY_WRITE;
        summary.reason = *error.write_reason;
    } else if (error.untyped != refusal_detail::untyped_failure::none) {
        summary.family = KHAOZ_TILES_FAMILY_INPUT_CONTRACT;
        summary.reason = static_cast<uint32_t>(error.untyped);
    } else
        return status;
    if (error.rx && error.rz) {
        summary.scalar_presence |= KHAOZ_TILES_HAS_REGION;
        summary.rx = *error.rx;
        summary.rz = *error.rz;
    }
    if (error.plane) {
        summary.scalar_presence |= KHAOZ_TILES_HAS_PLANE;
        summary.plane = *error.plane;
    }
    if (error.object_id) {
        summary.scalar_presence |= KHAOZ_TILES_HAS_OBJECT_ID;
        summary.object_id = *error.object_id;
    }
    detail_fields detail;
    detail.add(KHAOZ_TILES_FIELD_SOURCE, error.source_name);
    detail.add(KHAOZ_TILES_FIELD_FIELD, error.field);
    detail.add(KHAOZ_TILES_FIELD_EXPECTED_HASH, error.expected_hash);
    if (error.expected_hash_units) {
        const auto& units = *error.expected_hash_units;
        detail.bytes(KHAOZ_TILES_FIELD_EXPECTED_HASH, KHAOZ_TILES_WIRE_RAW_UTF16_LE, units.data(),
                     units.size() * sizeof(char16_t));
    }
    detail.add(KHAOZ_TILES_FIELD_ACTUAL_HASH, error.actual_hash);
    detail.add(KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE, error.disk_region_comparable);
    detail.add(KHAOZ_TILES_FIELD_DISK_OTHER_MANIFEST, error.disk_other_manifest);
    std::array<std::string, 3> disk_rows;
    if (error.disk_region_comparable.value_or(false)) {
        disk_rows = {coordinate_rows(error.disk_added_regions), coordinate_rows(error.disk_removed_regions),
                     coordinate_rows(error.disk_changed_regions)};
        detail.bytes(KHAOZ_TILES_FIELD_DISK_ADDED_REGIONS, KHAOZ_TILES_WIRE_ROWS, disk_rows[0].data(),
                     disk_rows[0].size());
        detail.bytes(KHAOZ_TILES_FIELD_DISK_REMOVED_REGIONS, KHAOZ_TILES_WIRE_ROWS, disk_rows[1].data(),
                     disk_rows[1].size());
        detail.bytes(KHAOZ_TILES_FIELD_DISK_CHANGED_REGIONS, KHAOZ_TILES_WIRE_ROWS, disk_rows[2].data(),
                     disk_rows[2].size());
    }
    detail.add(KHAOZ_TILES_FIELD_FORMAT_VERSION, error.format_version);
    detail.add(KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION, error.supported_format_version);
    detail.add(KHAOZ_TILES_FIELD_MIGRATION_FROM, error.migration_from);
    detail.add(KHAOZ_TILES_FIELD_MIGRATION_TO, error.migration_to);
    detail.add(KHAOZ_TILES_FIELD_LIMIT, error.limit);
    detail.add(KHAOZ_TILES_FIELD_ACTUAL, error.actual);
    detail.add(KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR, error.file_system_error);
    detail.add(KHAOZ_TILES_FIELD_PLANE_COUNT, error.plane_count);
    detail.add(KHAOZ_TILES_FIELD_TILE_SIZE, error.tile_size);
    detail.add(KHAOZ_TILES_FIELD_PARAM_NAME, error.param_name);
    detail.add(KHAOZ_TILES_FIELD_LAYER_ID, error.layer_id);
    detail.add(KHAOZ_TILES_FIELD_ARCHETYPE_ID, error.archetype_id);
    detail.add(KHAOZ_TILES_FIELD_LAYER_INDEX, error.layer_index);
    detail.add(KHAOZ_TILES_FIELD_WIDTH, error.width);
    detail.add(KHAOZ_TILES_FIELD_HEIGHT, error.height);
    detail.add(KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT, error.maximum_sample_count);
    detail.add(KHAOZ_TILES_FIELD_ACTUAL_COUNT, error.actual_count);
    detail.add(KHAOZ_TILES_FIELD_EXPECTED_COUNT, error.expected_count);
    detail.add(KHAOZ_TILES_FIELD_SAMPLE_COUNT, error.sample_count);
    detail.add(KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT, error.foliage_expected_count);
    detail.add(KHAOZ_TILES_FIELD_ORIGIN_X, error.origin_x);
    detail.add(KHAOZ_TILES_FIELD_ORIGIN_Z, error.origin_z);
    detail.add(KHAOZ_TILES_FIELD_CELL_SIZE, error.cell_size);
    detail.add(KHAOZ_TILES_FIELD_SPACING, error.spacing);
    detail.add(KHAOZ_TILES_FIELD_SCALE_MIN, error.scale_min);
    detail.add(KHAOZ_TILES_FIELD_SCALE_MAX, error.scale_max);
    detail.add(KHAOZ_TILES_FIELD_ROOT_OFFSET, error.root_offset);
    detail.add(KHAOZ_TILES_FIELD_DOOR_CLEARANCE, error.door_clearance);
    detail.add(KHAOZ_TILES_FIELD_EDGE_FADE, error.edge_fade);
    detail.add(KHAOZ_TILES_FIELD_ARCHETYPE_COUNT, error.archetype_count);
    detail.add(KHAOZ_TILES_FIELD_ARCHETYPE_INDEX, error.archetype_index);
    detail.add(KHAOZ_TILES_FIELD_WEIGHT, error.weight);
    detail.add(KHAOZ_TILES_FIELD_TOTAL_WEIGHT, error.total_weight);
    detail.add(KHAOZ_TILES_FIELD_MATERIAL_ID, error.material_id);
    detail.add(KHAOZ_TILES_FIELD_MESH_ROOT, error.mesh_root);
    detail.add(KHAOZ_TILES_FIELD_WAIVER_TAG, error.waiver_tag);
    detail.add(KHAOZ_TILES_FIELD_RULE_NAME, error.rule_name);
    detail.add(KHAOZ_TILES_FIELD_TAG, error.tag);
    detail.add(KHAOZ_TILES_FIELD_MINIMUM, error.minimum);
    detail.add(KHAOZ_TILES_FIELD_MAXIMUM, error.maximum);
    detail.add(KHAOZ_TILES_FIELD_TOLERANCE, error.tolerance);
    detail.add(KHAOZ_TILES_FIELD_RULE_COUNT, error.rule_count);
    detail.add(KHAOZ_TILES_FIELD_RULE_INDEX, error.rule_index);
    detail.add(KHAOZ_TILES_FIELD_TAG_COUNT, error.tag_count);
    detail.add(KHAOZ_TILES_FIELD_TAG_INDEX, error.tag_index);
    detail.add(KHAOZ_TILES_FIELD_MARKER_NAME, error.marker_name);
    detail.add(KHAOZ_TILES_FIELD_LAYER_NAME, error.layer_name);
    detail.add(KHAOZ_TILES_FIELD_PREFAB_NAME, error.prefab_name);
    detail.add(KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT, error.actual_plane_count);
    detail.add(KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT, error.expected_plane_count);
    detail.add(KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT, error.actual_byte_count);
    detail.add(KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT, error.expected_byte_count);
    detail.add(KHAOZ_TILES_FIELD_FIRST_SOURCE, error.first_source_name);
    detail.add(KHAOZ_TILES_FIELD_MATERIAL_NAME, error.material_name);
    detail.add(KHAOZ_TILES_FIELD_COLLISION_KIND, error.collision_kind);
    detail.add(KHAOZ_TILES_FIELD_SURFACE_INDEX, error.surface_index);
    detail.add(KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX, error.collision_box_index);
    detail.add(KHAOZ_TILES_FIELD_VALUE, error.value);
    detail.add(KHAOZ_TILES_FIELD_MIN_FIELD, error.min_field);
    detail.add(KHAOZ_TILES_FIELD_MAX_FIELD, error.max_field);
    detail.add(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID, error.companion_material_id);
    detail.add(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME, error.companion_material_name);
    detail.add(KHAOZ_TILES_FIELD_FROM_DEGREES, error.from_degrees);
    detail.add(KHAOZ_TILES_FIELD_TO_DEGREES, error.to_degrees);
    detail.add(KHAOZ_TILES_FIELD_FROM_IS_DEFAULT, error.from_is_default);
    detail.add(KHAOZ_TILES_FIELD_TO_IS_DEFAULT, error.to_is_default);
    std::string fields, findings;
    if (error.reason == KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH) {
        fields = schema_rows(error.schema_fields, [](auto& writer, const auto& field) { writer.string(171, field); });
        findings = schema_rows(error.schema_findings, [](auto& writer, const auto& finding) {
            writer.string(173, finding.instance_location);
            writer.string(174, finding.keyword);
            writer.string(175, finding.property_name);
        });
        detail.bytes(KHAOZ_TILES_FIELD_SCHEMA_FIELDS, KHAOZ_TILES_WIRE_ROWS, fields.data(), fields.size());
        detail.bytes(KHAOZ_TILES_FIELD_SCHEMA_FINDINGS, KHAOZ_TILES_WIRE_ROWS, findings.data(), findings.size());
    }
    const std::array actual{error.actual_rx.value_or(0), error.actual_rz.value_or(0)};
    const std::array tile{error.tile_x.value_or(0), error.tile_z.value_or(0), error.tile_plane.value_or(0)};
    if (error.actual_rx)
        detail.bytes(KHAOZ_TILES_FIELD_ACTUAL_REGION, KHAOZ_TILES_WIRE_REGION_COORD, actual.data(), sizeof(actual));
    if (error.tile_x)
        detail.bytes(KHAOZ_TILES_FIELD_TILE, KHAOZ_TILES_WIRE_TILE_COORD, tile.data(), sizeof(tile));
    std::array<uint8_t, 13> cause{1, 0, 0, 0, 5, 0, 0, 0, static_cast<uint8_t>(error.cause)};
    if (error.cause != manifest_cause::none) {
        const auto inner = error.inner_reason.value_or(0);
        std::memcpy(cause.data() + 9, &inner, sizeof(inner));
        detail.bytes(KHAOZ_TILES_FIELD_INNER_CAUSE, KHAOZ_TILES_WIRE_ROWS, cause.data(), cause.size());
    }
    return build_refusal(out, summary, detail.entries);
}

namespace {
std::string_view view(const void* data, uint32_t size) {
    return size ? std::string_view(static_cast<const char*>(data), size) : std::string_view{};
}

template <class Input, class Read>
khaoz_status read_file(khaoz_worldstore_token token, const Input* input, khaoz_tiles_publication_info* info,
                       khaoz_tiles_refusal* refusal, Read read) {
    if (!clear_source_outputs(input, info, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (input->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;
    if (!input->path_bytes || !valid_span(input->path, input->path_bytes) || !valid_span(input->bytes, input->count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto source = view(input->path, input->path_bytes);
    if (!khaoz::abi::valid_utf8(source))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<registered_document> owner;
    if (auto status = acquire_document(token, owner); status != KHAOZ_OK)
        return status;
    refusal_detail error;
    auto status = read(*owner, view(input->bytes, input->count), source, error);
    return input_result(status, error, *refusal);
}

template <class B, class C, class Copy>
khaoz_status read_copy(khaoz_worldstore_token token, B* buffers, C* counts, khaoz_tiles_refusal* refusal, Copy copy) {
    if (!clear_copy_outputs(buffers, counts, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<const version> snapshot;
    if (auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
        return status;
    refusal_detail error;
    const auto status = copy(*snapshot, error);
    return input_result(status, error, *refusal);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_manifest(khaoz_worldstore_token token, const khaoz_tiles_manifest_desc* desc,
                                                  khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return read_file(token, desc, info, refusal,
                         [&](registered_document& owner, std::string_view bytes, std::string_view source,
                             refusal_detail& error) -> khaoz_status {
                             if (desc->reserved || desc->tag > KHAOZ_TILES_MIGRATED_ORIGINAL)
                                 return KHAOZ_ERROR_INVALID_ARGUMENT;
                             return stage_manifest(owner.data, scope, owner.lineage,
                                                   {static_cast<manifest_input_tag>(desc->tag), bytes, source}, *info,
                                                   error);
                         });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_original_region(khaoz_worldstore_token token,
                                                         const khaoz_tiles_region_input* input,
                                                         khaoz_tiles_publication_info* info,
                                                         khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return read_file(
            token, input, info, refusal,
            [&](registered_document& owner, std::string_view bytes, std::string_view source, refusal_detail& error) {
                return stage_region(owner.data, scope, owner.lineage,
                                    {bytes, source, {input->requested.rx, input->requested.rz}}, *info, error);
            });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_copy_manifest(khaoz_worldstore_token token, khaoz_tiles_manifest_buffers* buffers,
                                                  khaoz_tiles_manifest_counts* counts, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return read_copy(token, buffers, counts, refusal, [&](const version& snapshot, refusal_detail& error) {
            return copy_manifest(snapshot, *buffers, *counts, error);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_region(khaoz_worldstore_token token, khaoz_tiles_region_coord key,
                                                khaoz_tiles_region_buffers* buffers, khaoz_tiles_region_counts* counts,
                                                khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return read_copy(token, buffers, counts, refusal, [&](const version& snapshot, refusal_detail& error) {
            return copy_region(snapshot, {key.rx, key.rz}, *buffers, *counts, error);
        });
    });
}
