#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/refusal.hpp"
#include "worldstore_document.hpp"

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

bool overlaps_patch(output_range output, const khaoz_tiles_patch_desc* desc) noexcept {
    if (output.intersects(output_range(desc)))
        return true;
    if (!sized_descriptor(desc))
        return false;
    const output_range regions(desc->regions, desc->region_count);
    if (output.intersects(output_range(desc->header, desc->header_bytes)) ||
        output.intersects(output_range(desc->catalog, desc->catalog_bytes)) || output.intersects(regions))
        return true;
    return regions.valid && std::ranges::any_of(std::span(desc->regions, desc->region_count), [&](const auto& row) {
               return output.intersects(output_range(row.rows, row.row_bytes)) ||
                      output.intersects(output_range(row.canonical, row.canonical_bytes)) ||
                      output.intersects(output_range(row.planes, row.plane_count));
           });
}

khaoz_tiles_refusal admission_failure(khaoz_tiles_admission_reason reason) {
    khaoz_tiles_refusal summary{};
    summary.present = summary.has_reason = 1;
    summary.family = KHAOZ_TILES_FAMILY_ADMISSION;
    summary.reason = reason;
    return summary;
}

khaoz_status denied(khaoz_tiles_refusal& out, khaoz_tiles_admission_reason reason, std::string_view field,
                    const requirement& req) {
    auto summary = admission_failure(reason);
    if (field.empty())
        return build_refusal(out, summary, {});
    if (req.operation == KHAOZ_TILES_FIELDS || req.operation == KHAOZ_TILES_REGION) {
        summary.scalar_presence = KHAOZ_TILES_HAS_REGION;
        summary.rx = req.rx;
        summary.rz = req.rz;
        if (req.layers && field != "objects" && field != "markers") {
            summary.scalar_presence |= KHAOZ_TILES_HAS_PLANE;
            summary.plane = req.plane;
        }
    }
    const void* bytes = field.data();
    const refusal_field detail{
        KHAOZ_TILES_FIELD_FIELD, KHAOZ_TILES_WIRE_UTF8, true, {static_cast<const uint8_t*>(bytes), field.size()}};
    return build_refusal(out, summary, std::span(&detail, 1));
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_apply_patch(khaoz_worldstore_token token, const khaoz_tiles_patch_desc* desc,
                                                khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    if (!clear_disjoint_outputs(info, refusal, [&](output_range output) { return overlaps_patch(output, desc); }))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto status = check_descriptor(desc); status != KHAOZ_OK)
            return status;
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        const auto status = apply_patch(owner->data, scope, {owner->lineage, *desc, *info}, error);
        if (!error.admission_reason)
            return status;
        auto summary = admission_failure(*error.admission_reason);
        if (error.rx && error.rz) {
            summary.scalar_presence = KHAOZ_TILES_HAS_REGION;
            summary.rx = *error.rx;
            summary.rz = *error.rz;
        }
        return build_refusal(*refusal, summary, {});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_set_canonical(khaoz_worldstore_token token, const khaoz_tiles_canonical_desc* desc,
                                                  khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const bool sized = sized_descriptor(desc);
        const auto payload = sized ? output_range(desc->canonical.bytes, desc->canonical.count) : output_range(desc, 0);
        if (!clear_output(refusal, {output_range(desc), payload}) || !sized)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (desc->abi_version != KHAOZ_NATIVE_ABI_VERSION)
            return KHAOZ_ERROR_UNSUPPORTED;
        std::span<const uint8_t> bytes;
        if (auto status = byte_view(&desc->canonical, bytes); status != KHAOZ_OK)
            return status;
        std::shared_ptr<registered_document> owner;
        if (auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const version> producing;
        if (auto status = acquire_leased_version(desc->lease, producing); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        auto status = set_canonical(owner->data, scope, owner->lineage, *producing, *desc, error);
        return input_result(status, error, *refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_check_admission(khaoz_worldstore_token token, const khaoz_tiles_requirement* req,
                                                    khaoz_tiles_admission_result* result,
                                                    khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    if (!clear_outputs(result, refusal, {output_range(req)}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto status = check_descriptor(req); status != KHAOZ_OK)
            return status;
        if (const auto status = check_descriptor(&req->context); status != KHAOZ_OK)
            return status;
        if (req->operation < KHAOZ_TILES_FIELDS || req->operation > KHAOZ_TILES_CATALOG_IDENTITY || req->objects > 1 ||
            req->markers > 1 || req->layers > region_plane::full ||
            (req->operation == KHAOZ_TILES_FIELDS) != static_cast<bool>(req->objects || req->markers || req->layers))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
            return status;
        const auto checked = admit(*snapshot, *req);
        if (checked.reason)
            return denied(*refusal, *checked.reason, checked.field, *req);
        *result = checked.value;
        return KHAOZ_OK;
    });
}
