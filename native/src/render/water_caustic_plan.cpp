#include "water_caustic_plan.hpp"

#include "frame_packet.hpp"
#include "water_rows.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>

namespace khaoz::render {
namespace {

// A zero counts as larger than a negative zero, as in the vector minimum and maximum of .NET.
float vector_min(float a, float b) noexcept { return a == b ? (std::signbit(a) ? a : b) : managed_min(a, b); }
float vector_max(float a, float b) noexcept { return a == b ? (std::signbit(a) ? b : a) : managed_max(a, b); }

struct placed_body {
    uint32_t plane;
    uint32_t look_number;
    khaoz_render_water_look look;
    water_rectangle area;
    float surface_y;
};

// Calls back in queue order with every body that takes part and covers any ground.
void each_placed_body(const frame_packet& packet, const auto& visit) {
    const auto origin = xyz(packet.view.render_origin);
    const auto count = packet.water_planes.size() / sizeof(khaoz_render_water_plane);
    for (std::size_t i = 0; i < count; ++i) {
        const auto plane = read_water_row<khaoz_render_water_plane>(packet.water_planes, i);
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, plane.look);
        if (!throws_caustics(look))
            continue;
        const auto center = xyz(plane.center) - origin;
        const auto& half = plane.half_extents;
        const water_rectangle area{{center[0] - half[0], center[2] - half[1]},
                                   {center[0] + half[0], center[2] + half[1]}};
        const auto finite = [](float value) { return std::isfinite(value); };
        if (half[0] > 0.0F && half[1] > 0.0F && finite(center[1]) && std::ranges::all_of(area.low, finite) &&
            std::ranges::all_of(area.high, finite))
            visit(placed_body{static_cast<uint32_t>(i), plane.look, look, area, center[1]});
    }
}

// The surface of the body nearest to the eye over the ground. The nearest center can belong to a farther body.
std::optional<float> reference_surface(const frame_packet& packet) {
    const auto eye = xyz(packet.view.camera_position) - xyz(packet.view.render_origin);
    double nearest = std::numeric_limits<double>::infinity();
    std::optional<float> surface;
    each_placed_body(packet, [&](const placed_body& body) {
        const auto beyond = [](float low, float high, double at) {
            return managed_max(0.0, managed_max(low - at, at - high));
        };
        const double x = beyond(body.area.low[0], body.area.high[0], eye[0]);
        const double z = beyond(body.area.low[1], body.area.high[1], eye[2]);
        const double distance = x * x + z * z;
        if (distance < nearest) {
            nearest = distance;
            surface = body.surface_y;
        }
    });
    return surface;
}

// Direct sunlight has faded to about exp(-3) there.
float slice_depth(const khaoz_render_water_look& look) noexcept {
    const auto& attenuation = lights_column(look) ? look.column_extinction : look.absorption;
    const double mean = (double{attenuation[0]} + attenuation[1] + attenuation[2]) / 3.0;
    return mean > 0.0 ? static_cast<float>(std::clamp(3.0 / mean, 1.0, 32.0)) : 32.0F;
}

} // namespace

void water_caustic_plan::build(const frame_packet& packet) {
    bodies_.clear();
    window_ = {};
    counts_ = {};
    count_opt_ins(packet);
    if (required_layers_ == 0 || !(packet.water.light_direction[1] < 0.0F))
        return;
    if (const auto surface_y = reference_surface(packet)) {
        window_ = place_surface_window(packet, *surface_y);
        assign_layers(packet);
    }
}

void water_caustic_plan::count_opt_ins(const frame_packet& packet) noexcept {
    uint32_t takes_part = 0;
    const auto count = packet.water_planes.size() / sizeof(khaoz_render_water_plane);
    for (std::size_t i = 0; i < count; ++i) {
        const auto plane = read_water_row<khaoz_render_water_plane>(packet.water_planes, i);
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, plane.look);
        if (look.underwater_caustics == 0)
            continue;
        ++counts_.opted_in_planes;
        counts_.ocean_planes += look.wave_source != KHAOZ_RENDER_WATER_PROCEDURAL ? 1U : 0U;
        takes_part += throws_caustics(look) ? 1U : 0U;
    }
    required_layers_ = takes_part > 2 ? maximum_layers : takes_part;
}

void water_caustic_plan::assign_layers(const frame_packet& packet) {
    const auto& low = window_.low;
    const auto high = window_.high();
    each_placed_body(packet, [&](const placed_body& body) {
        const water_rectangle area{{vector_max(body.area.low[0], low[0]), vector_max(body.area.low[1], low[1])},
                                   {vector_min(body.area.high[0], high[0]), vector_min(body.area.high[1], high[1])}};
        if (area.empty())
            return;
        const auto layer = free_layer(body.look_number, area);
        if (layer == maximum_layers) {
            ++counts_.overflow_planes;
            return;
        }
        bodies_.push_back(
            {body.plane, body.look_number, layer, body.look.caustic_strength, slice_depth(body.look), area});
        ++counts_.drawn_planes;
        counts_.layers = std::max(counts_.layers, layer + 1);
    });
}

uint32_t water_caustic_plan::free_layer(uint32_t look, const water_rectangle& area) const noexcept {
    // The field of a body reaches one cell past its rectangle, so bodies of two looks keep a cell each.
    constexpr float two_cells = 2.0F * water_surface_window::cell_metres;
    uint32_t layer = 0;
    const auto conflicts = [&](const water_caustic_body& body) {
        const float gap = body.look == look ? 0.0F : two_cells;
        const auto& taken = body.area;
        return body.layer == layer && area.low[0] < taken.high[0] + gap && area.high[0] > taken.low[0] - gap &&
               area.low[1] < taken.high[1] + gap && area.high[1] > taken.low[1] - gap;
    };
    while (layer < maximum_layers && std::ranges::any_of(bodies_, conflicts))
        ++layer;
    return layer;
}

} // namespace khaoz::render
