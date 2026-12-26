#pragma once

#include "directional_cascade_math.hpp"
#include "point_shadow_geometry.hpp"
#include "rigid_image.hpp"
#include "shadow_cast_kind.hpp"
#include "skin_deform.hpp"
#include "skinned_rows.hpp"

#include <array>
#include <cstddef>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

struct frame_packet;

// The live meshes and the shadow maps a skin is tested against. The passes that own the maps supply them.
struct skin_scene {
    skinned_mesh_lookup meshes;
    cascade_fits cascades{};
    bool point_atlas{};
};

struct skin_header {
    std::array<float, 16> model{};
    std::array<float, 4> tint{};
    std::array<float, 4> emissive{};
    std::array<float, 4> spec_params{};
    float dynamic{1.0F};
    float dissolve_complement{};
    float dissolve{};
    float dissolve_edge_width{};
};

static_assert(sizeof(skin_header) == 128);

struct skin_header_slot {
    skin_header header;
    std::array<std::byte, 128> tail{};
};

static_assert(sizeof(skin_header_slot) == 256);

struct packed_skin {
    uint64_t mesh_key{};
    uint64_t motion_key{};
    mesh_shadow_bounds sphere{}; // Absolute, grown for poses that leave the rest bounds.
    uint32_t first_bone{};
    uint32_t bone_count{};
    uint32_t first_vertex{}; // In the deformed vertices.
    uint32_t vertex_count{};
    std::size_t first_light{};
    uint32_t light_count{};
    shadow_cast_kind kind{};
    uint8_t cascades{}; // Whose view of the sphere keeps the skin. A caster draws into every cascade.
    bool main_pass{};
    bool dissolving{};

    [[nodiscard]] bool casts() const noexcept { return kind != shadow_cast_kind::none; }
};

// A kept skin the CPU cannot deform, because the vertex needs a bone past the palette.
struct unposable_skin {
    uint64_t mesh_key;
    uint32_t vertex;
};

class packed_skins {
  public:
    void pack(const frame_packet& packet, std::span<const point_shadow_source> requests, const skin_scene& scene);

    [[nodiscard]] std::span<const uint32_t> lights_of(const packed_skin& skin) const noexcept {
        return std::span{lights}.subspan(skin.first_light, skin.light_count);
    }

    std::vector<packed_skin> skins;
    std::vector<khaoz_render_bone_matrix> bones;
    std::vector<skin_header_slot> headers; // One for each skin the vertex shader deforms.
    std::vector<rigid_image> instances;    // One for each skin the CPU deforms.
    std::vector<deformed_vertex> vertices; // Of those skins, in their order.
    std::optional<unposable_skin> unposable;
    std::vector<uint32_t> lights; // Packet indices of the point lights that see each caster.
    uint32_t live_count{};        // Rows whose mesh is live, kept or not.
    uint32_t caster_count{};      // Kept skins that cast.
    uint32_t drawn_count{};
    uint32_t culled_count{};
    bool deforms_on_cpu{};
    bool fused_transforms{};

  private:
    void collect_requests(const frame_packet& packet, std::span<const point_shadow_source> sources, bool atlas);
    void find_lights(packed_skin& skin);
    void deform(const packed_skin& skin, const rest_pose& rest);

    std::vector<point_shadow_request> requests_;
};

} // namespace khaoz::render
