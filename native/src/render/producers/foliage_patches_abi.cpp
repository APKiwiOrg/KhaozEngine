#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "foliage_patches.hpp"
#include "khaoz/khaoz_producers.h"

#include <algorithm>
#include <cmath>

namespace {

bool valid_desc(const khaoz_producers_foliage_desc& desc) noexcept {
    if (desc.instance_stride != sizeof(khaoz_producers_foliage_instance) ||
        desc.mesh_stride != sizeof(khaoz_producers_foliage_mesh) || desc.reserved0 != 0 ||
        !std::isfinite(desc.patch_size) || !(desc.patch_size > 0.0f) || (desc.instance_count != 0 && !desc.instances) ||
        (desc.mesh_count != 0 && !desc.meshes))
        return false;
    for (uint32_t mesh = 0; mesh < desc.mesh_count; ++mesh)
        if (desc.meshes[mesh].state > KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE)
            return false;
    for (uint32_t at = 0; at < desc.instance_count; ++at) {
        const auto& instance = desc.instances[at];
        if (instance.mesh >= desc.mesh_count || instance.casts_shadows > 1 || instance.reserved0 != 0)
            return false;
    }
    return true;
}

bool valid_buffers(const khaoz_producers_foliage_buffers& buffers) noexcept {
    return buffers.instance_stride == sizeof(khaoz_producers_foliage_packed) &&
           buffers.patch_stride == sizeof(khaoz_producers_foliage_patch) &&
           (buffers.instance_capacity == 0 || (buffers.packed && buffers.input_order)) &&
           (buffers.patch_capacity == 0 || buffers.patches);
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_foliage_patches(const khaoz_producers_foliage_desc* desc,
                                                        const khaoz_producers_foliage_buffers* buffers,
                                                        khaoz_producers_foliage_result* result,
                                                        khaoz_producers_foliage_refusal* refusal) {
    using namespace khaoz::render::producers;
    if (!desc || !buffers || !result || !refusal || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz_native_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        const auto targets = *buffers;
        if (!valid_desc(settings) || !valid_buffers(targets))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        const foliage_input input{{settings.instances, settings.instance_count},
                                  {settings.meshes, settings.mesh_count},
                                  settings.roots,
                                  settings.anchor_x,
                                  settings.anchor_z,
                                  settings.patch_size};
        foliage_layout layout;
        if (const auto refused = lay_out_foliage(scope, input, layout);
            refused.reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE) {
            *refusal = refused;
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }

        const khaoz_producers_foliage_result counts{static_cast<uint32_t>(layout.input_order.size()),
                                                    static_cast<uint32_t>(layout.patches.size())};
        if (targets.instance_capacity < counts.instance_count || targets.patch_capacity < counts.patch_count) {
            *result = counts;
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }

        // Nothing below can fail, so a refusal above has written nothing.
        *result = counts;
        pack_foliage(scope, input, layout.input_order, targets.packed);
        std::copy(layout.input_order.begin(), layout.input_order.end(), targets.input_order);
        std::copy(layout.patches.begin(), layout.patches.end(), targets.patches);
        return KHAOZ_OK;
    });
}
