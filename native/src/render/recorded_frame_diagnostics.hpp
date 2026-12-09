#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>

namespace khaoz::render {

struct recorded_frame_diagnostics;

struct recorded_diagnostic_reader {
    uint32_t kind;
    std::span<const std::byte> (*read)(const recorded_frame_diagnostics&) noexcept;
};

inline constexpr std::array<recorded_diagnostic_reader, 0> recorded_diagnostics_readers{};

struct recorded_diagnostics_copy {
    void* destination{};
    uint32_t capacity{};
    uint32_t kind{};
    uint32_t& size;
};

struct recorded_frame_diagnostics {
    bool recorded{};

    khaoz_status
    copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
         std::span<const recorded_diagnostic_reader> readers = recorded_diagnostics_readers) const noexcept;
};

} // namespace khaoz::render
