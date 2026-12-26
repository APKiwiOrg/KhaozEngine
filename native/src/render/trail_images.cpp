#include "trail_images.hpp"

#include "effect_geometry.hpp"
#include "frame_math.hpp"
#include "packet_rows.hpp"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {
namespace {

using sample = khaoz_render_trail_sample;
using style = khaoz_render_trail_style;

frame_vec3 tangent_at(std::span<const sample> samples, std::size_t index) noexcept {
    const auto previous = index == 0 ? index : index - 1;
    const auto next = index + 1 == samples.size() ? index : index + 1;
    const auto tip = xyz(samples[next].position);
    auto tangent = tip - xyz(samples[previous].position);
    if (length_squared(tangent) < 1e-10F)
        tangent = index > 0 ? xyz(samples[index].position) - xyz(samples[previous].position)
                            : tip - xyz(samples[index].position);
    return length_squared(tangent) < 1e-10F ? frame_vec3{1.0F, 0.0F, 0.0F} : effect_unit(tangent);
}

std::array<trail_vertex, 2> corners(std::span<const sample> samples, std::size_t index, float along, const style& look,
                                    frame_vec3 forward) noexcept {
    const auto& point = samples[index];
    const auto tangent = tangent_at(samples, index);
    const auto facing = xyz(point.facing);
    const auto direction = length_squared(facing) > 1e-12F ? effect_unit(facing) : forward;
    auto across = cross(direction, tangent);
    if (length_squared(across) < 1e-8F)
        across = effect_perpendicular(tangent);
    across = effect_unit(across) * point.half_width;
    const auto position = xyz(point.position);
    const frame_vec4 color{look.color[0], look.color[1], look.color[2], look.color[3] * point.alpha};
    return {trail_vertex{position - across, {0.0F, along, look.soft_edge}, color},
            trail_vertex{position + across, {1.0F, along, look.soft_edge}, color}};
}

void emit_trail(std::vector<trail_vertex>& vertices, const style& look, std::span<const sample> samples,
                frame_vec3 forward) {
    const float inverse_span = 1.0F / static_cast<float>(samples.size() - 1);
    auto a = corners(samples, 0, 0.0F, look, forward);
    for (std::size_t i = 1; i < samples.size(); ++i) {
        const auto b = corners(samples, i, static_cast<float>(i) * inverse_span, look, forward);
        const std::array strip{a[0], a[1], b[0], a[1], b[1], b[0]};
        vertices.insert(vertices.end(), strip.begin(), strip.end());
        a = b;
    }
}

} // namespace

void trail_images::pack(std::span<const std::byte> styles, std::span<const std::byte> samples,
                        const khaoz_render_effect_settings& settings, const khaoz_render_frame_view& view) {
    vertices.clear();
    additive_count = 0;
    if (styles.empty())
        return;

    const auto origin = xyz(view.render_origin);
    const auto forward = effect_forward(xyz(settings.camera_forward));
    const auto count = packet_row_count<style>(styles);
    samples_.resize(packet_row_count<sample>(samples));
    for (std::size_t i = 0; i < samples_.size(); ++i) {
        samples_[i] = packet_row<sample>(samples, i);
        const auto position = xyz(samples_[i].position) - origin;
        for (std::size_t lane = 0; lane < position.size(); ++lane)
            samples_[i].position[lane] = position[lane];
    }

    const auto emit = [&](bool additive) {
        for (std::size_t i = 0; i < count; ++i) {
            const auto look = packet_row<style>(styles, i);
            if ((look.additive != 0) == additive)
                emit_trail(vertices, look, std::span{samples_}.subspan(look.first_sample, look.sample_count), forward);
        }
    };
    emit(true);
    additive_count = vertices.size();
    emit(false);
}

} // namespace khaoz::render
