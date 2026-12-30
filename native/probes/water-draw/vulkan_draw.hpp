#pragma once

#include "files.hpp"

#include <volk.h>

#include <memory>

namespace water {

// What the draw reads, as the engine binds it.
struct draw_inputs {
    bytes constants;
    bytes atmosphere;
    bytes frame;
    bytes vertices;
    bytes field;
    bytes depth;
    bytes scene_depth;
    picture opaque;
    bytes vertex_shader;
};

struct fragment {
    std::span<const std::byte> code;
    // Integer outputs behind the colour, four values each.
    uint32_t traces{};
    // Value of the specialization constant 0.
    uint32_t which{};
};

using trace_texel = std::array<uint32_t, 4>;

struct drawn {
    picture color;
    std::vector<std::vector<trace_texel>> traces;
    double pipeline_milliseconds{};
};

class vulkan_draw {
  public:
    explicit vulkan_draw(const draw_inputs& inputs);
    ~vulkan_draw();
    vulkan_draw(const vulkan_draw&) = delete;
    vulkan_draw& operator=(const vulkan_draw&) = delete;

    drawn draw(const fragment& shader);

  private:
    struct state;
    std::unique_ptr<state> state_;
};

} // namespace water
