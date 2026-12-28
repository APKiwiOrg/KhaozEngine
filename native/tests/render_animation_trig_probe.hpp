#pragma once

// The sine and the arc cosine built with the options of pose_passes_fma.cpp. Only for a processor that runs that file.
namespace khaoz::render::animation::trig_probe {

// value takes the four sines of the four values at input.
void sine(const float* input, float* value) noexcept;
float arc_cosine(float input) noexcept;

} // namespace khaoz::render::animation::trig_probe
