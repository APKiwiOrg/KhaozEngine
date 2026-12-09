#pragma once

#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <initializer_list>
#include <span>

namespace khaoz::render {

struct recorded_frame_diagnostics;

struct recorded_diagnostic_reader {
    uint32_t kind;
    std::span<const std::byte> (*read)(const recorded_frame_diagnostics&) noexcept;
};

inline constexpr std::initializer_list<recorded_diagnostic_reader> recorded_diagnostics_readers{};

struct recorded_diagnostics_copy {
    void* destination{};
    uint32_t capacity{};
    uint32_t kind{};
    uint32_t& size;
};

struct recorded_frame_diagnostics {
    bool recorded{};
    std::span<const recorded_diagnostic_reader> readers{recorded_diagnostics_readers};

    khaoz_status copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal) const noexcept;
};

} // namespace khaoz::render
