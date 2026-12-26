#pragma once

#include "skinned_packer.hpp"

namespace khaoz::render {

// A pose, then identities, so an index past the bones of a mesh leaves its vertex at rest in both arms.
using outline_palette = std::array<khaoz_render_bone_matrix, KHAOZ_RENDER_MAX_SKIN_BONES>;

static_assert(sizeof(outline_palette) == 8192);

enum class outline_geometry : uint8_t { rigid, posed, deformed };

struct outline_part {
    uint64_t mesh_key{};
    outline_geometry geometry{};
    uint32_t pose{}; // The palette slot of a posed part, the first vertex of a deformed one.
};

// The poses of the outlined skins that draw, in part order: palettes for the vertex shader, or deformed vertices.
class outline_poses {
  public:
    void begin() noexcept;
    [[nodiscard]] outline_part add(const frame_packet& packet, const khaoz_render_outline_part& part,
                                   const skinned_mesh_facts& mesh);
    void finish();

    std::vector<outline_palette> palettes;
    std::vector<deformed_vertex> vertices;
    std::optional<unposable_skin> unposable;

  private:
    uint32_t vertex_count_{};
};

} // namespace khaoz::render
