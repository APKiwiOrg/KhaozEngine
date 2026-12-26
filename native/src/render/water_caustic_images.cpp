#include "water_caustic_images.hpp"

#include "frame_packet.hpp"
#include "water_rows.hpp"
#include "water_waves.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render {
namespace {

constexpr uint32_t slice_count = 4;
constexpr float patch_metres = water_caustic_images::patch_cells * water_surface_window::cell_metres;
constexpr float patches_a_side = water_surface_window::extent_metres / patch_metres;
constexpr float inverse_extent = 1.0F / water_surface_window::extent_metres;
// Metal and the negative viewport height of Vulkan share one clip Y.
constexpr float clip_y_sign = 1.0F;

static_assert(patches_a_side * patches_a_side * slice_count == water_caustic_images::maximum_body_instances);

// Where the sun travels below still water.
frame_vec3 refract_at_rest(const frame_vec3& sun) noexcept {
    constexpr float eta = 1.0F / 1.333F;
    const float k = 1.0F - eta * eta * (1.0F - sun[1] * sun[1]);
    const float up = eta * sun[1] + std::sqrt(k);
    return sun * eta - frame_vec3{0.0F, 1.0F, 0.0F} * up;
}

uint32_t patch_at(float edge) noexcept { return static_cast<uint32_t>(std::clamp(edge, 0.0F, patches_a_side)); }

} // namespace

void water_caustic_images::append_patches(const water_rectangle& area) {
    const auto& corner = plan.window().low;
    std::array<uint32_t, 2> first{};
    std::array<uint32_t, 2> end{};
    for (std::size_t axis = 0; axis < corner.size(); ++axis) {
        first.at(axis) = patch_at(std::floor((area.low.at(axis) - corner.at(axis)) / patch_metres));
        end.at(axis) = patch_at(std::ceil((area.high.at(axis) - corner.at(axis)) / patch_metres));
    }
    const auto start = instances.size();
    for (uint32_t slice = 0; slice < slice_count; ++slice)
        for (uint32_t z = first[1]; z < end[1]; ++z)
            for (uint32_t x = first[0]; x < end[0]; ++x)
                instances.push_back({static_cast<float>(x * patch_cells), static_cast<float>(z * patch_cells),
                                     static_cast<float>(slice)});
    patches.push_back({static_cast<uint32_t>(start), static_cast<uint32_t>(instances.size() - start)});
}

void water_caustic_images::pack(const frame_packet& packet) {
    slots.clear();
    instances.clear();
    patches.clear();
    plan.build(packet);
    atlas_layers = std::max(packet.caustic_atlas_layers, plan.required_layers());
    if (plan.bodies().empty())
        return;

    const auto light = xyz(std::span{packet.water.light_direction}.first<3>());
    const auto sun = light / std::sqrt(dot(light, light));
    const auto still = refract_at_rest(sun);
    const auto window = receiver_window();
    const auto& origin = packet.view.render_origin;
    for (const auto& body : plan.bodies()) {
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, body.look);
        const auto waves = pack_waves(look, packet.view.effect_time_seconds);
        slots.push_back({.uniform = {.window = {window[0], window[1], window[2], water_surface_window::cell_metres},
                                     .atlas = {static_cast<float>(body.layer), window[3], clip_y_sign, 0.0F},
                                     .rect = {body.area.low[0], body.area.low[1], body.area.high[0], body.area.high[1]},
                                     .sun_travel = {sun[0], sun[1], sun[2], body.strength},
                                     .still_ray = {still[0], still[1], still[2], body.depth},
                                     .wave_params = waves.wave_params,
                                     .detail_params = waves.detail_params,
                                     .swell_params = waves.swell_params,
                                     .swell_shape = waves.swell_shape,
                                     .ripple_spectrum = waves.ripple_spectrum,
                                     .footprint_params = waves.footprint_params,
                                     .render_origin = {origin[0], origin[1], origin[2], 0.0F}},
                         .reserved = {}});
        append_patches(body.area);
    }
}

frame_vec4 water_caustic_images::receiver_window() const noexcept {
    const auto& corner = plan.window().low;
    return {corner[0], corner[1], inverse_extent, static_cast<float>(atlas_layers)};
}

bool water_caustic_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS:
        bytes = std::as_bytes(std::span{slots});
        return true;
    case KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES:
        bytes = std::as_bytes(std::span{instances});
        return true;
    default:
        return false;
    }
}

} // namespace khaoz::render
