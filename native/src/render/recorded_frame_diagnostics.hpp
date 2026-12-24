#pragma once

#include "gfx/types.hpp"
#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <initializer_list>
#include <map>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

struct recorded_frame_diagnostics;

static_assert(sizeof(khaoz_render_shadow_diagnostics) == 72);
static_assert(sizeof(khaoz_render_point_cluster_diagnostics) == 28);
static_assert(sizeof(khaoz_render_grade_failure) == 12);
static_assert(sizeof(khaoz_render_ambient_occlusion_failure) == 12);
static_assert(sizeof(khaoz_render_history_detail_failure) == 12);
static_assert(sizeof(khaoz_render_temporal_counts) == 24);
static_assert(sizeof(khaoz_render_water_column) == 8);
static_assert(sizeof(khaoz_render_water_volumes) == 16);
static_assert(sizeof(khaoz_render_water_caustics) == 40);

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

struct recorded_lut {
    gfx::texture_handle texture;
    gfx::texture_desc description{0, 0, gfx::pixel_format::rgba16_float, gfx::texture_usage::render_target};
};

struct recorded_buffer {
    gfx::buffer_handle buffer;
    uint32_t size_bytes;
};

struct recorded_frame_diagnostics {
    bool recorded{};
    uint32_t scene_raster_samples{};
    khaoz_render_atmosphere_counts atmosphere_counts{};
    std::optional<khaoz_render_grade_failure> grade_failure;
    std::optional<khaoz_render_ambient_occlusion_failure> ambient_occlusion_failure;
    std::optional<khaoz_render_history_detail_failure> history_detail_failure;

    void publish(uint32_t kind, std::span<const std::byte> bytes);
    [[nodiscard]] std::span<const std::byte> payload(uint32_t kind) const noexcept;
    // Publishes the base level of an image that the targets of the record keep.
    void publish_image(uint32_t kind, gfx::texture_handle image, const gfx::texture_desc& description);
    [[nodiscard]] std::optional<recorded_lut> image(uint32_t kind) const noexcept;
    khaoz_status copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
                      std::span<const recorded_diagnostic_reader> readers) const noexcept;

  private:
    std::map<uint32_t, std::vector<std::byte>> payloads_;
    std::map<uint32_t, recorded_lut> images_;
};

template <uint32_t Kind>
constexpr recorded_diagnostic_reader read_recorded_diagnostic{
    Kind, [](const recorded_frame_diagnostics& diagnostics) noexcept { return diagnostics.payload(Kind); }};

inline constexpr std::initializer_list<recorded_diagnostic_reader> recorded_diagnostics_readers{
    {KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         return std::span<const std::byte>{std::as_bytes(std::span{&diagnostics.atmosphere_counts, 1})};
     }},
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LAYOUT>,
    {KHAOZ_RENDER_DIAGNOSTIC_COLOR_GRADE_FAILURE,
     [](const recorded_frame_diagnostics& diagnostics) noexcept -> std::span<const std::byte> {
         if (!diagnostics.grade_failure)
             return {};
         return std::as_bytes(std::span{&*diagnostics.grade_failure, 1});
     }},
    {KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE,
     [](const recorded_frame_diagnostics& diagnostics) noexcept -> std::span<const std::byte> {
         if (!diagnostics.ambient_occlusion_failure)
             return {};
         return std::as_bytes(std::span{&*diagnostics.ambient_occlusion_failure, 1});
     }},
    {KHAOZ_RENDER_DIAGNOSTIC_HISTORY_DETAIL_FAILURE,
     [](const recorded_frame_diagnostics& diagnostics) noexcept -> std::span<const std::byte> {
         if (!diagnostics.history_detail_failure)
             return {};
         return std::as_bytes(std::span{&*diagnostics.history_detail_failure, 1});
     }},
    // The renderer reads armed counts from the GPU. Without a sampled record the kind has no payload.
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS>,
    // The renderer reads outline images from the GPU. A record without a group has no payload.
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE>,
    read_recorded_diagnostic<KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH>,
    {KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         return std::span<const std::byte>{std::as_bytes(std::span{&diagnostics.scene_raster_samples, 1})};
     }},
};

} // namespace khaoz::render
