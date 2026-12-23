#pragma once

#include "frame_pipelines.hpp"
#include "gfx/error.hpp"
#include "khaoz/khaoz_render.h"

#include <optional>

namespace khaoz::render {

struct creation_refusal {
    khaoz_status status;
    uint32_t reason;
    uint32_t gpu_reason;

    [[nodiscard]] bool falls_back() const noexcept {
        // A driver names its reason when it runs out of host or device memory. A failed allocation of our own has none.
        const bool own_allocation = status == KHAOZ_ERROR_OUT_OF_MEMORY && gpu_reason == KHAOZ_GPU_REASON_NONE;
        return !own_allocation && gpu_reason != KHAOZ_GPU_REASON_DEVICE_LOST;
    }
};

// Reports a refusal the frame can record without. Device loss and a failed allocation of our own still escape.
template <typename Create> [[nodiscard]] std::optional<creation_refusal> refused_creation(const Create& create) {
    try {
        create();
        return std::nullopt;
    } catch (const frame_program_failure& failure) {
        const creation_refusal refusal{failure.status, failure.refusal.render.reason,
                                       failure.refusal.gpu_refusal.reason};
        if (!refusal.falls_back())
            throw;
        return refusal;
    } catch (const gfx::error& failure) {
        const creation_refusal refusal{failure.status, KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE, failure.refusal.reason};
        if (!refusal.falls_back())
            throw;
        return refusal;
    }
}

} // namespace khaoz::render
