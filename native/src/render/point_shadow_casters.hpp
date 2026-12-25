#pragma once

#include "asset_store.hpp"
#include "frame_packers.hpp"
#include "point_caster_index.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

enum class point_caster_layer : uint8_t { all, still, moving };

struct point_caster_span {
    mesh_view mesh;
    uint32_t first;
    uint32_t count;
    shadow_cast_kind kind;
};

struct point_caster_rules {
    bool fused_transforms{};
    bool terrain_casts{};
    // Of the interior field that cuts the casters. It joins every signature.
    uint64_t interior_version{};
};

class point_shadow_casters {
  public:
    void collect(const packed_rigid_instances& rigid, const asset_store& assets, const point_caster_rules& rules);
    void classify(point_shadow_request& request);
    void append_spans(const point_shadow_shape& shape, point_caster_layer layer,
                      std::vector<point_caster_span>& output);
    [[nodiscard]] uint64_t touch_tests() const noexcept { return index_.touch_tests(); }

  private:
    struct caster {
        mesh_view mesh;
        uint64_t mesh_key;
        uint32_t slot;
        rigid_shadow_source source;
    };

    std::vector<caster> casters_;
    point_caster_index index_;
    uint64_t interior_version_{};
};

} // namespace khaoz::render
