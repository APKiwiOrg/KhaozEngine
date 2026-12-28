#pragma once

#include "frame_packers.hpp"
#include "point_shadow_foliage.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <unordered_map>
#include <vector>

namespace khaoz::render {

struct point_rigid_caster {
    std::size_t run;
    uint64_t mesh_key;
    uint32_t slot;
    rigid_shadow_source source;
};

class point_shadow_signatures {
  public:
    void begin(std::vector<point_rigid_caster>& rigid, point_caster_index& index);
    void compare(std::span<const point_rigid_caster> rigid, const point_caster_index& index,
                 const point_shadow_foliage& foliage);
    [[nodiscard]] std::optional<uint64_t> reuse(const point_shadow_request& request, uint64_t interior_version);
    void remember(const point_shadow_request& request, uint64_t interior_version);
    void forget_classifications() noexcept { lamps_.clear(); }

  private:
    struct plant {
        uint64_t mesh_key;
        plant_transform transform;
        std::optional<anchor_position> anchor;
        mesh_shadow_bounds sphere;

        [[nodiscard]] bool matches(const plant& other) const noexcept;
    };

    struct lamp_shape {
        point_shadow_shape absolute;
        frame_vec3 local_center{};
        point_shadow_box local_exclusion{};
        std::optional<anchor_position> anchor;

        explicit lamp_shape(const point_shadow_request& request) noexcept;
        [[nodiscard]] bool matches(const lamp_shape& other) const noexcept;
    };

    struct lamp {
        lamp_shape shape;
        uint64_t interior_version;
        uint64_t signature;
        uint64_t frame;
    };

    std::vector<point_rigid_caster> previous_rigid_;
    std::vector<mesh_shadow_bounds> previous_bounds_;
    std::vector<plant> previous_plants_;
    std::vector<plant> plants_;
    std::vector<mesh_shadow_bounds> changed_;
    std::unordered_map<int64_t, lamp> lamps_;
    uint64_t arithmetic_controls_{};
    uint64_t frame_{};
    bool all_changed_{true};
};

} // namespace khaoz::render
