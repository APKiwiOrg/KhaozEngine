#include "tiles_format_replay.hpp"

#include "common/fp_scope.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/region_rows.hpp"

#include <ostream>

namespace khaoz::worlddata::tiles::trace {
namespace {

const uint8_t* data_of(std::string_view value) {
    const void* data = value.data();
    return static_cast<const uint8_t*>(data);
}

std::string residency(const tile_command& step, std::string_view operations) {
    document owner;
    manifest header;
    header.format_version = 1;
    header.plane_count = 1;
    region_block original, edited;
    refusal_detail error;
    const auto canonical = step.canonical.original;
    const auto moved = step.canonical.edited;
    REQUIRE(decode_region_body(step.scope, {canonical, "gate", {}}, 1, original, error) == KHAOZ_OK);
    REQUIRE(decode_region_body(step.scope, {moved, "gate", {}}, 1, edited, error) == KHAOZ_OK);
    header.markers = test::copy_region_markers<std::optional<manifest_marker>>(original);

    khaoz_tiles_publication_info info{};
    const auto publish = [&](std::string_view live, std::string_view unloaded, uint8_t cause) {
        header.regions.emplace();
        if (!unloaded.empty())
            header.regions->push_back(manifest_region{0, 0, digest_hex(sha256(std::as_bytes(std::span(unloaded))))});
        const auto metadata = encode_manifest_rows(header);
        const auto body = live.empty() ? std::string{} : encode_region_rows(live == moved ? edited : original);
        khaoz_tiles_patch_region row{};
        row.action = static_cast<uint8_t>(live.empty() ? KHAOZ_TILES_REMOVE : KHAOZ_TILES_UPSERT);
        row.source_action = static_cast<uint8_t>(unloaded.empty() ? KHAOZ_TILES_REMOVE : KHAOZ_TILES_UPSERT);
        row.cause = cause;
        if (!live.empty()) {
            row.rows = data_of(body);
            row.row_bytes = static_cast<uint32_t>(body.size());
            row.canonical = data_of(live);
            row.canonical_bytes = static_cast<uint32_t>(live.size());
        }
        khaoz_tiles_patch_desc patch{};
        patch.byte_size = static_cast<uint32_t>(sizeof(patch));
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.lineage = info.lineage;
        patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
        patch.expected_base = owner.lease_current()->generation();
        patch.header = data_of(metadata);
        patch.header_bytes = static_cast<uint32_t>(metadata.size());
        patch.catalog_covered = patch.all_residents = patch.has_order_cause = 1;
        patch.catalog_action = KHAOZ_TILES_REMOVE;
        patch.order_cause = cause;
        patch.regions = &row;
        patch.region_count = 1;
        REQUIRE(apply_patch(owner, step.scope, {1, patch, info}, error) == KHAOZ_OK);
        REQUIRE_FALSE(error.admission_reason.has_value());
        REQUIRE(info.generation == owner.lease_current()->generation());
    };

    std::string_view live, saved = canonical;
    publish({}, saved, KHAOZ_WORLDSTORE_RESIDENCY);
    for (char action : operations) {
        switch (action) {
        case 'L':
            live = saved;
            publish(live, {}, KHAOZ_WORLDSTORE_RESIDENCY);
            break;
        case 'M':
            live = moved;
            publish(live, {}, KHAOZ_WORLDSTORE_EDIT);
            break;
        case 'S':
            saved = live;
            break;
        case 'U':
            if (live == saved) {
                header.markers =
                    test::copy_region_markers<std::optional<manifest_marker>>(live == moved ? edited : original);
                publish({}, saved, KHAOZ_WORLDSTORE_RESIDENCY);
            }
            break;
        case 'D':
            header.markers.emplace();
            publish({}, {}, KHAOZ_WORLDSTORE_EDIT);
            break;
        case 'R':
            publish(live, {}, KHAOZ_WORLDSTORE_EDIT);
            break;
        default:
            FAIL("Unknown residency operation");
        }
    }

    const auto snapshot = owner.lease_current();
    requirement req{};
    req.context.expected_lineage = info.lineage;
    req.operation = KHAOZ_TILES_MEMBERSHIP;
    const auto membership = admit(*snapshot, req);
    REQUIRE_FALSE(membership.reason.has_value());
    const auto* body = find_region(*snapshot, {});
    const auto* index = dynamic_cast<const tile_block<manifest>*>(snapshot->find(tile_key(manifest_kind)));
    REQUIRE(index != nullptr);
    const auto marker = index->value.find_marker(u"gate");
    const auto* source = dynamic_cast<const tile_block<source_hash>*>(snapshot->find(tile_key(source_kind)));
    std::optional<std::string> hash;
    if (source) {
        const auto units = required_row(ordinal_key(required_row(source->value.text)));
        hash.emplace();
        for (const auto unit : units) {
            REQUIRE(unit <= 0x7f);
            hash->push_back(static_cast<char>(unit));
        }
    }
    manifest_frame rows;
    rows.present_row(2, membership.value.membership == KHAOZ_TILES_RESIDENT);
    const auto marker_row = body ? marker_in(*body, 0) : nullptr;
    if (body && !marker_row)
        throw invalid_manifest_row{};
    rows.signed_word(4, marker_row ? std::optional(borrowed(marker_row).x) : std::nullopt);
    rows.signed_word(5, marker ? std::optional(marker->x) : std::nullopt);
    rows.text(6, hash);
    return rows.encode(step.input.step);
}

std::string observed(const tile_command& step) {
    const auto& input = step.input;
    const auto id = input.step;
    const auto get = [&](std::string_view key) {
        return step.entry.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(field_bits(input.payload) == get("input").string());
    const auto payload = copy_bytes(input.payload);
    const auto expected = copy_bytes(step.expected.bytes);
    switch (input.opcode) {
    case 1:
        return protocol(input);
    case 3:
    case 4: {
        const auto tag = input.opcode == 4 ? manifest_input_tag::migrated_original : manifest_input_tag::original;
        return replay_header(step.scope, id, {tag, get("nativeInput").string(), "world.json"}, expected);
    }
    case 5:
        return replay_metadata(step.scope, id, payload, expected);
    case 6:
        return replay_region(step.scope, id, payload, expected);
    case 7:
        return id < 6201 ? replay_schema(step.scope, id, payload, expected)
                         : replay_catalog(step.scope, id, payload, expected);
    case 8: {
        REQUIRE(input.payload.size() == 1);
        REQUIRE(std::to_integer<uint32_t>(input.payload.front()) == id - 7000);
        const auto canonical = get("liveCanonical");
        std::string frame_bytes;
        write_little(frame_bytes, id);
        return frame_bytes + replay_live(step.scope, id, unhex(get("liveInput").string()),
                                         canonical.kind() == json::value_kind::missing
                                             ? std::nullopt
                                             : std::optional(canonical.string()));
    }
    case 9:
        return replay_identity(step.expected, payload);
    case 11:
    case 12:
    case 13:
    case 14:
        return residency(step, payload);
    default:
        throw std::runtime_error("Unknown TileWorld replay opcode");
    }
}

} // namespace

void replay_format(const tile_command& step, row_sink& sink) { sink.append(step, observed(step)); }

} // namespace khaoz::worlddata::tiles::trace
