#pragma once

#include "spirv_vertex_module.hpp"

namespace khaoz::vulkan::spirv {

struct scalar_default {
    uint64_t bits;
    uint32_t width;
};

class specialization_defaults {
  public:
    explicit specialization_defaults(const definitions& module) : module_(module) {}

    uint64_t array_length(uint32_t id);

  private:
    scalar_default evaluate(uint32_t id);
    scalar_default literal(instruction value) const;
    uint32_t scalar_width(instruction type, uint32_t operation) const;

    const definitions& module_;
    std::map<uint32_t, scalar_default> values_;
};

} // namespace khaoz::vulkan::spirv
