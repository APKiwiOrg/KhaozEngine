#pragma once

#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <initializer_list>
#include <map>
#include <span>
#include <vector>

namespace khaoz::render {

struct recorded_frame_diagnostics;

struct recorded_diagnostic_reader {
    uint32_t kind;
    std::span<const std::byte> (*read)(const recorded_frame_diagnostics&) noexcept;
};

struct recorded_diagnostics_copy {
    void* destination{};
    uint32_t capacity{};
    uint32_t kind{};
    uint32_t& size;
};

struct recorded_frame_diagnostics {
    bool recorded{};
    uint32_t scene_raster_samples{};

    void publish(uint32_t kind, std::span<const std::byte> bytes);
    [[nodiscard]] std::span<const std::byte> payload(uint32_t kind) const noexcept;
    khaoz_status copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
                      std::span<const recorded_diagnostic_reader> readers) const noexcept;

  private:
    std::map<uint32_t, std::vector<std::byte>> payloads_;
};

inline constexpr std::initializer_list<recorded_diagnostic_reader> recorded_diagnostics_readers{
    {KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         return std::span<const std::byte>{std::as_bytes(std::span{&diagnostics.scene_raster_samples, 1})};
     }},
};

} // namespace khaoz::render
