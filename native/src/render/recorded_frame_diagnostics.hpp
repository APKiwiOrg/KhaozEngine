#pragma once

#include "gfx/types.hpp"
#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <initializer_list>
#include <optional>
#include <span>
#include <type_traits>
#include <vector>

namespace khaoz::render {

class recorded_frame_diagnostics;

static_assert(sizeof(khaoz_render_shadow_diagnostics) == 72);
static_assert(sizeof(khaoz_render_point_cluster_diagnostics) == 28);
static_assert(sizeof(khaoz_render_grade_failure) == 12);
static_assert(sizeof(khaoz_render_ambient_occlusion_failure) == 12);
static_assert(sizeof(khaoz_render_history_detail_failure) == 12);
static_assert(sizeof(khaoz_render_temporal_counts) == 24);
static_assert(sizeof(khaoz_render_water_column) == 8);
static_assert(sizeof(khaoz_render_water_volumes) == 16);
static_assert(sizeof(khaoz_render_water_caustics) == 40);
static_assert(sizeof(khaoz_render_ground_draw) == 24);
static_assert(sizeof(khaoz_render_foliage_stats) == 40);
static_assert(sizeof(khaoz_render_foliage_call) == 32);
static_assert(sizeof(khaoz_render_foliage_shadow_stats) == 48);
static_assert(sizeof(khaoz_render_foliage_point_run) == 32);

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

// What a record keeps for its readers in every frame.
struct recorded_frame_values {
    bool recorded{};
    uint32_t scene_raster_samples{};
    khaoz_render_atmosphere_counts atmosphere_counts{};
    std::optional<khaoz_render_grade_failure> grade_failure;
    std::optional<khaoz_render_ambient_occlusion_failure> ambient_occlusion_failure;
    std::optional<khaoz_render_history_detail_failure> history_detail_failure;
    std::optional<khaoz_render_temporal_diagnostics> temporal;
    std::optional<khaoz_render_temporal_resolve_diagnostics> temporal_resolve;
    std::optional<khaoz_render_shadow_diagnostics> directional_shadow;
    std::optional<khaoz_render_point_cluster_diagnostics> point_clusters;
    std::optional<khaoz_render_point_shadow_diagnostics> point_shadow;
    std::optional<khaoz_render_point_shadow_layout> point_shadow_layout;
    std::optional<uint32_t> water_clipmap_rebuilds;
    std::optional<khaoz_render_water_column> water_column;
    std::optional<khaoz_render_water_volumes> water_volumes;
    std::optional<khaoz_render_water_caustics> water_caustics;
    std::optional<khaoz_render_foliage_stats> foliage;
    khaoz_render_foliage_shadow_stats foliage_shadow{}; // Three passes count in it.
    // Images that the targets of the record keep.
    std::optional<recorded_lut> outline_coverage;
    std::optional<recorded_lut> outline_visible;
    std::optional<recorded_lut> outline_visible_depth;

    [[nodiscard]] std::optional<recorded_lut> image(uint32_t kind) const noexcept;
};
static_assert(std::is_trivially_copyable_v<recorded_frame_values>, "A frame allocates nothing for these values");

class recorded_frame_diagnostics : public recorded_frame_values {
  public:
    explicit recorded_frame_diagnostics(bool keeps_uploads = false) noexcept : keeps_uploads_(keeps_uploads) {}

    // Copies what a pass uploads, for a renderer whose creator asked for it.
    void keep_upload(uint32_t kind, std::span<const std::byte> bytes);
    [[nodiscard]] std::span<const std::byte> upload(uint32_t kind) const noexcept;
    [[nodiscard]] std::size_t kept_uploads() const noexcept { return uploads_.size(); }
    khaoz_status copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
                      std::span<const recorded_diagnostic_reader> readers) const noexcept;

  private:
    struct kept_upload {
        uint32_t kind;
        std::vector<std::byte> bytes;
    };

    bool keeps_uploads_;
    // An empty std::map allocates its head node in the MSVC library, and a vector does not.
    std::vector<kept_upload> uploads_;
};

template <auto Value>
std::span<const std::byte> read_recorded_value(const recorded_frame_diagnostics& diagnostics) noexcept {
    const auto& value = diagnostics.*Value;
    return value ? std::as_bytes(std::span{&*value, 1}) : std::span<const std::byte>{};
}

template <uint32_t Kind>
std::span<const std::byte> read_kept_upload(const recorded_frame_diagnostics& diagnostics) noexcept {
    return diagnostics.upload(Kind);
}

inline std::span<const std::byte> read_nothing(const recorded_frame_diagnostics&) noexcept { return {}; }

inline constexpr std::initializer_list<recorded_diagnostic_reader> recorded_diagnostics_readers{
    {KHAOZ_RENDER_DIAGNOSTIC_OCEAN_PARAMETERS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_OCEAN_PARAMETERS>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_SLOTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_WATER_SLOTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         return std::span<const std::byte>{std::as_bytes(std::span{&diagnostics.atmosphere_counts, 1})};
     }},
    {KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         return std::span<const std::byte>{std::as_bytes(std::span{&diagnostics.scene_raster_samples, 1})};
     }},
    {KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL, read_recorded_value<&recorded_frame_values::temporal>},
    {KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE, read_recorded_value<&recorded_frame_values::temporal_resolve>},
    {KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW, read_recorded_value<&recorded_frame_values::directional_shadow>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS, read_recorded_value<&recorded_frame_values::point_clusters>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW, read_recorded_value<&recorded_frame_values::point_shadow>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LAYOUT, read_recorded_value<&recorded_frame_values::point_shadow_layout>},
    {KHAOZ_RENDER_DIAGNOSTIC_COLOR_GRADE_FAILURE, read_recorded_value<&recorded_frame_values::grade_failure>},
    {KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE,
     read_recorded_value<&recorded_frame_values::ambient_occlusion_failure>},
    {KHAOZ_RENDER_DIAGNOSTIC_HISTORY_DETAIL_FAILURE,
     read_recorded_value<&recorded_frame_values::history_detail_failure>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS,
     read_recorded_value<&recorded_frame_values::water_clipmap_rebuilds>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN, read_recorded_value<&recorded_frame_values::water_column>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES, read_recorded_value<&recorded_frame_values::water_volumes>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS, read_recorded_value<&recorded_frame_values::water_caustics>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE, read_recorded_value<&recorded_frame_values::foliage>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SHADOW,
     [](const recorded_frame_diagnostics& diagnostics) noexcept {
         const auto& stats = diagnostics.foliage_shadow;
         return stats.caster_count == 0 ? std::span<const std::byte>{} : std::as_bytes(std::span{&stats, 1});
     }},
    // The renderer reads armed counts and outline images from the GPU. A record without them has no payload.
    {KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS, read_nothing},
    {KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE, read_nothing},
    {KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE, read_nothing},
    {KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH, read_nothing},
    {KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE>},
    {KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL>},
    {KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES>},
    {KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS,
     read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES>},
    {KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES>},
    {KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES,
     read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS>},
    {KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS, read_kept_upload<KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS>},
};

} // namespace khaoz::render
