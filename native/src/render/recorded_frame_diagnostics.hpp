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

inline constexpr std::initializer_list<recorded_diagnostic_reader> recorded_diagnostics_readers{};

struct recorded_diagnostics_copy {
    void* destination{};
    uint32_t capacity{};
    uint32_t kind{};
    uint32_t& size;
};

struct recorded_frame_diagnostics {
    bool recorded{};

    void publish(uint32_t kind, std::span<const std::byte> bytes);
    [[nodiscard]] std::span<const std::byte> payload(uint32_t kind) const noexcept;
    khaoz_status copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
                      std::span<const recorded_diagnostic_reader> readers) const noexcept;

  private:
    std::map<uint32_t, std::vector<std::byte>> payloads_;
};

} // namespace khaoz::render
