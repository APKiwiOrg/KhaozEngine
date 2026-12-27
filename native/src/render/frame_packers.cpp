#include "frame_packers.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render {

namespace {

constexpr std::size_t interior_cut_offset = 1344 / sizeof(float);

std::array<float, 16> project_for_backend(const float (&view_projection)[16], khaoz_gpu_backend backend) noexcept {
    std::array<float, 16> result{};
    switch (backend) {
    // Vulkan uses the same clip Y as Metal through its negative-height viewport.
    case KHAOZ_GPU_BACKEND_VULKAN:
    case KHAOZ_GPU_BACKEND_METAL:
        std::ranges::copy(view_projection, result.begin());
        break;
    }
    return result;
}

std::array<float, 384> pack_model(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                                  const std::array<float, 16>& projection) noexcept {
    std::array<float, 384> model{};
    std::ranges::copy(projection, model.begin());
    std::ranges::copy(post.key_direction, model.begin() + 16);
    std::ranges::copy(post.key_color, model.begin() + 20);
    std::ranges::copy(post.ambient_color, model.begin() + 24);
    model[28] = static_cast<float>(post.cel_bands);
    std::ranges::copy(post.fill_direction, model.begin() + 32);
    std::ranges::copy(post.fill_color, model.begin() + 36);
    for (std::size_t axis = 0; axis < 3; ++axis)
        model[40 + axis] = view.camera_position[axis] - view.render_origin[axis];
    model[43] = 1.0F;
    std::ranges::copy(view.render_origin, model.begin() + 248);
    for (std::size_t light = 0; light < 16; ++light) {
        model[252 + light * 4] = -1.0F;
        model[255 + light * 4] = -1.0F;
    }
    model[331] = -1.0F;
    return model;
}

} // namespace

void packed_frame_images::pack_uniforms(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                                        khaoz_gpu_backend backend) noexcept {
    display_view_projection = project_for_backend(view.view_projection, backend);
    model = pack_model(view, post, display_view_projection);
    if (has_motion && (view.jitter_clip[0] != 0 || view.jitter_clip[1] != 0)) {
        for (std::size_t i = 0; i < display_view_projection.size(); i += 4) {
            model[i] += model[i + 3] * view.jitter_clip[0];
            model[i + 1] += model[i + 3] * view.jitter_clip[1];
        }
    }
    model[251] = static_cast<float>(environment.has_atmosphere);
    if (post.indirect_mode == KHAOZ_RENDER_INDIRECT_DIRECTIONAL) {
        auto tail = std::span{model}.subspan<1376 / sizeof(float)>();
        tail[0] = 1.0F;
        const auto& rgb = environment.irradiance;
        if (!environment.has_atmosphere && std::ranges::all_of(rgb, [](float value) { return value == 0.0F; })) {
            constexpr float constant_basis = 0.282095F;
            for (std::size_t channel = 0; channel < 3; ++channel)
                tail[4 + channel] = post.ambient_color[channel] / constant_basis;
        } else {
            for (std::size_t i = 0; i < rgb.size(); ++i)
                tail[4 + (i / 3) * 4 + i % 3] = rgb[i];
        }
    }

    const auto width = static_cast<float>(view.internal_width);
    const auto height = static_cast<float>(view.internal_height);
    const float texel_x = 1.0F / width;
    const float texel_y = 1.0F / height;
    has_tone = (post.flags & KHAOZ_RENDER_POST_HDR) != 0;
    const bool transparent = (post.flags & KHAOZ_RENDER_POST_TRANSPARENT) != 0;

    tone = {post.exposure <= 0.0F ? 0.0F : post.exposure, static_cast<float>(post.tone_operator),
            std::clamp(post.chroma_preservation, 0.0F, 1.0F), post.grade_strength};

    const bool perspective = std::abs(view.projection[11]) > 1e-6F;
    const bool distance_fade = perspective && (post.flags & KHAOZ_RENDER_POST_DISTANCE_FADE) != 0;
    const float near = perspective ? view.projection[14] / view.projection[10] : 0.0F;
    const float far = perspective ? view.projection[14] / (view.projection[10] + 1.0F) : 0.0F;
    edge = {post.outline_color[0],
            post.outline_color[1],
            post.outline_color[2],
            post.outline_color[3],
            texel_x,
            texel_y,
            static_cast<float>(perspective),
            static_cast<float>(distance_fade),
            post.outline_depth_threshold,
            post.outline_normal_threshold,
            near,
            far,
            post.outline_fade_start,
            post.outline_fade_end,
            static_cast<float>(filters.route.edge_flips_mrt()),
            0.0F};
    final = {static_cast<float>(transparent), static_cast<float>(filters.route.final_flips()), 0.0F, 0.0F};
    has_starfield = post.background == KHAOZ_RENDER_BACKGROUND_STARFIELD;
    starfield = {post.clear_color[0],
                 post.clear_color[1],
                 post.clear_color[2],
                 0.0F,
                 width > 0.0F ? texel_x : 0.0F,
                 height > 0.0F ? texel_y : 0.0F,
                 0.0F,
                 0.0F};
}

void packed_frame_images::pack_interior_cut(const khaoz_render_interior_cut& cut,
                                            interior_field_lookup fields) noexcept {
    interior.pack(cut, fields);
    interior.write(std::span{model}.subspan<interior_cut_offset, 8>());
}

void packed_frame_images::drop_interior_cut() noexcept {
    pack_interior_cut({}, {});
    silhouettes.drop_interior_cut();
    outlines.drop_interior_cut();
}

bool packed_frame_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    bytes = {};
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_MODEL_FRAME:
        bytes = std::as_bytes(std::span{model});
        return true;
    case KHAOZ_RENDER_IMAGE_RIGID_INSTANCES:
        bytes = std::as_bytes(std::span{rigid.images});
        return true;
    case KHAOZ_RENDER_IMAGE_RIGID_MATERIALS:
        bytes = std::as_bytes(std::span{rigid.materials});
        return true;
    case KHAOZ_RENDER_IMAGE_TONE:
        if (has_tone)
            bytes = std::as_bytes(std::span{tone});
        return true;
    case KHAOZ_RENDER_IMAGE_EDGE:
        bytes = std::as_bytes(std::span{edge});
        return true;
    case KHAOZ_RENDER_IMAGE_FINAL:
        bytes = std::as_bytes(std::span{final});
        return true;
    case KHAOZ_RENDER_IMAGE_STARFIELD:
        if (has_starfield)
            bytes = std::as_bytes(std::span{starfield});
        return true;
    case KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION:
        if (!display_lines.empty())
            bytes = std::as_bytes(std::span{display_view_projection});
        return true;
    case KHAOZ_RENDER_IMAGE_DISPLAY_FILLS:
        bytes = display_fills;
        return true;
    case KHAOZ_RENDER_IMAGE_DEPTH_LINES:
        bytes = depth_lines;
        return true;
    case KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS:
        bytes = std::as_bytes(std::span{billboards.vertices});
        return true;
    case KHAOZ_RENDER_IMAGE_BEAMS:
        bytes = std::as_bytes(std::span{beams.vertices});
        return true;
    case KHAOZ_RENDER_IMAGE_TRAILS:
        bytes = std::as_bytes(std::span{trails.vertices});
        return true;
    case KHAOZ_RENDER_IMAGE_OVERLAY_MESHES:
        bytes = std::as_bytes(std::span{overlays.slots});
        return true;
    case KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARDS:
        bytes = std::as_bytes(std::span{textured_billboards.vertices});
        return true;
    case KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARD_RUNS:
        bytes = std::as_bytes(std::span{textured_billboards.runs});
        return true;
    case KHAOZ_RENDER_IMAGE_PARTICLE_INSTANCES:
        bytes = std::as_bytes(std::span{particles.instances});
        return true;
    case KHAOZ_RENDER_IMAGE_PARTICLE_FRAME:
        if (!particles.instances.empty())
            bytes = std::as_bytes(std::span{particles.frame});
        return true;
    case KHAOZ_RENDER_IMAGE_PARTICLE_RUNS:
        bytes = std::as_bytes(std::span{particles.runs});
        return true;
    case KHAOZ_RENDER_IMAGE_DISPLAY_LINES:
        bytes = std::as_bytes(std::span{display_lines});
        return true;
    case KHAOZ_RENDER_IMAGE_MOTION_FRAME:
        if (has_motion)
            bytes = std::as_bytes(std::span{motion.frame});
        return true;
    case KHAOZ_RENDER_IMAGE_MOTION_SLOTS:
        bytes = std::as_bytes(std::span{motion.slots});
        return true;
    case KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS:
        bytes = std::as_bytes(std::span{motion.transforms});
        return true;
    case KHAOZ_RENDER_IMAGE_SKINNED_HEADERS:
        bytes = std::as_bytes(std::span{skins.headers});
        return true;
    case KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES:
        bytes = std::as_bytes(std::span{skins.vertices});
        return true;
    case KHAOZ_RENDER_IMAGE_DEFORMED_INSTANCES:
        bytes = std::as_bytes(std::span{skins.instances});
        return true;
    case KHAOZ_RENDER_IMAGE_POINT_LIGHTS:
        bytes = std::as_bytes(std::span{point_lights.records});
        return true;
    case KHAOZ_RENDER_IMAGE_POINT_CLUSTERS:
        bytes = std::as_bytes(point_lights.clusters.image());
        return true;
    case KHAOZ_RENDER_IMAGE_WATER_VOLUMES:
        bytes = std::as_bytes(lighting.volumes.image());
        return true;
    default:
        return environment.image(kind, bytes) || filters.image(kind, bytes) || distortion.image(kind, bytes) ||
               transition.image(kind, bytes) || decals.image(kind, bytes) || ambient_occlusion.image(kind, bytes) ||
               temporal_resolve.image(kind, bytes) || water.image(kind, bytes) || caustics.image(kind, bytes) ||
               silhouettes.image(kind, bytes) || outlines.image(kind, bytes) || foliage.image(kind, bytes);
    }
}

} // namespace khaoz::render
