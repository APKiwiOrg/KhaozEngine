#pragma once

#include "asset_store.hpp"
#include "frame_packers.hpp"
#include "point_caster_index.hpp"
#include "point_shadow_foliage.hpp"
#include "point_shadow_signatures.hpp"
#include "recording_meshes.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

enum class point_caster_layer : uint8_t { all, still, moving };

struct point_caster_span {
    std::size_t run;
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
    void collect(const packed_rigid_instances& rigid, std::span<const casting_patch> plants, const asset_store& assets,
                 const recording_meshes& meshes, const point_caster_rules& rules);
    void classify(point_shadow_request& request);
    void forget_classifications() noexcept { signatures_.forget_classifications(); }
    // Returns the numbers of the plants among them, which last until the next question. No plant is a moving caster.
    std::span<const uint32_t> append_spans(const point_shadow_shape& shape, point_caster_layer layer,
                                           std::vector<point_caster_span>& output);
    [[nodiscard]] point_shadow_foliage& foliage() noexcept { return foliage_; }
    [[nodiscard]] const point_shadow_foliage& foliage() const noexcept { return foliage_; }
    [[nodiscard]] uint64_t touch_tests() const noexcept { return index_.touch_tests(); }

  private:
    // The casters a light touches, the rigid ones first.
    struct touched {
        std::span<const uint32_t> rigid;
        std::span<const uint32_t> plants;
    };

    [[nodiscard]] touched query(const point_shadow_shape& shape);

    std::vector<point_rigid_caster> casters_;
    point_shadow_foliage foliage_;
    point_caster_index index_;
    point_caster_index moving_index_;
    point_shadow_signatures signatures_;
    uint64_t interior_version_{};
};

} // namespace khaoz::render
