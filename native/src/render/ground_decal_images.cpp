#include "ground_decal_images.hpp"

#include "frame_packet.hpp"

#include <cstring>
#include <limits>
#include <utility>

namespace khaoz::render {
namespace {

struct raster_view {
    std::span<const float, 16> matrix;
    bool fused;
};

struct height_band {
    float low;
    float high;
};

// MathF.Min and MathF.Max return a NaN operand where the std forms can drop it.
float managed_min(float left, float right) noexcept { return left < right || std::isnan(left) ? left : right; }
float managed_max(float left, float right) noexcept { return left > right || std::isnan(left) ? left : right; }

float unit(float value) noexcept { return std::clamp(value, 0.0F, 1.0F); }

float bounding_radius(const khaoz_render_ground_decal& decal) noexcept {
    const auto& size = decal.size;
    switch (decal.shape) {
    case KHAOZ_RENDER_DECAL_CIRCLE:
    case KHAOZ_RENDER_DECAL_CONE:
        return size[0];
    case KHAOZ_RENDER_DECAL_RING:
        return size[1];
    case KHAOZ_RENDER_DECAL_BEAM:
        return 2.0F * size[0] + size[1];
    case KHAOZ_RENDER_DECAL_ARC:
        return size[0] + size[1];
    default:
        return managed_max(size[0], size[1]);
    }
}

frame_vec4 screen_rect(const khaoz_render_ground_decal& decal, height_band band, const raster_view& view) noexcept {
    constexpr frame_vec4 full_screen{-1.0F, -1.0F, 1.0F, 1.0F};
    constexpr float margin = 0.02F;
    const auto& center = decal.center;
    const float radius = bounding_radius(decal) + 2.0F * managed_max(decal.edge_thickness, 1e-4F);
    const std::array x{center[0] - radius, center[0] + radius};
    const std::array y{band.low, band.high};
    const std::array z{center[2] - radius, center[2] + radius};
    constexpr float limit = std::numeric_limits<float>::max();
    frame_vec4 rect{limit, limit, -limit, -limit};
    for (std::size_t corner = 0; corner < 8; ++corner) {
        const frame_vec4 point{x[corner & 1U], y[(corner >> 1U) & 1U], z[corner >> 2U], 1.0F};
        const auto clip = transform(point, view.matrix, view.fused);
        if (clip[3] <= 1e-4F)
            return full_screen;
        const float scale = 1.0F / clip[3];
        for (std::size_t axis = 0; axis < 2; ++axis) {
            const float ndc = clip[axis] * scale;
            rect[axis] = managed_min(rect[axis], ndc);
            rect[axis + 2] = managed_max(rect[axis + 2], ndc);
        }
    }
    for (std::size_t axis = 0; axis < 2; ++axis) {
        rect[axis] = std::clamp(rect[axis] - margin, -1.0F, 1.0F);
        rect[axis + 2] = std::clamp(rect[axis + 2] + margin, -1.0F, 1.0F);
    }
    return rect;
}

height_band ground_band(const khaoz_render_ground_decal& decal) noexcept {
    height_band band{decal.center[1] - decal.y_tolerance, decal.center[1] + decal.max_step};
    if (band.high < band.low)
        std::swap(band.low, band.high);
    return band;
}

decal_instance pack_instance(const khaoz_render_ground_decal& decal, const frame_vec4& rect) noexcept {
    const auto& center = decal.center;
    const auto vec4 = [](const float (&lanes)[4]) { return frame_vec4{lanes[0], lanes[1], lanes[2], lanes[3]}; };
    const bool cracks = decal.pattern == KHAOZ_RENDER_DECAL_MOLTEN_CRACKS;
    const bool projects = decal.void_fallback != 0;
    return {
        .screen_rect = rect,
        .center = {center[0], center[1], center[2], decal.rotation},
        .size = vec4(decal.size),
        .fill = vec4(decal.fill_color),
        .outline = vec4(decal.outline_color),
        .params = {decal.edge_thickness, decal.fill_fraction, decal.flash_add, static_cast<float>(decal.shape)},
        .gate = {center[1], decal.y_tolerance, decal.max_step, decal.feather_width},
        .pattern = {static_cast<float>(decal.pattern), decal.pattern_speed, decal.pattern_scale, decal.interior_dim},
        .energy = {decal.rim_glow, decal.sweep_glow, decal.sparkle, decal.runner},
        .extra = {decal.base_fill, 0.0F, projects ? unit(decal.void_dim) : 0.0F, projects ? 1.0F : 0.0F},
        .accent = cracks ? vec4(decal.accent_color) : frame_vec4{},
        .misc = {cracks ? decal.pattern_param : 0.0F, unit(decal.edge_erosion),
                 decal.blend == KHAOZ_RENDER_DECAL_ADDITIVE ? 1.0F : 0.0F, 0.0F}};
}

decal_instance pack_surface(const khaoz_render_ground_decal& decal, const raster_view& view) noexcept {
    return pack_instance(decal, screen_rect(decal, ground_band(decal), view));
}

decal_instance pack_background(const khaoz_render_ground_decal& decal, const raster_view& view) noexcept {
    const height_band plane{decal.center[1], decal.center[1]};
    auto instance = pack_instance(decal, screen_rect(decal, plane, view));
    instance.extra = {decal.base_fill, 1.0F, unit(decal.void_dim), 0.0F};
    return instance;
}

bool build_blob(const khaoz_render_shadow_blob& blob, const khaoz_render_shadow_settings& settings,
                khaoz_render_ground_decal& decal) noexcept {
    float alpha = unit(settings.blob_opacity) * unit(blob.strength);
    float radius = managed_max(0.0F, blob.radius);
    if (!(settings.blob_fade_height <= 0.0F || blob.height_above_ground <= 0.0F)) {
        const float fade = unit(1.0F - blob.height_above_ground / settings.blob_fade_height);
        radius = radius * (0.4F + 0.6F * fade);
        alpha = alpha * fade;
    }
    if (alpha <= 0.001F || radius <= 1e-4F)
        return false;

    decal = {};
    decal.shape = KHAOZ_RENDER_DECAL_CIRCLE;
    decal.blend = KHAOZ_RENDER_DECAL_ALPHA;
    decal.center[0] = blob.position[0];
    decal.center[1] = blob.ground_y;
    decal.center[2] = blob.position[2];
    decal.size[0] = radius;
    std::ranges::copy(settings.blob_color, decal.fill_color);
    decal.fill_color[3] = alpha;
    decal.edge_thickness = managed_max(1e-3F, settings.blob_edge_softness);
    decal.fill_fraction = 1.0F;
    decal.y_tolerance = settings.blob_ground_y_tolerance;
    decal.max_step = settings.blob_ground_max_step;
    return true;
}

template <typename Row, typename Visit> void each_row(std::span<const std::byte> bytes, const Visit& visit) {
    for (; !bytes.empty(); bytes = bytes.subspan(sizeof(Row))) {
        Row row{};
        std::memcpy(&row, bytes.data(), sizeof(row));
        visit(row);
    }
}

void rebase(khaoz_render_ground_decal& decal, const khaoz_render_frame_view& view) noexcept {
    for (std::size_t axis = 0; axis < 3; ++axis)
        decal.center[axis] -= view.render_origin[axis];
}

decal_frame_uniform pack_frame(const frame_packet& packet, bool atmosphere, decal_stage stage) noexcept {
    const auto& origin = packet.view.render_origin;
    const bool hdr = (packet.post.flags & KHAOZ_RENDER_POST_HDR) != 0;
    decal_frame_uniform uniform{.inverse_view_projection = {},
                                .time_quality = {packet.view.effect_time_seconds,
                                                 packet.decal_settings.quality == KHAOZ_RENDER_DECAL_FULL ? 1.0F : 0.0F,
                                                 hdr ? 65504.0F : 1.0F,
                                                 stage == decal_stage::ground_decals ? 1.0F : 0.0F},
                                .render_origin = {origin[0], origin[1], origin[2], atmosphere ? 1.0F : 0.0F}};
    std::ranges::copy(packet.decal_settings.inverse_view_projection, uniform.inverse_view_projection.begin());
    return uniform;
}

} // namespace

void decal_batch::clear() noexcept {
    instances.clear();
    runs.clear();
}

void decal_batch::append(const decal_instance& instance, int32_t blend, bool background) {
    const auto slot = static_cast<uint32_t>(instances.size());
    instances.push_back(instance);
    if (runs.empty() || runs.back().blend != blend || runs.back().background != background)
        runs.push_back({blend, background, slot, 1});
    else
        ++runs.back().count;
}

void ground_decal_images::pack(const frame_packet& packet, std::span<const float, 16> raster, bool atmosphere) {
    const auto& settings = packet.decal_settings;
    supported = settings.quality == KHAOZ_RENDER_DECAL_FULL || settings.quality == KHAOZ_RENDER_DECAL_REDUCED;
    const raster_view view{raster, settings.fused_transforms != 0};
    auto& blobs = batches.front();
    auto& ground = batches.back();
    blobs.clear();
    ground.clear();
    if (packet.shadow.effective_mode == KHAOZ_RENDER_SHADOW_BLOB)
        each_row<khaoz_render_shadow_blob>(packet.shadow_blobs, [&](const auto& blob) {
            khaoz_render_ground_decal decal{};
            if (!build_blob(blob, packet.shadow, decal))
                return;
            rebase(decal, packet.view);
            blobs.append(pack_surface(decal, view), decal.blend, false);
        });

    // Background instances follow every surface instance, so frames without a void decal keep their bytes.
    for (const bool background : {false, true})
        each_row<khaoz_render_ground_decal>(packet.ground_decals, [&](auto& decal) {
            if (background && decal.void_fallback == 0)
                return;
            rebase(decal, packet.view);
            ground.append(background ? pack_background(decal, view) : pack_surface(decal, view), decal.blend,
                          background);
        });

    for (const auto stage : {decal_stage::blob_shadows, decal_stage::ground_decals})
        frame[static_cast<std::size_t>(stage)].uniform =
            batch(stage).instances.empty() ? decal_frame_uniform{} : pack_frame(packet, atmosphere, stage);
}

bool ground_decal_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    const auto& blobs = batches.front().instances;
    const auto& ground = batches.back().instances;
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_DECAL_FRAME:
        if (instance_count() != 0)
            bytes = std::as_bytes(std::span{frame});
        return true;
    case KHAOZ_RENDER_IMAGE_BLOB_DECAL_INSTANCES:
        bytes = std::as_bytes(std::span{blobs});
        return true;
    case KHAOZ_RENDER_IMAGE_GROUND_DECAL_INSTANCES:
        bytes = std::as_bytes(std::span{ground});
        return true;
    default:
        return false;
    }
}

} // namespace khaoz::render
