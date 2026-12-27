#pragma once

#include "document.hpp"
#include "render/frame_math.hpp"
#include "work.hpp"

#include <cstdint>
#include <string>
#include <vector>

namespace khaoz::render::gltf {

struct clip_channel {
    std::uint32_t first_time = 0;
    std::uint32_t first_value = 0;
    std::uint32_t count = 0;
    std::uint32_t step = 0;
};

enum class clip_channels : std::uint32_t { translation = 1, rotation = 2, scale = 4 };

struct clip_track {
    std::int32_t node;
    std::uint32_t channels = 0;
    clip_channel translation{};
    clip_channel rotation{};
    clip_channel scale{};
};

struct animation_clip {
    std::string name;
    float duration = 0;
    std::vector<clip_track> tracks;
    std::vector<float> times;
    std::vector<frame_vec3> vectors;
    std::vector<frame_vec4> quaternions;
};

[[nodiscard]] std::vector<animation_clip> read_animations(const loaded_document& document, work_count& work);

} // namespace khaoz::render::gltf
