#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/refusal.hpp"
#include "worldstore_document.hpp"

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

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
        if (req.layers) {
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
