#pragma once

#include "directional_cascade_math.hpp"
#include "frame_packers.hpp"
#include "recording_meshes.hpp"

namespace khaoz::render {

struct directional_caster_span {
    std::size_t run;
    uint32_t first;
    uint32_t count;
    shadow_cast_kind kind;
};

class directional_shadow_casters {
  public:
    void collect(const packed_rigid_instances& rigid, const recording_meshes& meshes,
                 const khaoz_render_shadow_settings& settings);
    [[nodiscard]] bool changed() const noexcept { return current_ != previous_; }
    [[nodiscard]] uint32_t candidates() const noexcept { return static_cast<uint32_t>(current_.size()); }
    [[nodiscard]] std::span<const directional_caster_span> for_cascade(uint32_t cascade) const noexcept {
        return cascades_[cascade];
    }
    void cull(const cascade_fits& fits, const khaoz_render_shadow_settings& settings,
              const khaoz_render_shadow_capture& capture, cascade_vec origin);
    void commit() noexcept { previous_.swap(current_); }

  private:
    struct caster {
        uint64_t key;
        rigid_shadow_source source;
        mesh_shadow_bounds bounds;
        bool operator==(const caster& rhs) const noexcept {
            return key == rhs.key && source.transform == rhs.source.transform && source.anchor == rhs.source.anchor &&
                   source.anchored == rhs.source.anchored && source.kind == rhs.source.kind &&
                   managed_equal(source.dissolve, rhs.source.dissolve) && source.complement == rhs.source.complement &&
                   source.cut == rhs.source.cut;
        }
    };

    std::vector<caster> current_;
    std::vector<caster> previous_;
    std::vector<directional_caster_span> full_spans_;
    std::vector<uint8_t> masks_;
    std::array<std::vector<directional_caster_span>, KHAOZ_RENDER_MAX_CASCADES> cascades_;
};

} // namespace khaoz::render
