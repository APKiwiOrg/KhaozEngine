#pragma once

#include <array>
#include <cstdint>
#include <memory>
#include <vector>

namespace khaoz::vulkan {

class graphics_pipeline;
class resource_set;

struct graphics_set_binding {
    std::shared_ptr<const resource_set> set;
    uint32_t offset{};
    bool dirty{};
    uint32_t frame{};
};

struct graphics_draw_state {
    static constexpr uint32_t set_slots = 32;
    std::shared_ptr<const graphics_pipeline> pipeline;
    std::array<graphics_set_binding, set_slots> sets;
    std::vector<uint32_t> offsets;
};

} // namespace khaoz::vulkan
